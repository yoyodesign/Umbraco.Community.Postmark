using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Postmark.Exceptions;
using Postmark.Model.MessageStreams;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;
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
/// Postmark has no server-token API for checking sender signatures, so the From row offers a
/// <c>Send test email</c> action instead. It sends one real email to Postmark's black-hole address, which Postmark
/// accepts only if the From address is a verified sender, and which counts towards the monthly sending limit.
/// </para>
/// </remarks>
[HealthCheck(
	"6f2d9a64-3c1b-4f0e-9a7d-2b5c8e1f4a93",
	"Postmark",
	Description = "Checks the Postmark email settings and that Postmark accepts the server token and message stream.",
	Group = "Postmark")]
public class PostmarkHealthCheck : HealthCheck
{
	/// <summary>Postmark API error code for a missing or invalid server token.</summary>
	private const int InvalidServerTokenErrorCode = 10;

	private const string SendTestEmailAlias = "postmarkSendTestEmail";

	/// <summary>
	/// Postmark drops mail sent to this address without delivering it. Sends still count towards the monthly limit.
	/// See https://postmarkapp.com/support/article/1213-best-practices-for-testing-your-emails-through-postmark
	/// </summary>
	private const string BlackHoleAddress = "test@blackhole.postmarkapp.com";

	private const string TestEmailType = "PostmarkHealthCheck";

	private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

	private readonly IOptionsMonitor<PostmarkSettings> _settings;
	private readonly IEmailSender _emailSender;
	private readonly ILogger<PostmarkHealthCheck> _logger;

	public PostmarkHealthCheck(
		IOptionsMonitor<PostmarkSettings> settings,
		IEmailSender emailSender,
		ILogger<PostmarkHealthCheck> logger)
	{
		_settings = settings;
		_emailSender = emailSender;
		_logger = logger;
	}

	public override async Task<IEnumerable<HealthCheckStatus>> GetStatusAsync()
	{
		PostmarkSettings settings = _settings.CurrentValue;
		if (settings.Enabled == false)
		{
			return [CheckDisabled()];
		}

		string streamId = settings.GetMessageStreamOrDefault();
		bool hasToken = string.IsNullOrWhiteSpace(settings.ServerToken) == false;

		StreamLookup? lookup = hasToken
			? await LookUpMessageStreamAsync(settings.ServerToken.Trim(), streamId)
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
		statuses.Add(CheckFrom(settings, lookup));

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
		=> _emailSender is PostmarkEmailSender
			? Status(
				StatusResultType.Warning,
				"Postmark:Enabled is false, but Umbraco is still sending email through Postmark. " +
				"The setting is read at startup, so restart the site to switch back to Umbraco's own email sender.")
			: Status(
				StatusResultType.Info,
				$"Postmark is disabled by Postmark:Enabled, so Umbraco is sending email through {_emailSender.GetType().FullName} " +
				"using its own settings, such as Umbraco:CMS:Global:Smtp.");

	private HealthCheckStatus CheckEmailSender()
		=> _emailSender is PostmarkEmailSender
			? Status(StatusResultType.Success, "Umbraco is sending email through Postmark.")
			: Status(
				StatusResultType.Error,
				$"Umbraco is not sending email through Postmark. The active IEmailSender is {_emailSender.GetType().FullName}, " +
				"so another package or composer has replaced it. If Postmark:Enabled was just changed to true, restart the site.");

	private static HealthCheckStatus CheckServerTokenConfigured(PostmarkSettings settings)
		=> string.IsNullOrWhiteSpace(settings.ServerToken)
			? Status(
				StatusResultType.Error,
				"Postmark:ServerToken is not configured, so no email will be sent. " +
				"Set it with user-secrets, appsettings.Local.json or the Postmark__ServerToken environment variable.")
			: Status(StatusResultType.Success, $"Postmark:ServerToken is configured: {Obfuscate(settings.ServerToken.Trim())}");

	private static HealthCheckStatus CheckServerTokenValid(StreamLookup lookup)
	{
		if (lookup.ConnectionError is not null)
		{
			return Status(
				StatusResultType.Error,
				$"Postmark:ServerToken could not be validated because the Postmark API could not be reached: {lookup.ConnectionError.Message}");
		}

		if (lookup.ErrorCode == InvalidServerTokenErrorCode)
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

	private static HealthCheckStatus CheckMessageStreamValid(string streamId, StreamLookup? lookup)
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

		if (lookup.ErrorCode == InvalidServerTokenErrorCode)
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

	private HealthCheckStatus CheckFrom(PostmarkSettings settings, StreamLookup? lookup)
	{
		if (string.IsNullOrWhiteSpace(settings.From))
		{
			return Status(
				StatusResultType.Error,
				"Postmark:From is not configured. Password reset and user invites are disabled until it is set " +
				"to a sender signature or domain verified in Postmark.");
		}

		if (MailAddress.TryCreate(settings.From.Trim(), out MailAddress? address) == false)
		{
			return Status(StatusResultType.Error, $"Postmark:From '{settings.From}' is not a valid email address.");
		}

		HealthCheckStatus status = Status(
			StatusResultType.Success,
			$"Postmark:From is configured: {address.Address}. Postmark only accepts it if it is a verified sender signature or domain.");

		// A test send only means something when it goes through this sender with a token Postmark accepted.
		bool tokenAccepted = lookup is { ConnectionError: null } && lookup.ErrorCode != InvalidServerTokenErrorCode;
		if (tokenAccepted && _emailSender is PostmarkEmailSender)
		{
			status.Actions =
			[
				new HealthCheckAction(SendTestEmailAlias, Id)
				{
					Name = "Send test email",
					Description =
						$"Warning: this sends one real email, which counts towards your Postmark monthly sending limit. " +
						$"It is sent from {address.Address} to Postmark's black-hole address ({BlackHoleAddress}), which " +
						"Postmark accepts but never delivers. Postmark rejects it if the From address is not a verified sender.",
				},
			];
		}

		return status;
	}

	private async Task<HealthCheckStatus> SendTestEmailAsync()
	{
		PostmarkSettings settings = _settings.CurrentValue;
		if (_emailSender is not PostmarkEmailSender
			|| string.IsNullOrWhiteSpace(settings.ServerToken)
			|| string.IsNullOrWhiteSpace(settings.From))
		{
			return Status(
				StatusResultType.Error,
				"The test email was not sent: Umbraco must be using the Postmark sender, and Postmark:ServerToken and Postmark:From must be set.");
		}

		var message = new EmailMessage(
			from: null, // Resolved by the sender from Postmark:From, as for Umbraco's own emails.
			to: BlackHoleAddress,
			subject: "Postmark health check test email",
			body: "This email was sent by the Umbraco Postmark health check to confirm the From address is a verified sender. " +
				"It was sent to Postmark's black-hole address and was not delivered.",
			isBodyHtml: false);

		string from = settings.From.Trim();
		string streamId = settings.GetMessageStreamOrDefault();

		try
		{
			await _emailSender.SendAsync(message, TestEmailType, enableNotification: false, expires: null);
		}
		catch (PostmarkValidationException ex)
		{
			return Status(
				StatusResultType.Error,
				$"Postmark rejected the test email from {from} through stream '{streamId}' ({ex.Response?.ErrorCode}): " +
				$"{ex.Response?.Message ?? ex.Message}");
		}
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or PostmarkResponseException or InvalidOperationException)
		{
			return Status(StatusResultType.Error, $"The test email from {from} could not be sent: {ex.Message}");
		}

		return Status(
			StatusResultType.Success,
			$"Postmark accepted a test email from {from} through stream '{streamId}', so the From address is a verified sender. " +
			$"It counts as one email towards your monthly limit and appears in Postmark's activity tagged '{TestEmailType}'.");
	}

	private async Task<StreamLookup> LookUpMessageStreamAsync(string serverToken, string streamId)
	{
		try
		{
			PostmarkMessageStream stream = await new PostmarkClient(serverToken)
				.GetMessageStream(streamId)
				.WaitAsync(RequestTimeout);

			return new StreamLookup(stream, null, null, null);
		}
		catch (PostmarkValidationException ex)
		{
			_logger.LogWarning(
				ex,
				"Postmark health check: message stream '{StreamId}' lookup was rejected: {ErrorCode} {ErrorMessage}",
				streamId,
				ex.Response?.ErrorCode,
				ex.Response?.Message);

			return new StreamLookup(null, ex.Response?.ErrorCode, ex.Response?.Message ?? ex.Message, null);
		}
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or PostmarkResponseException)
		{
			_logger.LogWarning(ex, "Postmark health check could not reach the Postmark API.");

			return new StreamLookup(null, null, null, ex);
		}
	}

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

	/// <summary>
	/// The outcome of one <c>GET /message-streams/{stream_ID}</c> request: the stream, a Postmark API error, or a connection failure.
	/// </summary>
	private sealed record StreamLookup(
		PostmarkMessageStream? Stream,
		int? ErrorCode,
		string? ErrorMessage,
		Exception? ConnectionError);
}
