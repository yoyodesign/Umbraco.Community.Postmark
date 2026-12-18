using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Postmark.Exceptions;
using Postmark.Model.MessageStreams;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models.Email;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.Mail;

namespace Umbraco.Community.Postmark.HealthChecks;

/// <summary>
/// Checks the Postmark configuration and, when a server token is set, calls the Postmark API to confirm
/// that the token is valid and the configured message stream can be sent through.
/// </summary>
/// <remarks>
/// A single <c>GET /message-streams/{stream_ID}</c> request validates both: it is authenticated with the
/// server token, so Postmark error 10 means the token was rejected, and any other result means the token
/// was accepted and describes the stream.
/// <para>
/// Postmark has no server-token API for checking sender signatures, so the sender address row offers a
/// <c>Send test email</c> action instead. It sends one real email to Postmark's black-hole address, which Postmark
/// accepts only if the sender address is a verified sender, and which counts towards the monthly sending limit.
/// </para>
/// <para>
/// The backoffice doesn't show the status an action returns, so the action's result is kept in
/// <see cref="PostmarkTestEmailResults"/> and shown as a row when the backoffice reruns the checks after the action.
/// </para>
/// </remarks>
[HealthCheck(
	"6f2d9a64-3c1b-4f0e-9a7d-2b5c8e1f4a93",
	"Postmark",
	Description = "Checks the Postmark email settings and that Postmark accepts the server token and message stream.",
	Group = "Postmark")]
public class PostmarkHealthCheck(
	IOptionsMonitor<PostmarkSettings> settingsMonitor,
	IOptionsMonitor<GlobalSettings> globalSettingsMonitor,
	IOptionsMonitor<ContentSettings> contentSettingsMonitor,
	IEmailSender emailSender,
	PostmarkTestEmailResults testEmailResults,
	ILogger<PostmarkHealthCheck> logger)
	: HealthCheck
{
	private const string SendTestEmailAlias = "postmarkSendTestEmail";

	/// <summary>
	/// Postmark drops mail sent to this address without delivering it. Sends still count towards the monthly limit.
	/// See https://postmarkapp.com/support/article/1213-best-practices-for-testing-your-emails-through-postmark
	/// </summary>
	private const string BlackHoleAddress = "test@blackhole.postmarkapp.com";

	private const string TestEmailType = "PostmarkHealthCheck";

	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

	public override async Task<IEnumerable<HealthCheckStatus>> GetStatusAsync()
	{
		PostmarkSettings settings = settingsMonitor.CurrentValue;
		if (settings.Enabled == false)
		{
			return [CheckDisabled()];
		}

		string streamId = settings.GetMessageStreamOrDefault();
		bool hasToken = string.IsNullOrWhiteSpace(settings.ServerToken) == false;

		MessageStreamLookup? lookup = hasToken
			? await MessageStreamLookup.RunAsync(CreateClient(settings.ServerToken.Trim()), streamId, RequestTimeout, logger)
			: null;

		var statuses = new List<HealthCheckStatus>
		{
			CheckEmailSender(),
			CheckServerTokenConfigured(settings),
		};

		if (lookup is not null)
		{
			statuses.Add(CheckServerTokenValid(lookup));
		}

		statuses.Add(CheckMessageStreamConfigured(settings));
		statuses.Add(CheckMessageStreamValid(streamId, lookup));
		SenderAddress? senderAddress = GetSenderAddress();
		statuses.Add(CheckSenderAddress(senderAddress, lookup));

		if (GetLastTestEmail(settings, senderAddress, streamId) is { } lastTestEmail)
		{
			statuses.Add(lastTestEmail);
		}

		statuses.Add(CheckVerifiedSenders(settings));

		return statuses;
	}

	public override async Task<HealthCheckStatus> ExecuteActionAsync(HealthCheckAction action)
		=> action.Alias switch
		{
			SendTestEmailAlias => await SendTestEmailAsync(),
			_ => Status(StatusResultType.Error, $"Unknown action '{action.Alias}'."),
		};

	/// <summary>
	/// The only row shown while <c>Postmark:Enabled</c> is <c>false</c>: the other settings aren't used then.
	/// </summary>
	private HealthCheckStatus CheckDisabled()
		=> emailSender is PostmarkEmailSender
			? Status(
				StatusResultType.Warning,
				"Postmark:Enabled is false, but Umbraco is still sending email through Postmark. " +
				"The setting is read at startup, so restart the site to switch back to Umbraco's own email sender.")
			: Status(
				StatusResultType.Info,
				$"Postmark is disabled by Postmark:Enabled, so Umbraco is sending email through {emailSender.GetType().FullName} " +
				"using its own settings, such as Umbraco:CMS:Global:Smtp.");

	private HealthCheckStatus CheckEmailSender()
		=> emailSender is PostmarkEmailSender
			? Status(StatusResultType.Success, "Umbraco is sending email through Postmark.")
			: Status(
				StatusResultType.Error,
				$"Umbraco is not sending email through Postmark. The active IEmailSender is {emailSender.GetType().FullName}, " +
				"so another package or composer has replaced it. If Postmark:Enabled was just changed to true, restart the site.");

	private static HealthCheckStatus CheckServerTokenConfigured(PostmarkSettings settings)
		=> string.IsNullOrWhiteSpace(settings.ServerToken)
			? Status(
				StatusResultType.Error,
				"Postmark:ServerToken is not configured, so no email will be sent. " +
				"Set it with user-secrets, appsettings.Local.json or the Postmark__ServerToken environment variable.")
			: Status(StatusResultType.Success, $"Postmark:ServerToken is configured: {Obfuscate(settings.ServerToken.Trim())}");

	private static HealthCheckStatus CheckServerTokenValid(MessageStreamLookup lookup)
	{
		if (lookup.ConnectionError is not null)
		{
			return Status(
				StatusResultType.Error,
				$"Postmark:ServerToken could not be validated because the Postmark API could not be reached: {lookup.ConnectionError.Message}");
		}

		if (lookup.ErrorCode == MessageStreamLookup.InvalidServerTokenErrorCode)
		{
			return Status(
				StatusResultType.Error,
				$"Postmark:ServerToken is not valid. Postmark rejected it ({lookup.ErrorCode}): {lookup.ErrorMessage}");
		}

		return Status(StatusResultType.Success, "Postmark:ServerToken is valid. Postmark accepted it.");
	}

	private static HealthCheckStatus CheckMessageStreamConfigured(PostmarkSettings settings)
		=> string.IsNullOrWhiteSpace(settings.MessageStream)
			? Status(
				StatusResultType.Info,
				$"Postmark:MessageStream is not configured. Falling back to Postmark's default transactional stream, '{PostmarkSettings.DefaultMessageStream}'.")
			: Status(StatusResultType.Success, $"Postmark:MessageStream is configured: '{settings.MessageStream.Trim()}'.");

	private static HealthCheckStatus CheckMessageStreamValid(string streamId, MessageStreamLookup? lookup)
	{
		if (lookup is null)
		{
			return Status(
				StatusResultType.Info,
				$"Message stream '{streamId}' could not be checked because Postmark:ServerToken is not configured.");
		}

		if (lookup.ConnectionError is not null)
		{
			return Status(
				StatusResultType.Info,
				$"Message stream '{streamId}' could not be checked because the Postmark API could not be reached.");
		}

		if (lookup.ErrorCode == MessageStreamLookup.InvalidServerTokenErrorCode)
		{
			return Status(
				StatusResultType.Info,
				$"Message stream '{streamId}' could not be checked because Postmark rejected the server token.");
		}

		if (lookup.Stream is null)
		{
			return Status(
				StatusResultType.Error,
				$"Message stream '{streamId}' is not valid. Postmark returned ({lookup.ErrorCode}): {lookup.ErrorMessage} " +
				"Check Postmark:MessageStream matches a stream ID on this Postmark server.");
		}

		PostmarkMessageStream stream = lookup.Stream;
		string description = $"Message stream '{stream.ID}' ({stream.Name}, {stream.MessageStreamType})";

		if (stream.ArchivedAt is not null)
		{
			return Status(
				StatusResultType.Error,
				$"{description} was archived on {stream.ArchivedAt:yyyy-MM-dd}, so email can't be sent through it.");
		}

		return stream.MessageStreamType switch
		{
			MessageStreamType.Transactional => Status(StatusResultType.Success, $"{description} is valid."),
			MessageStreamType.Broadcasts => Status(
				StatusResultType.Warning,
				$"{description} is a broadcast stream. Umbraco's emails (password resets, invites, notifications) " +
				"are transactional and should use a transactional stream."),
			_ => Status(StatusResultType.Error, $"{description} is an inbound stream, which can't send email."),
		};
	}

	/// <summary>
	/// The address every email is sent from: <c>Postmark:From</c>, else <c>Umbraco:CMS:Global:Smtp:From</c>, else
	/// <c>Umbraco:CMS:Content:Notifications:Email</c>, as the sender works it out.
	/// </summary>
	private SenderAddress? GetSenderAddress()
		=> SenderAddress.Resolve(
			settingsMonitor.CurrentValue,
			globalSettingsMonitor.CurrentValue,
			contentSettingsMonitor.CurrentValue);

	private HealthCheckStatus CheckSenderAddress(SenderAddress? senderAddress, MessageStreamLookup? lookup)
	{
		if (senderAddress is null)
		{
			return Status(
				StatusResultType.Error,
				$"Sender address is not configured. Password reset and user invites are disabled until " +
				$"{SenderAddress.PostmarkFromSetting} or {SenderAddress.SmtpFromSetting} is set to a sender signature or " +
				"domain verified in Postmark.");
		}

		if (MailAddress.TryCreate(senderAddress.Address, out MailAddress? address) == false)
		{
			return Status(
				StatusResultType.Error,
				$"Sender address '{senderAddress.Address}', from {senderAddress.Setting}, is not a valid email address.");
		}

		HealthCheckStatus status = Status(
			StatusResultType.Success,
			$"Sender address is {address.Address}, from {senderAddress.Setting}. Postmark only accepts it if it is a " +
			"verified sender signature or domain.");

		// A test send only means something when it goes through this sender with a token Postmark accepted.
		bool tokenAccepted = lookup is { TokenAccepted: true };
		if (tokenAccepted && emailSender is PostmarkEmailSender)
		{
			status.Actions =
			[
				new HealthCheckAction(SendTestEmailAlias, Id)
				{
					Name = "Send test email",
					Description =
						$"Warning: this sends one real email, which counts towards your Postmark monthly sending limit. " +
						$"It is sent from {address.Address} to Postmark's black-hole address ({BlackHoleAddress}), which " +
						"Postmark accepts but never delivers. Postmark rejects it if the sender address is not a verified sender.",
				},
			];
		}

		return status;
	}

	private HealthCheckStatus CheckVerifiedSenders(PostmarkSettings settings)
	{
		VerifiedSenders senders = VerifiedSenders.Parse(settings.VerifiedSenders);
		string listed = string.Join(", ", senders.Addresses.Concat(senders.Domains));

		if (senders.Invalid.Count > 0)
		{
			return Status(
				StatusResultType.Warning,
				$"Postmark:VerifiedSenders has entries that are not a valid email address or domain, and are ignored: " +
				$"{string.Join(", ", senders.Invalid)}." +
				(senders.IsEmpty ? string.Empty : $" Emails from {listed} are sent from their own From address."));
		}

		if (senders.IsEmpty)
		{
			return Status(
				StatusResultType.Info,
				"Postmark:VerifiedSenders is not configured, so every email is sent from the sender address.");
		}

		return Status(
			StatusResultType.Success,
			$"Postmark:VerifiedSenders is configured: emails from {listed} are sent from their own From address. " +
			"Postmark only accepts them if each is a verified sender signature or domain.");
	}

	private async Task<HealthCheckStatus> SendTestEmailAsync()
	{
		PostmarkSettings settings = settingsMonitor.CurrentValue;
		SenderAddress? senderAddress = GetSenderAddress();
		if (emailSender is not PostmarkEmailSender
			|| string.IsNullOrWhiteSpace(settings.ServerToken)
			|| senderAddress is null)
		{
			return Status(
				StatusResultType.Error,
				"The test email was not sent: Umbraco must be using the Postmark sender, Postmark:ServerToken must be set, " +
				$"and {SenderAddress.PostmarkFromSetting} or {SenderAddress.SmtpFromSetting} must be set.");
		}

		var message = new EmailMessage(
			from: null, // Resolved by the sender from the sender address, as for Umbraco's own emails.
			to: BlackHoleAddress,
			subject: "Postmark health check test email",
			body: "This email was sent by the Umbraco Postmark health check to confirm the sender address is a verified sender. " +
				"It was sent to Postmark's black-hole address and was not delivered.",
			isBodyHtml: false);

		string from = senderAddress.Address;
		string streamId = settings.GetMessageStreamOrDefault();

		HealthCheckStatus status;
		try
		{
			await emailSender.SendAsync(message, TestEmailType, enableNotification: false, expires: null);

			status = Status(
				StatusResultType.Success,
				$"Postmark accepted a test email from {from} through stream '{streamId}', so the sender address is a verified sender. " +
				$"It counts as one email towards your monthly limit and appears in Postmark's activity tagged '{TestEmailType}'.");
		}
		catch (PostmarkValidationException ex)
		{
			status = Status(
				StatusResultType.Error,
				$"Postmark rejected the test email from {from} through stream '{streamId}' ({ex.Response?.ErrorCode}): " +
				$"{ex.Response?.Message ?? ex.Message}");
		}
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or PostmarkResponseException or InvalidOperationException)
		{
			status = Status(StatusResultType.Error, $"The test email from {from} could not be sent: {ex.Message}");
		}

		testEmailResults.Record(settings.ServerToken.Trim(), from, streamId, status.ResultType, status.Message);
		return status;
	}

	/// <summary>
	/// The result of the last test email, while the settings it was sent with are still the current ones.
	/// </summary>
	private HealthCheckStatus? GetLastTestEmail(PostmarkSettings settings, SenderAddress? senderAddress, string streamId)
	{
		if (string.IsNullOrWhiteSpace(settings.ServerToken) || senderAddress is null)
		{
			return null;
		}

		PostmarkTestEmailResults.Entry? last = testEmailResults.GetLast(settings.ServerToken.Trim(), senderAddress.Address, streamId);
		return last is null
			? null
			: Status(last.ResultType, $"Last test email, sent {last.SentAt:yyyy-MM-dd HH:mm:ss} UTC: {last.Message}");
	}

	/// <summary>
	/// Creates the Postmark API client for a server token. Tests override this to point at a fake Postmark API.
	/// </summary>
	internal virtual PostmarkClient CreateClient(string serverToken) => new(serverToken);

	/// <summary>
	/// Masks every letter and digit except the last four, keeping separators so the token's shape stays recognisable.
	/// </summary>
	private static string Obfuscate(string token)
	{
		const int visible = 4;
		if (token.Length <= visible * 2)
		{
			return new string('*', token.Length);
		}

		char[] chars = token.ToCharArray();
		for (int i = 0; i < chars.Length - visible; i++)
		{
			if (char.IsLetterOrDigit(chars[i]))
			{
				chars[i] = '*';
			}
		}

		return new string(chars);
	}

	private static HealthCheckStatus Status(StatusResultType type, string message)
		=> new(message) { ResultType = type };
}
