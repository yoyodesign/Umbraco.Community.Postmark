using Umbraco.Cms.Core.HealthChecks;

namespace Umbraco.Community.Postmark.HealthChecks;

/// <summary>
/// Remembers the result of the Postmark health check's last <c>Send test email</c> action, so the health check can
/// show it as a row.
/// </summary>
/// <remarks>
/// The backoffice discards the status an action returns: it only checks that the request succeeded, then runs the
/// group's checks again and shows those. So the action's result only reaches the editor through that rerun.
/// Health checks are transient, so the result is kept in this singleton instead. It lives in memory and is lost when
/// the site restarts.
/// </remarks>
public sealed class PostmarkTestEmailResults
{
	private Entry? _last;

	internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;

	internal void Record(string serverToken, string from, string streamId, StatusResultType resultType, string message)
		=> _last = new Entry(serverToken, from, streamId, resultType, message, TimeProvider.GetUtcNow());

	/// <summary>
	/// The last result, if it was for these settings. A result for other settings says nothing about the current ones.
	/// </summary>
	internal Entry? GetLast(string serverToken, string from, string streamId)
		=> _last is { } last
			&& last.ServerToken == serverToken
			&& string.Equals(last.From, from, StringComparison.OrdinalIgnoreCase)
			&& last.StreamId == streamId
				? last
				: null;

	internal sealed record Entry(
		string ServerToken,
		string From,
		string StreamId,
		StatusResultType ResultType,
		string Message,
		DateTimeOffset SentAt);
}
