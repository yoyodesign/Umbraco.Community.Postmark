# Umbraco.Community.Postmark

Sends Umbraco's emails (password resets, user invites, notifications) through the
[Postmark](https://postmarkapp.com) API instead of SMTP.

## Requirements

The package's major version matches the Umbraco major version it's for:

| Package | Umbraco |
|---|---|
| 19.x | 19.0.0 or later (below 20) |
| 18.x | 18.4.0 or later (below 19) |
| 17.x | 17.9.0 or later (below 18) |

Earlier Umbraco 17 and 18 versions are not supported: before 17.9 and 18.4, a failed password-reset email returned an
error instead of the usual success response, revealing which addresses have backoffice accounts.

## Installation

```
dotnet add package Umbraco.Community.Postmark
```

That installs the newest version. On an older Umbraco major, ask for the matching package major, e.g. on Umbraco 17:

```
dotnet add package Umbraco.Community.Postmark --version 17.*
```

Then add your Postmark server token and sender to the `Postmark` section of `appsettings.json` (see below) and
restart the site.

## Configuration

Settings live in the `Postmark` section of `appsettings.json`:

| Setting | Default | Description |
|---|---|---|
| `Enabled` | `true` | Whether Postmark replaces Umbraco's email sender. Read at startup. |
| `ServerToken` | empty | The Postmark Server API token. No email is sent while this is empty. |
| `From` | empty | A verified Postmark sender, used as the From address on every email. Umbraco's own From is moved to Reply-To. |
| `MessageStream` | empty | The message stream ID. Falls back to `outbound`, Postmark's default transactional stream. |

```json
{
  "Postmark": {
    "From": "noreply@example.com",
    "MessageStream": "outbound"
  }
}
```

All Postmark setup lives in this section. The package does not read Umbraco's SMTP settings, so
`Umbraco:CMS:Global:Smtp:From` is not used as a fallback for `From`.

The **Postmark** health check in the backoffice (Settings > Health Check) validates these settings against the
Postmark API and can send a test email. The test email's result appears as a **Last test email** row once the checks
rerun, and is shown until the site restarts or the Postmark settings change.

Before sending a password reset, Umbraco asks the package whether Postmark is available. The package checks that
Postmark accepts the server token and that the message stream can send email. If not, the backoffice login screen
says password reset is unavailable instead of attempting the send. The result is reused for 60 seconds, or 15
seconds when Postmark is unavailable.

### Keep the server token out of source control
Leave `Postmark:ServerToken` out of `appsettings.json`. Supply it with `dotnet user-secrets` locally, and with the
`Postmark__ServerToken` environment variable (or your host's secret store) on servers.

### Switching back to SMTP
Set `Postmark:Enabled` to `false` and restart the site: Postmark no longer replaces Umbraco's email sender, so the
SMTP settings under `Umbraco:CMS:Global:Smtp` are used. To drop Postmark for good, uninstall the package instead.

## Issues and source

Source code and issues are on [GitHub](https://github.com/yoyodesign/Umbraco.Community.Postmark).

## License

[MIT](https://github.com/yoyodesign/Umbraco.Community.Postmark/blob/main/LICENSE)
