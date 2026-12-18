using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Postmark.Exceptions;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models.Email;
using Umbraco.Community.Postmark.Configuration;

namespace Umbraco.Community.Postmark.Mail;

/// <summary>
/// An <see cref="IEmailSender"/> that sends Umbraco's emails through the Postmark API.
/// </summary>
/// <remarks>
/// Umbraco's <c>enableNotification</c> hook (<c>SendEmailNotification</c>) and the <c>expires</c> argument
/// are specific to the built-in SMTP sender and are ignored here: every message goes straight to Postmark.
/// <para>
/// Postmark only accepts verified senders, but Umbraco often puts a backoffice user's own address in From
/// (for example on user invites). So unless Umbraco's From is listed in <c>Postmark:VerifiedSenders</c>, the sender
/// address (<c>Postmark:From</c>, else <c>Umbraco:CMS:Global:Smtp:From</c>, else
/// <c>Umbraco:CMS:Content:Notifications:Email</c>) is used as the From address, and Umbraco's original From is moved
/// to Reply-To.
/// </para>
/// </remarks>
public partial class PostmarkEmailSender(
	IOptionsMonitor<PostmarkSettings> settingsMonitor,
	IOptionsMonitor<GlobalSettings> globalSettingsMonitor,
	IOptionsMonitor<ContentSettings> contentSettingsMonitor,
	ILogger<PostmarkEmailSender> logger)
	: IEmailSender
{
	private const string DefaultAttachmentContentType = "application/octet-stream";

	private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

	/// <summary>How long the availability check may take before Postmark is treated as unavailable.</summary>
	internal static readonly TimeSpan AvailabilityCheckTimeout = TimeSpan.FromSeconds(10);

	/// <summary>How long a successful availability check is reused before Postmark is checked again.</summary>
	internal static readonly TimeSpan AvailableCacheDuration = TimeSpan.FromSeconds(60);

	/// <summary>How long a failed availability check is reused, kept short so recovery is noticed quickly.</summary>
	internal static readonly TimeSpan UnavailableCacheDuration = TimeSpan.FromSeconds(15);

	private readonly Lock _clientLock = new();
	private PostmarkClient? _client;
	private string? _clientToken;

	private readonly Lock _availabilityLock = new();
	private Task<bool>? _availabilityCheck;
	private string? _availabilityKey;
	private DateTimeOffset _availabilityExpiry;

	/// <summary>The clock for the availability cache. Tests replace it to control expiry.</summary>
	internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

	public Task SendAsync(EmailMessage message, string emailType)
		=> SendInternalAsync(message, emailType);

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification)
		=> SendInternalAsync(message, emailType);

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification = false, TimeSpan? expires = null)
		=> SendInternalAsync(message, emailType);

	/// <summary>
	/// True when a server token and a sender address are configured. Umbraco uses this to decide whether to
	/// offer password reset and user invites. Checks configuration only, without calling Postmark.
	/// </summary>
	public bool IsEmailConfigured()
		=> string.IsNullOrWhiteSpace(settingsMonitor.CurrentValue.ServerToken) == false
			&& GetSenderAddress() is not null;

	/// <summary>
	/// The address every email is sent from: <c>Postmark:From</c>, else <c>Umbraco:CMS:Global:Smtp:From</c>, else
	/// <c>Umbraco:CMS:Content:Notifications:Email</c>. Null when none of them is set.
	/// </summary>
	internal SenderAddress? GetSenderAddress()
		=> SenderAddress.Resolve(
			settingsMonitor.CurrentValue,
			globalSettingsMonitor.CurrentValue,
			contentSettingsMonitor.CurrentValue);

	/// <inheritdoc cref="IsEmailConfigured"/>
	[Obsolete("Please use IsEmailConfigured or IsEmailAvailableAsync. Scheduled for removal in Umbraco 19.")]
	public bool CanSendRequiredEmail() => IsEmailConfigured();

	/// <summary>
	/// True when email is configured and Postmark accepts the server token and the message stream can send.
	/// Umbraco calls this before sending a password reset, and shows a "password reset unavailable" message when
	/// it returns false.
	/// </summary>
	/// <remarks>
	/// Checks with one <c>GET /message-streams/{stream_ID}</c> request, as the health check does. Concurrent callers
	/// share one check, and its result is reused for <see cref="AvailableCacheDuration"/> (or
	/// <see cref="UnavailableCacheDuration"/> when unavailable, so recovery is noticed quickly), as Umbraco's own SMTP
	/// sender does. The cancellation token only stops the caller waiting; it does not cancel the shared check.
	/// </remarks>
	public async Task<bool> IsEmailAvailableAsync(CancellationToken cancellationToken = default)
	{
		if (IsEmailConfigured() == false)
		{
			return false;
		}

		PostmarkSettings settings = settingsMonitor.CurrentValue;
		return await GetOrStartAvailabilityCheck(settings.ServerToken.Trim(), settings.GetMessageStreamOrDefault())
			.WaitAsync(cancellationToken);
	}

	private async Task SendInternalAsync(EmailMessage message, string emailType)
	{
		ArgumentNullException.ThrowIfNull(message);

		PostmarkSettings settings = settingsMonitor.CurrentValue;

		if (string.IsNullOrWhiteSpace(settings.ServerToken))
		{
			logger.LogWarning(
				"Could not send {EmailType} email because no Postmark ServerToken is configured.",
				emailType);
			return;
		}

		// Umbraco's own From is kept when it's a verified sender, e.g. a Forms workflow's Sender Email on the site's domain.
		MailAddress? verifiedFrom = GetVerifiedFrom(message.From, settings);
		SenderAddress? senderAddress = GetSenderAddress();
		string? from = verifiedFrom is not null
			? Format(verifiedFrom)
			: senderAddress?.Address ?? message.From?.Trim();
		if (string.IsNullOrWhiteSpace(from))
		{
			throw new InvalidOperationException(
				$"Cannot send {emailType} email: none of {SenderAddress.PostmarkFromSetting}, {SenderAddress.SmtpFromSetting} " +
				$"or {SenderAddress.NotificationsEmailSetting} is configured, and the message has no From address.");
		}

		// Postmark rejects the whole email if any address is invalid, so drop invalid ones as Umbraco's SMTP sender does.
		string? to = FormatAddresses(message.To, "To", emailType);
		if (to is null)
		{
			throw new InvalidOperationException($"Cannot send {emailType} email: it has no valid To address.");
		}

		string? replyTo = FormatAddresses(message.ReplyTo, "Reply-To", emailType)
			?? (verifiedFrom is null ? GetReplacedFrom(message.From, senderAddress?.Address, emailType) : null);

		var postmarkMessage = new PostmarkMessage
		{
			From = from,
			To = to,
			Cc = FormatAddresses(message.Cc, "Cc", emailType),
			Bcc = FormatAddresses(message.Bcc, "Bcc", emailType),
			ReplyTo = replyTo,
			Subject = message.Subject,
			MessageStream = settings.GetMessageStreamOrDefault(),
			Tag = string.IsNullOrWhiteSpace(emailType) ? null : emailType,
		};

		if (message.IsBodyHtml)
		{
			postmarkMessage.HtmlBody = message.Body;
		}
		else
		{
			postmarkMessage.TextBody = message.Body;
		}

		if (message.Attachments is not null)
		{
			foreach (EmailMessageAttachment attachment in message.Attachments)
			{
				if (attachment.Stream is null)
				{
					logger.LogWarning(
						"Skipping attachment {FileName} on {EmailType} email because it has no content stream.",
						attachment.FileName,
						emailType);
					continue;
				}

				// Send the whole attachment even if the caller left the stream positioned after writing to it.
				if (attachment.Stream.CanSeek && attachment.Stream.Position != 0)
				{
					attachment.Stream.Position = 0;
				}

				postmarkMessage.AddAttachment(attachment.Stream, attachment.FileName, GetContentType(attachment.FileName), null);
			}
		}

		PostmarkResponse response;
		try
		{
			response = await GetClient(settings.ServerToken.Trim()).SendMessageAsync(postmarkMessage);
		}
		catch (PostmarkValidationException ex)
		{
			logger.LogError(
				ex,
				"Postmark rejected {EmailType} email: {ErrorCode} {ErrorMessage}",
				emailType,
				ex.Response?.ErrorCode,
				ex.Response?.Message);
			throw;
		}
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or PostmarkResponseException)
		{
			logger.LogError(ex, "Failed to reach Postmark while sending {EmailType} email.", emailType);
			throw;
		}

		if (response.Status != PostmarkStatus.Success)
		{
			logger.LogError(
				"Postmark rejected {EmailType} email: {ErrorCode} {ErrorMessage}",
				emailType,
				response.ErrorCode,
				response.Message);

			throw new InvalidOperationException(
				$"Postmark failed to send {emailType} email ({response.ErrorCode}): {response.Message}");
		}

		logger.LogInformation(
			"Sent {EmailType} email via Postmark (MessageID {MessageId}).",
			emailType,
			response.MessageID);
	}

	/// <summary>
	/// The running or cached availability check for this server token and stream, starting a new one when there is
	/// none, the settings changed, or the cached result has expired.
	/// </summary>
	private Task<bool> GetOrStartAvailabilityCheck(string serverToken, string streamId)
	{
		string key = $"{serverToken}|{streamId}";
		lock (_availabilityLock)
		{
			if (_availabilityCheck is null
				|| _availabilityKey != key
				|| (_availabilityCheck.IsCompleted && TimeProvider.GetUtcNow() >= _availabilityExpiry))
			{
				_availabilityKey = key;
				_availabilityCheck = CheckAvailabilityAsync(key, serverToken, streamId);
			}

			return _availabilityCheck;
		}
	}

	private async Task<bool> CheckAvailabilityAsync(string key, string serverToken, string streamId)
	{
		bool isAvailable;
		try
		{
			MessageStreamLookup lookup = await MessageStreamLookup.RunAsync(
				GetClient(serverToken),
				streamId,
				AvailabilityCheckTimeout,
				logger);

			isAvailable = lookup.CanSend;

			// Rejections and connection failures are already logged by the lookup.
			if (isAvailable == false && lookup.Stream is not null)
			{
				logger.LogWarning(
					"Postmark email is unavailable: message stream '{StreamId}' is archived or cannot send email.",
					streamId);
			}
		}
		catch (Exception ex)
		{
			// A failed check must report unavailable, not fault, or every password reset request would fail.
			logger.LogWarning(ex, "Could not check whether Postmark is available.");
			isAvailable = false;
		}

		lock (_availabilityLock)
		{
			// A settings change while this check was running replaced it, so its result must not set the new expiry.
			if (_availabilityKey == key)
			{
				_availabilityExpiry = TimeProvider.GetUtcNow() + (isAvailable ? AvailableCacheDuration : UnavailableCacheDuration);
			}
		}

		return isAvailable;
	}

	private PostmarkClient GetClient(string serverToken)
	{
		lock (_clientLock)
		{
			if (_client is null || _clientToken != serverToken)
			{
				_client = CreateClient(serverToken);
				_clientToken = serverToken;
			}

			return _client;
		}
	}

	/// <summary>
	/// Creates the Postmark API client for a server token. Tests override this to point at a fake Postmark API.
	/// </summary>
	internal virtual PostmarkClient CreateClient(string serverToken) => new(serverToken);

	/// <summary>
	/// The content type for an attachment, worked out from its file extension as Umbraco's SMTP sender does,
	/// or <c>application/octet-stream</c> when the extension is missing or unknown.
	/// </summary>
	private static string GetContentType(string? fileName)
		=> string.IsNullOrWhiteSpace(fileName) == false
			&& ContentTypeProvider.TryGetContentType(fileName, out string? contentType)
				? contentType
				: DefaultAttachmentContentType;

	/// <summary>
	/// Umbraco's original From, when it is a single valid address listed in <c>Postmark:VerifiedSenders</c>, or on a
	/// domain listed there. Null otherwise, and the sender address is used instead.
	/// </summary>
	private static MailAddress? GetVerifiedFrom(string? originalFrom, PostmarkSettings settings)
	{
		if (string.IsNullOrWhiteSpace(originalFrom)
			|| MailAddress.TryCreate(originalFrom.Trim(), out MailAddress? address) == false)
		{
			return null;
		}

		return VerifiedSenders.Parse(settings.VerifiedSenders).Contains(address) ? address : null;
	}

	/// <summary>
	/// Umbraco's original From, formatted for Reply-To, when the sender address replaced it with a different
	/// address. This keeps the sender Umbraco intended (e.g. the inviting user) reachable.
	/// </summary>
	private string? GetReplacedFrom(string? originalFrom, string? senderFrom, string emailType)
	{
		if (string.IsNullOrWhiteSpace(senderFrom) || string.IsNullOrWhiteSpace(originalFrom))
		{
			return null;
		}

		if (MailAddress.TryCreate(originalFrom.Trim(), out MailAddress? original) == false)
		{
			logger.LogWarning(
				"Not using From address {Address} as Reply-To on {EmailType} email because it is not a valid email address.",
				originalFrom,
				emailType);
			return null;
		}

		string replacement = MailAddress.TryCreate(senderFrom.Trim(), out MailAddress? parsed)
			? parsed.Address
			: senderFrom.Trim();

		return string.Equals(original.Address, replacement, StringComparison.OrdinalIgnoreCase)
			? null
			: Format(original);
	}

	/// <summary>
	/// Parses each entry, which may hold one address or a comma-separated list, and joins the valid addresses in the
	/// form Postmark expects. Blank entries are ignored and invalid ones are skipped with a warning.
	/// </summary>
	/// <returns>The joined addresses, or null when there are none.</returns>
	private string? FormatAddresses(IEnumerable<string?>? entries, string field, string emailType)
	{
		if (entries is null)
		{
			return null;
		}

		var formatted = new List<string>();
		foreach (string? entry in entries)
		{
			if (string.IsNullOrWhiteSpace(entry))
			{
				continue;
			}

			var addresses = new MailAddressCollection();
			try
			{
				addresses.Add(entry.Trim());
			}
			catch (FormatException)
			{
				logger.LogWarning(
					"Skipping {Field} address {Address} on {EmailType} email because it is not a valid email address.",
					field,
					entry,
					emailType);
				continue;
			}

			formatted.AddRange(addresses.Select(Format));
		}

		return formatted.Count == 0 ? null : string.Join(",", formatted);
	}

	/// <summary>A backslash escape (RFC 5322 quoted-pair), capturing the escaped character.</summary>
	[GeneratedRegex(@"\\(.)")]
	private static partial Regex QuotedPairPattern();

	/// <summary>
	/// Formats an address as <c>address</c>, or <c>"Display Name" &lt;address&gt;</c> with quotes and backslashes in
	/// the display name escaped.
	/// </summary>
	private static string Format(MailAddress address)
	{
		if (string.IsNullOrWhiteSpace(address.DisplayName))
		{
			return address.Address;
		}

		// MailAddress strips the quotes around a quoted display name but keeps any escapes inside it, so undo those
		// first to avoid escaping twice.
		string displayName = QuotedPairPattern().Replace(address.DisplayName, "$1");
		displayName = displayName.Replace("\\", "\\\\").Replace("\"", "\\\"");
		return $"\"{displayName}\" <{address.Address}>";
	}
}
