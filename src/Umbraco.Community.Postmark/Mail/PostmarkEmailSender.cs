using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Postmark.Exceptions;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;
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
/// (for example on user invites). So when <c>Postmark:From</c> is set it is always used as the From address,
/// and Umbraco's original From is moved to Reply-To.
/// </para>
/// </remarks>
public partial class PostmarkEmailSender(IOptionsMonitor<PostmarkSettings> settingsMonitor, ILogger<PostmarkEmailSender> logger)
	: IEmailSender
{
	private const string DefaultAttachmentContentType = "application/octet-stream";

	private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

	private readonly Lock _clientLock = new();
	private PostmarkClient? _client;
	private string? _clientToken;

	public Task SendAsync(EmailMessage message, string emailType)
		=> SendInternalAsync(message, emailType);

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification)
		=> SendInternalAsync(message, emailType);

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification = false, TimeSpan? expires = null)
		=> SendInternalAsync(message, emailType);

	/// <summary>
	/// True when a server token and a From address are configured. Umbraco uses this to decide whether to
	/// offer password reset and user invites.
	/// </summary>
	public bool CanSendRequiredEmail()
	{
		PostmarkSettings settings = settingsMonitor.CurrentValue;
		return string.IsNullOrWhiteSpace(settings.ServerToken) == false
			&& string.IsNullOrWhiteSpace(settings.From) == false;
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

		string? from = string.IsNullOrWhiteSpace(settings.From) ? message.From : settings.From.Trim();
		if (string.IsNullOrWhiteSpace(from))
		{
			throw new InvalidOperationException(
				$"Cannot send {emailType} email: Postmark:From is not configured and the message has no From address.");
		}

		// Postmark rejects the whole email if any address is invalid, so drop invalid ones as Umbraco's SMTP sender does.
		string? to = FormatAddresses(message.To, "To", emailType);
		if (to is null)
		{
			throw new InvalidOperationException($"Cannot send {emailType} email: it has no valid To address.");
		}

		string? replyTo = FormatAddresses(message.ReplyTo, "Reply-To", emailType)
			?? GetReplacedFrom(message.From, settings.From, emailType);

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
			response = await GetClient(settings.ServerToken).SendMessageAsync(postmarkMessage);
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
	/// Umbraco's original From, formatted for Reply-To, when <c>Postmark:From</c> replaced it with a different
	/// address. This keeps the sender Umbraco intended (e.g. the inviting user) reachable.
	/// </summary>
	private string? GetReplacedFrom(string? originalFrom, string postmarkFrom, string emailType)
	{
		if (string.IsNullOrWhiteSpace(postmarkFrom) || string.IsNullOrWhiteSpace(originalFrom))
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

		string replacement = MailAddress.TryCreate(postmarkFrom.Trim(), out MailAddress? parsed)
			? parsed.Address
			: postmarkFrom.Trim();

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
