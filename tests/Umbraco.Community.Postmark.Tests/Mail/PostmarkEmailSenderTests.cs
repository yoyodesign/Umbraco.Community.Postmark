using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PostmarkDotNet.Exceptions;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models.Email;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.Mail;
using Umbraco.Community.Postmark.Tests.Infrastructure;

namespace Umbraco.Community.Postmark.Tests.Mail;

public sealed class PostmarkEmailSenderTests : IAsyncLifetime
{
	private const string ServerToken = "11111111-2222-3333-4444-555555555555";
	private const string VerifiedFrom = "noreply@example.com";

	private readonly PostmarkSettings _settings = new() { ServerToken = ServerToken, From = VerifiedFrom };
	private readonly GlobalSettings _globalSettings = new();
	private readonly ContentSettings _contentSettings = new();
	private readonly ListLogger<PostmarkEmailSender> _logger = new();
	private FakePostmarkApi _api = null!;
	private PostmarkEmailSender _sender = null!;

	public async ValueTask InitializeAsync()
	{
		_api = await FakePostmarkApi.StartAsync();
		_sender = new TestPostmarkEmailSender(
			new TestOptionsMonitor<PostmarkSettings>(_settings), _logger, _api.BaseUri, _globalSettings, _contentSettings);
	}

	public ValueTask DisposeAsync() => _api.DisposeAsync();

	[Fact]
	public async Task Sends_message_fields_to_Postmark()
	{
		var message = new EmailMessage(
			from: null,
			to: ["to1@example.com", "to2@example.com"],
			cc: ["cc@example.com"],
			bcc: ["bcc@example.com"],
			replyTo: null,
			subject: "Reset your password",
			body: "<p>Hello</p>",
			isBodyHtml: true,
			attachments: null);

		await _sender.SendAsync(message, "PasswordReset");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("POST", request.Method);
		Assert.Equal("/email", request.Path);
		Assert.Equal(ServerToken, request.Headers["X-Postmark-Server-Token"]);
		Assert.Equal(VerifiedFrom, request.Property("From"));
		Assert.Equal("to1@example.com,to2@example.com", request.Property("To"));
		Assert.Equal("cc@example.com", request.Property("Cc"));
		Assert.Equal("bcc@example.com", request.Property("Bcc"));
		Assert.Equal("Reset your password", request.Property("Subject"));
		Assert.Equal("<p>Hello</p>", request.Property("HtmlBody"));
		Assert.Null(request.Property("TextBody"));
		Assert.Equal("PasswordReset", request.Property("Tag"));
		Assert.Equal(PostmarkSettings.DefaultMessageStream, request.Property("MessageStream"));
	}

	[Fact]
	public async Task Sends_plain_text_body_as_TextBody()
	{
		await _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Plain text", isBodyHtml: false), "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("Plain text", request.Property("TextBody"));
		Assert.Null(request.Property("HtmlBody"));
	}

	[Fact]
	public async Task Logs_the_Postmark_message_id_on_success()
	{
		await _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("b7bc2f4a-e38e-4336-af7d-e6c392c2f817"));
	}

	[Fact]
	public async Task Uses_the_configured_message_stream()
	{
		_settings.MessageStream = "  umbraco  ";

		await _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Equal("umbraco", Assert.Single(_api.Requests).Property("MessageStream"));
	}

	[Fact]
	public async Task Leaves_Tag_empty_when_email_type_is_blank()
	{
		await _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "  ");

		Assert.Null(Assert.Single(_api.Requests).Property("Tag"));
	}

	[Fact]
	public async Task Replaces_From_with_Postmark_From_and_moves_original_to_ReplyTo()
	{
		await _sender.SendAsync(new EmailMessage("editor@customer.com", "to@example.com", "Invite", "Body", false), "UserInvite");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal(VerifiedFrom, request.Property("From"));
		Assert.Equal("editor@customer.com", request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Keeps_explicit_ReplyTo_when_From_is_replaced()
	{
		var message = new EmailMessage(
			"editor@customer.com", ["to@example.com"], null, null, ["support@customer.com", " ", "help@customer.com"],
			"Subject", "Body", false, null);

		await _sender.SendAsync(message, "Notification");

		Assert.Equal("support@customer.com,help@customer.com", Assert.Single(_api.Requests).Property("ReplyTo"));
	}

	[Fact]
	public async Task Does_not_set_ReplyTo_when_original_From_matches_Postmark_From()
	{
		await _sender.SendAsync(new EmailMessage(" NoReply@Example.com ", "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Null(Assert.Single(_api.Requests).Property("ReplyTo"));
	}

	[Fact]
	public async Task Compares_From_addresses_ignoring_display_names()
	{
		await _sender.SendAsync(new EmailMessage("Site <noreply@example.com>", "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Null(Assert.Single(_api.Requests).Property("ReplyTo"));
	}

	[Fact]
	public async Task Keeps_the_display_name_of_the_replaced_From()
	{
		await _sender.SendAsync(new EmailMessage("Jane Editor <editor@customer.com>", "to@example.com", "Invite", "Body", false), "UserInvite");

		Assert.Equal("\"Jane Editor\" <editor@customer.com>", Assert.Single(_api.Requests).Property("ReplyTo"));
	}

	[Fact]
	public async Task Does_not_use_an_invalid_replaced_From_as_ReplyTo()
	{
		await _sender.SendAsync(new EmailMessage("not an address", "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Null(Assert.Single(_api.Requests).Property("ReplyTo"));
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("as Reply-To"));
	}

	[Fact]
	public async Task Falls_back_to_the_replaced_From_when_every_ReplyTo_is_invalid()
	{
		var message = new EmailMessage(
			"editor@customer.com", ["to@example.com"], null, null, ["not an address"], "Subject", "Body", false, null);

		await _sender.SendAsync(message, "Notification");

		Assert.Equal("editor@customer.com", Assert.Single(_api.Requests).Property("ReplyTo"));
	}

	[Fact]
	public async Task Falls_back_to_Smtp_From_and_moves_the_message_From_to_ReplyTo()
	{
		_settings.From = "";
		_globalSettings.Smtp = new SmtpSettings { From = "site@example.com" };
		_contentSettings.Notifications.Email = "notifications@example.com";

		await _sender.SendAsync(new EmailMessage("editor@customer.com", "to@example.com", "Subject", "Body", false), "UserInvite");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("site@example.com", request.Property("From"));
		Assert.Equal("editor@customer.com", request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Falls_back_to_Notifications_Email_when_Smtp_From_is_not_configured()
	{
		_settings.From = "";
		_contentSettings.Notifications.Email = "notifications@example.com";

		await _sender.SendAsync(new EmailMessage("notifications@example.com", "to@example.com", "Subject", "Body", false), "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("notifications@example.com", request.Property("From"));
		Assert.Null(request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Prefers_Postmark_From_to_Smtp_From()
	{
		_globalSettings.Smtp = new SmtpSettings { From = "site@example.com" };

		await _sender.SendAsync(new EmailMessage("site@example.com", "to@example.com", "Subject", "Body", false), "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal(VerifiedFrom, request.Property("From"));
		Assert.Equal("site@example.com", request.Property("ReplyTo"));
	}

	[Theory]
	[InlineData("sales@customer.com")]
	[InlineData("customer.com")]
	public async Task Keeps_a_verified_message_From_and_adds_no_ReplyTo(string verifiedSenders)
	{
		_settings.VerifiedSenders = verifiedSenders;

		await _sender.SendAsync(
			new EmailMessage("Sales <sales@customer.com>", "to@example.com", "Subject", "Body", false), "UmbracoFormsWorkflow");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("\"Sales\" <sales@customer.com>", request.Property("From"));
		Assert.Null(request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Keeps_the_message_ReplyTo_with_a_verified_message_From()
	{
		_settings.VerifiedSenders = "customer.com";
		var message = new EmailMessage(
			"sales@customer.com", ["to@example.com"], null, null, ["visitor@example.net"], "Subject", "Body", false, null);

		await _sender.SendAsync(message, "UmbracoFormsWorkflow");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("sales@customer.com", request.Property("From"));
		Assert.Equal("visitor@example.net", request.Property("ReplyTo"));
	}

	[Theory]
	[InlineData("other@customer.com")]
	[InlineData("mail.customer.com")]
	[InlineData("not a domain")]
	[InlineData("")]
	public async Task Replaces_a_message_From_that_is_not_a_verified_sender(string verifiedSenders)
	{
		_settings.VerifiedSenders = verifiedSenders;

		await _sender.SendAsync(new EmailMessage("sales@customer.com", "to@example.com", "Subject", "Body", false), "UserInvite");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal(VerifiedFrom, request.Property("From"));
		Assert.Equal("sales@customer.com", request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Uses_message_From_when_no_sender_address_is_configured()
	{
		_settings.From = " ";

		await _sender.SendAsync(new EmailMessage("site@example.com", "to@example.com", "Subject", "Body", false), "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("site@example.com", request.Property("From"));
		Assert.Null(request.Property("ReplyTo"));
	}

	[Fact]
	public async Task Throws_without_sending_when_there_is_no_From_address()
	{
		_settings.From = "";

		await Assert.ThrowsAsync<InvalidOperationException>(
			() => _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "Notification"));

		Assert.Empty(_api.Requests);
	}

	[Fact]
	public async Task Logs_a_warning_and_sends_nothing_when_server_token_is_missing()
	{
		_settings.ServerToken = "";

		await _sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "Notification");

		Assert.Empty(_api.Requests);
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("ServerToken"));
	}

	[Fact]
	public async Task Throws_on_null_message()
		=> await Assert.ThrowsAsync<ArgumentNullException>(() => _sender.SendAsync(null!, "Notification"));

	[Fact]
	public async Task Skips_blank_addresses_and_trims_the_rest()
	{
		var message = new EmailMessage(
			null, [" to@example.com ", "", null, "  "], [" ", ""], null, null, "Subject", "Body", false, null);

		await _sender.SendAsync(message, "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("to@example.com", request.Property("To"));
		Assert.Null(request.Property("Cc"));
		Assert.Null(request.Property("Bcc"));
		Assert.DoesNotContain(_logger.Entries, e => e.Level == LogLevel.Warning);
	}

	[Fact]
	public async Task Skips_invalid_addresses_with_a_warning_and_sends_to_the_rest()
	{
		var message = new EmailMessage(
			null,
			["to@example.com", "not an address"],
			["cc@example.com", "cc@@example.com"],
			["missing-at.example.com"],
			null, "Subject", "Body", false, null);

		await _sender.SendAsync(message, "Notification");

		RecordedRequest request = Assert.Single(_api.Requests);
		Assert.Equal("to@example.com", request.Property("To"));
		Assert.Equal("cc@example.com", request.Property("Cc"));
		Assert.Null(request.Property("Bcc"));
		Assert.Equal(3, _logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.StartsWith("Skipping", StringComparison.Ordinal)));
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Bcc address missing-at.example.com"));
	}

	[Theory]
	[InlineData("not an address")]
	[InlineData(" ")]
	public async Task Throws_without_sending_when_there_is_no_valid_To_address(string to)
	{
		var message = new EmailMessage(null, [to], ["cc@example.com"], null, null, "Subject", "Body", false, null);

		InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _sender.SendAsync(message, "Notification"));

		Assert.Contains("no valid To address", ex.Message);
		Assert.Empty(_api.Requests);
	}

	[Theory]
	[InlineData("jane@example.com", "jane@example.com")]
	[InlineData("Jane Doe <jane@example.com>", "\"Jane Doe\" <jane@example.com>")]
	[InlineData("\"Doe, Jane\" <jane@example.com>", "\"Doe, Jane\" <jane@example.com>")]
	[InlineData("\"Jane \\\"JD\\\" Doe\" <jane@example.com>", "\"Jane \\\"JD\\\" Doe\" <jane@example.com>")]
	[InlineData("<jane@example.com>", "jane@example.com")]
	public async Task Normalises_addresses_and_display_names(string input, string expected)
	{
		await _sender.SendAsync(new EmailMessage(null, input, "Subject", "Body", false), "Notification");

		Assert.Equal(expected, Assert.Single(_api.Requests).Property("To"));
	}

	[Fact]
	public async Task Splits_a_comma_separated_list_in_one_entry()
	{
		await _sender.SendAsync(new EmailMessage(null, "a@example.com, B <b@example.com>", "Subject", "Body", false), "Notification");

		Assert.Equal("a@example.com,\"B\" <b@example.com>", Assert.Single(_api.Requests).Property("To"));
	}

	[Fact]
	public async Task Sends_attachments_as_base64()
	{
		byte[] content = Encoding.UTF8.GetBytes("PDF content");
		var message = new EmailMessage(
			null, ["to@example.com"], null, null, null, "Subject", "Body", false,
			[new EmailMessageAttachment(new MemoryStream(content), "report.pdf")]);

		await _sender.SendAsync(message, "Notification");

		JsonElement attachment = Assert.Single(Assert.Single(_api.Requests).Json.GetProperty("Attachments").EnumerateArray());
		Assert.Equal("report.pdf", attachment.GetProperty("Name").GetString());
		Assert.Equal(content, Convert.FromBase64String(attachment.GetProperty("Content").GetString()!));
		Assert.Equal("application/pdf", attachment.GetProperty("ContentType").GetString());
	}

	[Theory]
	[InlineData("report.pdf", "application/pdf")]
	[InlineData("photo.JPG", "image/jpeg")]
	[InlineData("logo.png", "image/png")]
	[InlineData("notes.txt", "text/plain")]
	[InlineData("data.csv", "text/csv")]
	[InlineData("letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
	[InlineData("archive.unknownext", "application/octet-stream")]
	[InlineData("README", "application/octet-stream")]
	[InlineData("", "application/octet-stream")]
	public async Task Sends_attachments_with_the_content_type_for_their_extension(string fileName, string expected)
	{
		await SendWithAttachmentsAsync(new EmailMessageAttachment(new MemoryStream([1, 2, 3]), fileName));

		JsonElement attachment = Assert.Single(Assert.Single(_api.Requests).Json.GetProperty("Attachments").EnumerateArray());
		Assert.Equal(expected, attachment.GetProperty("ContentType").GetString());
	}

	[Fact]
	public async Task Skips_attachments_without_a_stream_with_a_warning()
	{
		await SendWithAttachmentsAsync(
			new EmailMessageAttachment(null!, "missing.pdf"),
			new EmailMessageAttachment(new MemoryStream([1, 2, 3]), "present.pdf"));

		JsonElement attachment = Assert.Single(Assert.Single(_api.Requests).Json.GetProperty("Attachments").EnumerateArray());
		Assert.Equal("present.pdf", attachment.GetProperty("Name").GetString());
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("missing.pdf"));
	}

	[Fact]
	public async Task Sends_the_whole_attachment_when_the_stream_is_not_at_the_start()
	{
		byte[] content = Encoding.UTF8.GetBytes("Whole file");
		var stream = new MemoryStream();
		stream.Write(content); // Left positioned at the end, as after writing.

		await SendWithAttachmentsAsync(new EmailMessageAttachment(stream, "file.txt"));

		JsonElement attachment = Assert.Single(Assert.Single(_api.Requests).Json.GetProperty("Attachments").EnumerateArray());
		Assert.Equal(content, Convert.FromBase64String(attachment.GetProperty("Content").GetString()!));
	}

	private Task SendWithAttachmentsAsync(params EmailMessageAttachment[] attachments)
		=> _sender.SendAsync(
			new EmailMessage(null, ["to@example.com"], null, null, null, "Subject", "Body", false, attachments),
			"Notification");

	[Fact]
	public async Task Uses_the_new_server_token_after_settings_change()
	{
		var message = new EmailMessage(null, "to@example.com", "Subject", "Body", false);
		await _sender.SendAsync(message, "Notification");

		_settings.ServerToken = "new-token";
		await _sender.SendAsync(message, "Notification");

		Assert.Equal([ServerToken, "new-token"], _api.Requests.Select(r => r.Headers["X-Postmark-Server-Token"]));
	}

	[Fact]
	public async Task Logs_and_rethrows_when_Postmark_rejects_the_email()
	{
		_api.Respond("POST", "/email", 422, new { ErrorCode = 300, Message = "Invalid 'To' address: 'to@example'." });

		PostmarkValidationException ex = await Assert.ThrowsAsync<PostmarkValidationException>(
			() => _sender.SendAsync(new EmailMessage(null, "to@example", "Subject", "Body", false), "Notification"));

		Assert.Equal(300, ex.Response.ErrorCode);
		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("300"));
	}

	[Fact]
	public async Task Logs_and_rethrows_when_Postmark_cannot_be_reached()
	{
		string unreachable = _api.BaseUri;
		await _api.DisposeAsync();
		_api = await FakePostmarkApi.StartAsync(); // So DisposeAsync still has something to stop.
		var sender = new TestPostmarkEmailSender(new TestOptionsMonitor<PostmarkSettings>(_settings), _logger, unreachable);

		await Assert.ThrowsAnyAsync<Exception>(
			() => sender.SendAsync(new EmailMessage(null, "to@example.com", "Subject", "Body", false), "Notification"));

		Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Failed to reach Postmark"));
	}

	[Theory]
	[InlineData("token", "noreply@example.com", true)]
	[InlineData("", "noreply@example.com", false)]
	[InlineData(" ", "noreply@example.com", false)]
	[InlineData("token", "", false)]
	[InlineData("token", " ", false)]
	public void IsEmailConfigured_needs_server_token_and_sender_address(string serverToken, string from, bool expected)
	{
		_settings.ServerToken = serverToken;
		_settings.From = from;

		Assert.Equal(expected, _sender.IsEmailConfigured());
#pragma warning disable CS0618 // Still implemented for callers that haven't moved to IsEmailConfigured.
		Assert.Equal(expected, _sender.CanSendRequiredEmail());
#pragma warning restore CS0618
		Assert.Empty(_api.Requests);
	}

	[Theory]
	[InlineData("smtp@example.com", null)]
	[InlineData(null, "notifications@example.com")]
	public void IsEmailConfigured_accepts_a_fallback_sender_address(string? smtpFrom, string? notificationsEmail)
	{
		_settings.From = "";
		_globalSettings.Smtp = smtpFrom is null ? null : new SmtpSettings { From = smtpFrom };
		_contentSettings.Notifications.Email = notificationsEmail;

		Assert.True(_sender.IsEmailConfigured());
	}
}
