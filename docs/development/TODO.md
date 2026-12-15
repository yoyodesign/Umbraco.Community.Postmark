# TODO

Open items from the code review of the Postmark email sender
([`PostmarkEmailSender.cs`](../../src/Umbraco.Community.Postmark/Mail/PostmarkEmailSender.cs)).
None of these block basic sending; they cover edge cases where it behaves worse than Umbraco's built-in SMTP sender.

## Email sending

### Validate and normalise recipient addresses
Each non-blank To/Cc/Bcc/Reply-To entry is passed to Postmark as is. Umbraco's SMTP sender parses every address
and silently drops invalid ones, failing only when no valid To address is left. With Postmark, one bad Cc or Bcc
fails the whole email (Postmark error 300, "Invalid To/Cc/Bcc").

- Parse each entry with `System.Net.Mail.MailAddress.TryCreate`, re-emit it as `address` or `"Display Name" <address>`
  (escaping quotes in the display name), and skip invalid entries with a warning.
- Throw only if To ends up empty.
- Optionally enforce Postmark's limit of 50 recipients per message.

### Send attachments with their real content type
Every attachment is sent as `application/octet-stream`. Umbraco's SMTP sender works out the type from the file
name, so PDFs and images arrive with their proper types.

- Look the type up with `FileExtensionContentTypeProvider.TryGetContentType(fileName, ...)`, falling back to
  `application/octet-stream`. This needs `<FrameworkReference Include="Microsoft.AspNetCore.App" />` in the csproj.
- Skip attachments with a null stream (they currently throw a `NullReferenceException`).
- Rewind seekable streams that aren't at position 0.

### Add a timeout to the Postmark call
`SendMessageAsync` has no timeout or cancellation. A slow Postmark API holds up the password-reset or user-invite
request (which runs inside a database scope) for as long as the SDK's shared `HttpClient` timeout allows.
`IEmailSender` takes no `CancellationToken`, so:

- Add a `Timeout` setting to `PostmarkSettings` (e.g. default 15 seconds).
- Wrap the call with `.WaitAsync(timeout)` and log a timeout as a send failure.

### Don't reveal which accounts exist through password-reset failures
A password-reset email is only sent for existing users. If Postmark rejects it (for example 406 inactive recipient
or 412 account pending approval), the request returns a 500, while an unknown email address returns success.
That difference lets someone check which addresses have accounts. Umbraco's SMTP sender behaves the same way, but
Postmark rejects far more often in normal use.

- For `emailType == Constants.Web.EmailTypes.PasswordReset`, log the failure and return without rethrowing.
- Keep throwing for user invites, so the backoffice shows the error.

### Fall back to Umbraco's own From setting
The sender only reads `Postmark:From`. Umbraco's SMTP sender also uses `Umbraco:CMS:Global:Smtp:From`.

- Inject `IOptionsMonitor<GlobalSettings>` and fall back to `Smtp.From` when `Postmark:From` is empty
  (including in `CanSendRequiredEmail()`).

## Configuration

### Switching back to SMTP
Set `Postmark:Enabled` to `false` (default `true`) and restart the site: Postmark no longer replaces Umbraco's
email sender, so the SMTP settings under `Umbraco:CMS:Global:Smtp` are used. To drop Postmark for good, uninstall
the package instead.

### Configure the Imaging secret outside Development
`Umbraco:CMS:Imaging:HMACSecretKey` is kept in user-secrets, which ASP.NET Core only loads in the Development
environment. Every other environment needs its own key from environment configuration
(e.g. `Umbraco__CMS__Imaging__HMACSecretKey`). If no key is configured, Umbraco generates one at startup and
writes it into `appsettings.json`, so check that file is not modified on deployed servers.

### Keep the Postmark server token out of source control
`Postmark:ServerToken` is empty in `appsettings.json` on purpose. Supply the real value with `dotnet user-secrets`,
the `Postmark__ServerToken` environment variable, or `appsettings.Local.json` (gitignored).
