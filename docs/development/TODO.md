# TODO

Open items from the code review of the Postmark email sender
([`PostmarkEmailSender.cs`](../../src/Umbraco.Community.Postmark/Mail/PostmarkEmailSender.cs)).
None of these block basic sending; they cover edge cases where it behaves worse than Umbraco's built-in SMTP sender.

Tests live in [`tests/Umbraco.Community.Postmark.Tests`](../../tests/Umbraco.Community.Postmark.Tests).

## Packaging

### Add a package icon
The package has no icon, so NuGet and the Umbraco Marketplace show their defaults. Add a square PNG (128x128 or
larger) to the package project and set `PackageIcon` in the csproj.

## Sample site

### Move the Umbraco 19 sample site to Clean 19.0.0
On `main`, the sample site uses the Clean starter kit's release candidate, `19.0.0-rc04`, because Clean 19.0.0 isn't
on nuget.org yet. Update `Clean` in the site's `Directory.Packages.props` once it is. This only affects the sample
site, not the package.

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
