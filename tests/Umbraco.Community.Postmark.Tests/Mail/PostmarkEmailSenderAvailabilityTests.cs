using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Mail;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.Mail;
using Umbraco.Community.Postmark.Tests.Infrastructure;

namespace Umbraco.Community.Postmark.Tests.Mail;

public sealed class PostmarkEmailSenderAvailabilityTests : IAsyncLifetime
{
	private const string ServerToken = "11111111-2222-3333-4444-555555555555";

	private readonly PostmarkSettings _settings = new() { ServerToken = ServerToken, From = "noreply@example.com" };
	private readonly ListLogger<PostmarkEmailSender> _logger = new();
	private readonly ManualTimeProvider _time = new();
	private FakePostmarkApi _api = null!;
	private PostmarkEmailSender _sender = null!;

	public async ValueTask InitializeAsync()
	{
		_api = await FakePostmarkApi.StartAsync();
		_sender = CreateSender(_api.BaseUri);
	}

	public ValueTask DisposeAsync() => _api.DisposeAsync();

	[Fact]
	public async Task Is_available_when_Postmark_accepts_the_token_and_stream()
	{
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("GET", request.Method);
		Assert.Equal("/message-streams/outbound", request.Path);
		Assert.Equal(ServerToken, request.Headers["X-Postmark-Server-Token"]);
	}

	[Fact]
	public async Task Checks_the_configured_message_stream()
	{
		_settings.MessageStream = " umbraco ";

		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		Assert.Equal("/message-streams/umbraco", Assert.Single(_api.Requests).Path);
	}

	[Fact]
	public async Task Is_called_by_Umbraco_through_the_interface()
	{
		IEmailSender sender = _sender;

		Assert.True(sender.IsEmailConfigured());
		Assert.True(await sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Single(_api.Requests);
	}

	[Theory]
	[InlineData("", "noreply@example.com")]
	[InlineData("token", "")]
	public async Task Is_unavailable_without_calling_Postmark_when_not_configured(string serverToken, string from)
	{
		_settings.ServerToken = serverToken;
		_settings.From = from;

		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Is_available_for_a_broadcast_stream()
	{
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound", "Broadcasts"));

		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task Is_unavailable_for_an_inbound_stream()
	{
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound", "Inbound"));

		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("cannot send email"));
	}

	[Fact]
	public async Task Is_unavailable_for_an_archived_stream()
	{
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound", archivedAt: new DateTime(2024, 5, 1)));

		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task Is_unavailable_when_Postmark_rejects_the_token()
	{
		_api.Respond("GET", "/message-streams/outbound", 401, new { ErrorCode = 10, Message = "Bad or missing Server API token." });

		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("10"));
	}

	[Fact]
	public async Task Is_unavailable_when_the_stream_does_not_exist()
	{
		_api.Respond("GET", "/message-streams/outbound", 422, new { ErrorCode = 1226, Message = "The message stream for the provided 'ID' was not found." });

		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task Is_unavailable_when_Postmark_cannot_be_reached()
	{
		string unreachable = _api.BaseUri;
		await _api.DisposeAsync();
		_api = await FakePostmarkApi.StartAsync(); // So DisposeAsync still has something to stop.

		Assert.False(await CreateSender(unreachable).IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Could not reach the Postmark API"));
	}

	[Fact]
	public async Task Reuses_an_available_result_until_it_expires()
	{
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		_time.Advance(PostmarkEmailSender.AvailableCacheDuration - TimeSpan.FromSeconds(1));
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Single(_api.Requests);

		_time.Advance(TimeSpan.FromSeconds(1));
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Equal(2, _api.Requests.Count);
	}

	[Fact]
	public async Task Rechecks_an_unavailable_result_sooner()
	{
		_api.Respond("GET", "/message-streams/outbound", 401, new { ErrorCode = 10, Message = "Bad or missing Server API token." });
		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		_time.Advance(PostmarkEmailSender.UnavailableCacheDuration - TimeSpan.FromSeconds(1));
		Assert.False(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Single(_api.Requests);

		// Postmark recovers; the next check after the short expiry notices.
		_api.Respond("GET", "/message-streams/outbound", 200, FakePostmarkApi.MessageStream("outbound"));
		_time.Advance(TimeSpan.FromSeconds(1));
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));
		Assert.Equal(2, _api.Requests.Count);
	}

	[Fact]
	public async Task Concurrent_callers_share_one_check()
	{
		bool[] results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken)));

		Assert.All(results, Assert.True);
		Assert.Single(_api.Requests);
	}

	[Fact]
	public async Task Checks_again_straight_away_when_the_settings_change()
	{
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		_settings.ServerToken = "new-token";
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		_settings.MessageStream = "umbraco";
		Assert.True(await _sender.IsEmailAvailableAsync(TestContext.Current.CancellationToken));

		Assert.Equal(
			[("new-token", "/message-streams/outbound"), ("new-token", "/message-streams/umbraco")],
			_api.Requests.Skip(1).Select(r => (r.Headers["X-Postmark-Server-Token"], r.Path)));
	}

	[Fact]
	public async Task Cancelling_stops_the_caller_waiting()
	{
		using var cancelled = new CancellationTokenSource();
		await cancelled.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sender.IsEmailAvailableAsync(cancelled.Token));
	}

	private PostmarkEmailSender CreateSender(string apiBaseUri)
		=> new TestPostmarkEmailSender(new TestOptionsMonitor<PostmarkSettings>(_settings), _logger, apiBaseUri) { TimeProvider = _time };
}
