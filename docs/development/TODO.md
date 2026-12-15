# TODO

Open items from the code review of the Postmark email sender
([`PostmarkEmailSender.cs`](../../src/Umbraco.Community.Postmark/Mail/PostmarkEmailSender.cs)).
None of these block basic sending; they cover edge cases where it behaves worse than Umbraco's built-in SMTP sender.

Tests live in [`tests/Umbraco.Community.Postmark.Tests`](../../tests/Umbraco.Community.Postmark.Tests). Some of them
pin down the current behaviour described below; update them as each item is fixed.

## Email sending

### Validate and normalise recipient addresses
Each non-blank To/Cc/Bcc/Reply-To entry is passed to Postmark as is. Umbraco's SMTP sender parses every address
and silently drops invalid ones, failing only when no valid To address is left. With Postmark, one bad Cc or Bcc
fails the whole email (Postmark error 300, "Invalid To/Cc/Bcc").

- Parse each entry with `System.Net.Mail.MailAddress.TryCreate`, re-emit it as `address` or `"Display Name" <address>`
  (escaping quotes in the display name), and skip invalid entries with a warning.
- Apply the same parsing to the Reply-To built from Umbraco's original From when `Postmark:From` replaces it.
- Throw only if To ends up empty.
- Optionally enforce Postmark's limit of 50 recipients per message.
- Update `Skips_blank_addresses_and_trims_the_rest` in `PostmarkEmailSenderTests`.

### Send attachments with their real content type
Every attachment is sent as `application/octet-stream`. Umbraco's SMTP sender works out the type from the file
name, so PDFs and images arrive with their proper types.

- Look the type up with `FileExtensionContentTypeProvider.TryGetContentType(fileName, ...)`, falling back to
  `application/octet-stream`. This needs `<FrameworkReference Include="Microsoft.AspNetCore.App" />` in the csproj.
- Skip attachments with a null stream (they currently throw a `NullReferenceException`).
- Rewind seekable streams that aren't at position 0.
- Update `Sends_attachments_as_base64` in `PostmarkEmailSenderTests`, which asserts the current octet-stream type.

### Don't reveal which accounts exist through password-reset failures
A password-reset email is only sent for existing users. If Postmark rejects it (for example 406 inactive recipient
or 412 account pending approval), the request returns a 500, while an unknown email address returns success.
That difference lets someone check which addresses have accounts. Umbraco's SMTP sender behaves the same way, but
Postmark rejects far more often in normal use.

- First confirm the 500-versus-success difference against a running site.
- For `emailType == Constants.Web.EmailTypes.PasswordReset`, log the failure and return without rethrowing.
- Keep throwing for user invites, so the backoffice shows the error.

### Fall back to Umbraco's own From setting
The sender only reads `Postmark:From`. Umbraco's SMTP sender also uses `Umbraco:CMS:Global:Smtp:From`.

- Inject `IOptionsMonitor<GlobalSettings>` and fall back to `Smtp.From` when `Postmark:From` is empty
  (including in `CanSendRequiredEmail()`).
- Update the health check's `CheckFrom` and the `PostmarkSettings.From` doc comment, which both say email isn't
  sent without `Postmark:From`.

## Packaging

### Add NuGet package metadata
Needed before publishing as an Umbraco community package. The csproj has no license, repository URL, icon,
package README or tags (such as `umbraco-marketplace`).

## Parked

### Add a timeout to the Postmark call
`SendMessageAsync` has no timeout or cancellation, so a slow Postmark API holds up the password-reset or user-invite
request for as long as the SDK's shared `HttpClient` allows. Not a concern for now.

If picked up: avoid `.WaitAsync(timeout)`, which stops waiting but leaves the request running and throws a
`TimeoutException` the sender doesn't catch or log. Instead, set the client's `ClientFactory` (public in Postmark
5.4.1) to an `ISimpleHttpClient` wrapping an `HttpClient` with the timeout, so the request is actually cancelled.
Note that `ClientFactory` is static, so it applies to every `PostmarkClient` in the process.
