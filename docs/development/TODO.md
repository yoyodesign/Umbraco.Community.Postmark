# TODO

Open items from the code review of the Postmark email sender
([`PostmarkEmailSender.cs`](../../src/Umbraco.Community.Postmark/Mail/PostmarkEmailSender.cs)).
None of these block basic sending; they cover edge cases where it behaves worse than Umbraco's built-in SMTP sender.

Tests live in [`tests/Umbraco.Community.Postmark.Tests`](../../tests/Umbraco.Community.Postmark.Tests).

## Email sending

### Report Postmark availability with `IsEmailAvailableAsync`
Umbraco 17.9 added `IEmailSender.IsEmailConfigured()` and `IsEmailAvailableAsync()`. Before looking up the user,
password reset calls `IsEmailAvailableAsync`, and when it returns false the login screen shows a "password reset
unavailable" message instead of attempting a send. The default implementations just call `CanSendRequiredEmail()`,
so a bad token or archived stream is only discovered when a send fails.

- Implement `IsEmailAvailableAsync` with the same `GET /message-streams/{id}` lookup the health check uses, cached
  briefly as the interface docs allow.
- Implement `IsEmailConfigured()` and keep `CanSendRequiredEmail()` (obsolete, removed in Umbraco 19) delegating to it.

## Packaging

### Add NuGet package metadata
Needed before publishing as an Umbraco community package. The csproj has no license, repository URL, icon,
package README or tags (such as `umbraco-marketplace`).

## Parked

### Enforce Postmark's recipient limit
Postmark accepts at most 50 recipients (To, Cc and Bcc together) per message and rejects the email otherwise.
Checking this before sending would only replace Postmark's error with our own, so it isn't worth doing unless
Umbraco starts sending to large recipient lists.

### Add a timeout to the Postmark call
`SendMessageAsync` has no timeout or cancellation, so a slow Postmark API holds up the password-reset or user-invite
request for as long as the SDK's shared `HttpClient` allows. Not a concern for now.

If picked up: avoid `.WaitAsync(timeout)`, which stops waiting but leaves the request running and throws a
`TimeoutException` the sender doesn't catch or log. Instead, set the client's `ClientFactory` (public in Postmark
5.4.1) to an `ISimpleHttpClient` wrapping an `HttpClient` with the timeout, so the request is actually cancelled.
Note that `ClientFactory` is static, so it applies to every `PostmarkClient` in the process.
