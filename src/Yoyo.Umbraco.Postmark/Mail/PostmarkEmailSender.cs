using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Postmark.Exceptions;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models.Email;
using Yoyo.Umbraco.Postmark.Configuration;

namespace Yoyo.Umbraco.Postmark.Mail;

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
public class PostmarkEmailSender : IEmailSender
{
    private const string DefaultAttachmentContentType = "application/octet-stream";

    private readonly IOptionsMonitor<PostmarkSettings> _settings;
    private readonly ILogger<PostmarkEmailSender> _logger;
    private readonly Lock _clientLock = new();
    private PostmarkClient? _client;
    private string? _clientToken;

    public PostmarkEmailSender(IOptionsMonitor<PostmarkSettings> settings, ILogger<PostmarkEmailSender> logger)
    {
        _settings = settings;
        _logger = logger;
    }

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
        PostmarkSettings settings = _settings.CurrentValue;
        return string.IsNullOrWhiteSpace(settings.ServerToken) == false
            && string.IsNullOrWhiteSpace(settings.From) == false;
    }

    private async Task SendInternalAsync(EmailMessage message, string emailType)
    {
        ArgumentNullException.ThrowIfNull(message);

        PostmarkSettings settings = _settings.CurrentValue;

        if (string.IsNullOrWhiteSpace(settings.ServerToken))
        {
            _logger.LogWarning(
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

        // Keep the sender Umbraco intended reachable when it was replaced by the verified Postmark sender.
        string? replyTo = JoinAddresses(message.ReplyTo);
        if (replyTo is null
            && string.IsNullOrWhiteSpace(message.From) == false
            && string.Equals(message.From.Trim(), from, StringComparison.OrdinalIgnoreCase) == false)
        {
            replyTo = message.From.Trim();
        }

        var postmarkMessage = new PostmarkMessage
        {
            From = from,
            To = JoinAddresses(message.To),
            Cc = JoinAddresses(message.Cc),
            Bcc = JoinAddresses(message.Bcc),
            ReplyTo = replyTo,
            Subject = message.Subject,
            MessageStream = string.IsNullOrWhiteSpace(settings.MessageStream) ? "outbound" : settings.MessageStream.Trim(),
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
                postmarkMessage.AddAttachment(attachment.Stream, attachment.FileName, DefaultAttachmentContentType, null);
            }
        }

        PostmarkResponse response;
        try
        {
            response = await GetClient(settings.ServerToken).SendMessageAsync(postmarkMessage);
        }
        catch (PostmarkValidationException ex)
        {
            _logger.LogError(
                ex,
                "Postmark rejected {EmailType} email: {ErrorCode} {ErrorMessage}",
                emailType,
                ex.Response?.ErrorCode,
                ex.Response?.Message);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or PostmarkResponseException)
        {
            _logger.LogError(ex, "Failed to reach Postmark while sending {EmailType} email.", emailType);
            throw;
        }

        if (response.Status != PostmarkStatus.Success)
        {
            _logger.LogError(
                "Postmark rejected {EmailType} email: {ErrorCode} {ErrorMessage}",
                emailType,
                response.ErrorCode,
                response.Message);

            throw new InvalidOperationException(
                $"Postmark failed to send {emailType} email ({response.ErrorCode}): {response.Message}");
        }

        _logger.LogInformation(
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
                _client = new PostmarkClient(serverToken);
                _clientToken = serverToken;
            }

            return _client;
        }
    }

    private static string? JoinAddresses(IEnumerable<string?>? addresses)
    {
        if (addresses is null)
        {
            return null;
        }

        string joined = string.Join(",", addresses.Where(a => string.IsNullOrWhiteSpace(a) == false).Select(a => a!.Trim()));
        return joined.Length == 0 ? null : joined;
    }
}
