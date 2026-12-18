using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Mail;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.HealthChecks;
using Umbraco.Community.Postmark.Mail;
using Umbraco.Community.Postmark.Tests.Infrastructure;

namespace Umbraco.Community.Postmark.Tests.HealthChecks;

public sealed class PostmarkHealthCheckTests : IAsyncLifetime
{
	private const string ServerToken = "11111111-2222-3333-4444-55555555abcd";
	private const string SendTestEmailAlias = "postmarkSendTestEmail";

	private readonly PostmarkSettings _settings = new() { ServerToken = ServerToken, From = "noreply@example.com" };
	private readonly GlobalSettings _globalSettings = new();
	private readonly ContentSettings _contentSettings = new();
	private FakePostmarkApi _api = null!;
	private TestOptionsMonitor<PostmarkSettings> _monitor = null!;
	private PostmarkEmailSender _postmarkSender = null!;

	// A singleton in a site, so one instance outlives the health checks the tests create, as it does across requests.
	private readonly PostmarkTestEmailResults _testEmailResults = new()
	{
		TimeProvider = new ManualTimeProvider(), // 2026-01-01 00:00:00 UTC
	};

	public async ValueTask InitializeAsync()
	{
		_api = await FakePostmarkApi.StartAsync();
		_monitor = new TestOptionsMonitor<PostmarkSettings>(_settings);
		_postmarkSender = new TestPostmarkEmailSender(
			_monitor, new ListLogger<PostmarkEmailSender>(), _api.BaseUri, _globalSettings, _contentSettings);
	}

	public ValueTask DisposeAsync() => _api.DisposeAsync();

	[Fact]
	public async Task Reports_success_for_a_complete_working_configuration()
	{
		_settings.MessageStream = "outbound";
		_settings.VerifiedSenders = "example.com";

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.All(statuses, s => Assert.Equal(StatusResultType.Success, s.ResultType));
		Assert.Equal(StatusResultType.Success, statuses.Row("Postmark:ServerToken is valid").ResultType);
		Assert.Equal("/message-streams/outbound", Assert.Single(_api.Requests).Path);
		Assert.Equal(ServerToken, _api.Requests[0].Headers["X-Postmark-Server-Token"]);
	}

	[Fact]
	public async Task Obfuscates_the_server_token()
	{
		HealthCheckStatus row = (await GetStatusesAsync()).Row("Postmark:ServerToken is configured");

		Assert.DoesNotContain(ServerToken, row.Message);
		Assert.Contains("********-****-****-****-********abcd", row.Message);
	}

	[Fact]
	public async Task Reports_fallback_to_default_message_stream_as_info()
	{
		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.Equal(StatusResultType.Info, statuses.Row("Postmark:MessageStream is not configured").ResultType);
		Assert.Equal($"/message-streams/{PostmarkSettings.DefaultMessageStream}", Assert.Single(_api.Requests).Path);
	}

	[Fact]
	public async Task Offers_the_send_test_email_action_when_the_token_is_accepted()
	{
		HealthCheckStatus from = (await GetStatusesAsync()).Row("Sender address");

		Assert.Equal(SendTestEmailAlias, Assert.Single(from.Actions).Alias);
	}

	[Fact]
	public async Task Shows_only_a_warning_when_disabled_but_Postmark_is_still_the_sender()
	{
		_settings.Enabled = false;

		HealthCheckStatus status = Assert.Single(await GetStatusesAsync());

		Assert.Equal(StatusResultType.Warning, status.ResultType);
		Assert.Contains("restart", status.Message);
		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Shows_only_info_when_disabled_and_another_sender_is_active()
	{
		_settings.Enabled = false;

		HealthCheckStatus status = Assert.Single(await GetStatusesAsync(new OtherEmailSender()));

		Assert.Equal(StatusResultType.Info, status.ResultType);
		Assert.Contains(typeof(OtherEmailSender).FullName!, status.Message);
		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Reports_an_error_when_another_sender_replaced_Postmark()
	{
		List<HealthCheckStatus> statuses = await GetStatusesAsync(new OtherEmailSender());

		Assert.Equal(StatusResultType.Error, statuses.Row("Umbraco is not sending email through Postmark").ResultType);
		Assert.Empty(statuses.Row("Sender address").Actions);
	}

	[Fact]
	public async Task Reports_missing_server_token_without_calling_Postmark()
	{
		_settings.ServerToken = " ";

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.Equal(StatusResultType.Error, statuses.Row("Postmark:ServerToken is not configured").ResultType);
		Assert.DoesNotContain(statuses, s => s.Message.StartsWith("Postmark:ServerToken is valid", StringComparison.Ordinal));
		Assert.Equal(StatusResultType.Info, statuses.Row("Message stream").ResultType);
		Assert.Empty(statuses.Row("Sender address").Actions);
		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Reports_an_invalid_server_token()
	{
		_api.Respond("GET", "/message-streams/outbound", 401, new { ErrorCode = 10, Message = "Bad or missing Server API token." });

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.Equal(StatusResultType.Error, statuses.Row("Postmark:ServerToken is not valid").ResultType);
		Assert.Equal(StatusResultType.Info, statuses.Row("Message stream").ResultType);
		Assert.Empty(statuses.Row("Sender address").Actions);
	}

	[Fact]
	public async Task Reports_an_unreachable_Postmark_API()
	{
		string unreachable = _api.BaseUri;
		await _api.DisposeAsync();
		_api = await FakePostmarkApi.StartAsync(); // So DisposeAsync still has something to stop.

		var healthCheck = new TestPostmarkHealthCheck(_monitor, _postmarkSender, _testEmailResults, new ListLogger<PostmarkHealthCheck>(), unreachable);
		List<HealthCheckStatus> statuses = [.. await healthCheck.GetStatusAsync()];

		Assert.Equal(StatusResultType.Error, statuses.Row("Postmark:ServerToken could not be validated").ResultType);
		Assert.Equal(StatusResultType.Info, statuses.Row("Message stream").ResultType);
		Assert.Empty(statuses.Row("Sender address").Actions);
	}

	[Fact]
	public async Task Reports_a_message_stream_that_does_not_exist()
	{
		_settings.MessageStream = "missing";
		_api.Respond("GET", "/message-streams/missing", 422, new { ErrorCode = 1226, Message = "The message stream for the provided 'ID' was not found." });

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		HealthCheckStatus row = statuses.Row("Message stream 'missing' is not valid");
		Assert.Equal(StatusResultType.Error, row.ResultType);
		Assert.Contains("1226", row.Message);
		// The token was accepted, so it is still reported as valid.
		Assert.Equal(StatusResultType.Success, statuses.Row("Postmark:ServerToken is valid").ResultType);
	}

	[Fact]
	public async Task Reports_an_archived_message_stream()
	{
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound", archivedAt: new DateTime(2024, 5, 1)));

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Message stream 'outbound'");

		Assert.Equal(StatusResultType.Error, row.ResultType);
		Assert.Contains("archived on 2024-05-01", row.Message);
	}

	[Theory]
	[InlineData("Broadcasts", StatusResultType.Warning)]
	[InlineData("Inbound", StatusResultType.Error)]
	public async Task Reports_a_message_stream_of_the_wrong_type(string streamType, StatusResultType expected)
	{
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound", streamType));

		Assert.Equal(expected, (await GetStatusesAsync()).Row("Message stream 'outbound'").ResultType);
	}

	[Theory]
	[InlineData("")]
	[InlineData("not an address")]
	public async Task Reports_a_missing_or_invalid_From(string from)
	{
		_settings.From = from;

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Sender address");

		Assert.Equal(StatusResultType.Error, row.ResultType);
		Assert.Empty(row.Actions);
	}

	[Fact]
	public async Task Reports_which_setting_the_sender_address_comes_from()
	{
		_settings.From = "";
		_globalSettings.Smtp = new SmtpSettings { From = "site@example.com" };

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Sender address");

		Assert.Equal(StatusResultType.Success, row.ResultType);
		Assert.Contains("site@example.com", row.Message);
		Assert.Contains(SenderAddress.SmtpFromSetting, row.Message);
		Assert.Equal(SendTestEmailAlias, Assert.Single(row.Actions).Alias);
	}

	[Theory]
	[InlineData("", StatusResultType.Info)]
	[InlineData("noreply@example.com, example.org", StatusResultType.Success)]
	[InlineData("example.org, not a domain", StatusResultType.Warning)]
	public async Task Reports_the_verified_senders(string verifiedSenders, StatusResultType expected)
	{
		_settings.VerifiedSenders = verifiedSenders;

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Postmark:VerifiedSenders");

		Assert.Equal(expected, row.ResultType);
	}

	[Fact]
	public async Task Lists_the_verified_senders_and_invalid_entries()
	{
		_settings.VerifiedSenders = "example.org,noreply@example.com,not a domain";

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Postmark:VerifiedSenders");

		Assert.Contains("ignored: not a domain.", row.Message);
		Assert.Contains("Emails from noreply@example.com, example.org are sent", row.Message);
	}

	[Fact]
	public async Task Sends_the_test_email_from_the_fallback_sender_address()
	{
		_settings.From = "";
		_contentSettings.Notifications.Email = "notifications@example.com";

		HealthCheckStatus status = await ExecuteSendTestEmailAsync();

		Assert.Equal(StatusResultType.Success, status.ResultType);
		Assert.Contains("notifications@example.com", status.Message);
		Assert.Equal("notifications@example.com", Assert.Single(_api.Requests, r => r.Path == "/email").Property("From"));
	}

	[Fact]
	public async Task Send_test_email_sends_to_the_black_hole_address()
	{
		HealthCheckStatus status = await ExecuteSendTestEmailAsync();

		Assert.Equal(StatusResultType.Success, status.ResultType);
		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("/email", request.Path);
		Assert.Equal("test@blackhole.postmarkapp.com", request.Property("To"));
		Assert.Equal("noreply@example.com", request.Property("From"));
		Assert.Equal("PostmarkHealthCheck", request.Property("Tag"));
	}

	[Fact]
	public async Task Send_test_email_reports_a_Postmark_rejection()
	{
		_api.Respond("POST", "/email", 422, new { ErrorCode = 400, Message = "The 'From' address you supplied is not a Sender Signature." });

		HealthCheckStatus status = await ExecuteSendTestEmailAsync();

		Assert.Equal(StatusResultType.Error, status.ResultType);
		Assert.Contains("400", status.Message);
		Assert.Contains("not a Sender Signature", status.Message);
	}

	[Fact]
	public async Task Shows_no_test_email_row_before_a_test_email_is_sent()
	{
		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.DoesNotContain(statuses, s => s.Message.StartsWith("Last test email", StringComparison.Ordinal));
	}

	// The backoffice ignores the status an action returns and reruns the checks, so the result must show up there.
	[Fact]
	public async Task Shows_a_rejected_test_email_when_the_checks_rerun()
	{
		_api.Respond("POST", "/email", 422, new { ErrorCode = 400, Message = "The 'From' address you supplied is not a Sender Signature." });
		await ExecuteSendTestEmailAsync();

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		HealthCheckStatus row = statuses.Row("Last test email");
		Assert.Equal(StatusResultType.Error, row.ResultType);
		Assert.Contains("2026-01-01 00:00:00 UTC", row.Message);
		Assert.Contains("not a Sender Signature", row.Message);
		Assert.Equal(statuses.IndexOf(statuses.Row("Sender address")) + 1, statuses.IndexOf(row));
	}

	[Fact]
	public async Task Shows_an_accepted_test_email_when_the_checks_rerun()
	{
		await ExecuteSendTestEmailAsync();

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Last test email");

		Assert.Equal(StatusResultType.Success, row.ResultType);
		Assert.Contains("Postmark accepted a test email from noreply@example.com", row.Message);
	}

	[Fact]
	public async Task Shows_an_unreachable_Postmark_test_email_when_the_checks_rerun()
	{
		string unreachable = _api.BaseUri;
		await _api.DisposeAsync();
		_api = await FakePostmarkApi.StartAsync(); // Serves the rerun's checks; the test email goes to the stopped one.

		await ExecuteSendTestEmailAsync(new TestPostmarkEmailSender(_monitor, new ListLogger<PostmarkEmailSender>(), unreachable));

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Last test email");

		Assert.Equal(StatusResultType.Error, row.ResultType);
		Assert.Contains("could not be sent", row.Message);
	}

	[Theory]
	[InlineData("From")]
	[InlineData("MessageStream")]
	[InlineData("ServerToken")]
	public async Task Hides_the_last_test_email_once_the_settings_change(string setting)
	{
		await ExecuteSendTestEmailAsync();

		switch (setting)
		{
			case "From": _settings.From = "other@example.com"; break;
			case "MessageStream": _settings.MessageStream = "other-stream"; break;
			default: _settings.ServerToken = "99999999-2222-3333-4444-55555555abcd"; break;
		}

		List<HealthCheckStatus> statuses = await GetStatusesAsync();

		Assert.DoesNotContain(statuses, s => s.Message.StartsWith("Last test email", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Shows_only_the_latest_test_email()
	{
		_api.Respond("POST", "/email", 422, new { ErrorCode = 400, Message = "The 'From' address you supplied is not a Sender Signature." });
		await ExecuteSendTestEmailAsync();
		_api.Respond("POST", "/email", 200, new { ErrorCode = 0, Message = "OK", MessageID = Guid.NewGuid(), SubmittedAt = DateTime.UtcNow, To = "test@blackhole.postmarkapp.com" });
		await ExecuteSendTestEmailAsync();

		HealthCheckStatus row = (await GetStatusesAsync()).Row("Last test email");

		Assert.Equal(StatusResultType.Success, row.ResultType);
	}

	[Fact]
	public async Task Send_test_email_refuses_when_Postmark_is_not_the_sender()
	{
		HealthCheckStatus status = await ExecuteSendTestEmailAsync(new OtherEmailSender());

		Assert.Equal(StatusResultType.Error, status.ResultType);
		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Unknown_action_reports_an_error()
	{
		PostmarkHealthCheck healthCheck = CreateHealthCheck();

		HealthCheckStatus status = await healthCheck.ExecuteActionAsync(new HealthCheckAction("somethingElse", healthCheck.Id));

		Assert.Equal(StatusResultType.Error, status.ResultType);
		Assert.Empty(_api.Requests);
	}

	private PostmarkHealthCheck CreateHealthCheck(IEmailSender? emailSender = null)
		=> new TestPostmarkHealthCheck(
			_monitor,
			emailSender ?? _postmarkSender,
			_testEmailResults,
			new ListLogger<PostmarkHealthCheck>(),
			_api.BaseUri,
			_globalSettings,
			_contentSettings);

	private async Task<List<HealthCheckStatus>> GetStatusesAsync(IEmailSender? emailSender = null)
		=> [.. await CreateHealthCheck(emailSender).GetStatusAsync()];

	private Task<HealthCheckStatus> ExecuteSendTestEmailAsync(IEmailSender? emailSender = null)
	{
		PostmarkHealthCheck healthCheck = CreateHealthCheck(emailSender);
		return healthCheck.ExecuteActionAsync(new HealthCheckAction(SendTestEmailAlias, healthCheck.Id));
	}
}
