using Microsoft.Extensions.Logging;
using Postmark.Exceptions;
using Postmark.Model.MessageStreams;
using PostmarkDotNet;
using PostmarkDotNet.Exceptions;

namespace Umbraco.Community.Postmark.Mail;

/// <summary>
/// The outcome of one <c>GET /message-streams/{stream_ID}</c> request: the stream, a Postmark API error, or a
/// connection failure.
/// </summary>
/// <remarks>
/// The request is authenticated with the server token, so it checks the token and the message stream at once:
/// Postmark error 10 means the token was rejected, and any other result means the token was accepted.
/// </remarks>
internal sealed record MessageStreamLookup(
	PostmarkMessageStream? Stream,
	int? ErrorCode,
	string? ErrorMessage,
	Exception? ConnectionError)
{
	/// <summary>Postmark API error code for a missing or invalid server token.</summary>
	public const int InvalidServerTokenErrorCode = 10;

	/// <summary>True when Postmark was reached and accepted the server token.</summary>
	public bool TokenAccepted => ConnectionError is null && ErrorCode != InvalidServerTokenErrorCode;

	/// <summary>
	/// True when the stream exists, is not archived and can send email: a transactional or broadcast stream.
	/// </summary>
	public bool CanSend => Stream is { ArchivedAt: null } stream && stream.MessageStreamType != MessageStreamType.Inbound;

	/// <summary>
	/// Looks up a message stream, giving up after <paramref name="timeout"/>. Never throws for Postmark errors or
	/// connection failures; they are logged as warnings and returned in the result.
	/// </summary>
	public static async Task<MessageStreamLookup> RunAsync(
		PostmarkClient client,
		string streamId,
		TimeSpan timeout,
		ILogger logger)
	{
		try
		{
			PostmarkMessageStream stream = await client.GetMessageStream(streamId).WaitAsync(timeout);
			return new MessageStreamLookup(stream, null, null, null);
		}
		catch (PostmarkValidationException ex)
		{
			logger.LogWarning(
				ex,
				"Postmark rejected the lookup of message stream '{StreamId}': {ErrorCode} {ErrorMessage}",
				streamId,
				ex.Response?.ErrorCode,
				ex.Response?.Message);

			return new MessageStreamLookup(null, ex.Response?.ErrorCode, ex.Response?.Message ?? ex.Message, null);
		}
		catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or PostmarkResponseException)
		{
			logger.LogWarning(ex, "Could not reach the Postmark API to look up message stream '{StreamId}'.", streamId);
			return new MessageStreamLookup(null, null, null, ex);
		}
	}
}
