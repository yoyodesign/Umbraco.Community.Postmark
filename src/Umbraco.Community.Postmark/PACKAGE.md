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

Then add your Postmark server token to the `Postmark` section of `appsettings.json`, make sure a sender address is
set (see below), and restart the site.

## Configuration

Settings live in the `Postmark` section of `appsettings.json`:

| Setting | Default | Description |
|---|---|---|
| `Enabled` | `true` | Whether Postmark replaces Umbraco's email sender. Read at startup. |
| `ServerToken` | empty | The Postmark Server API token. No email is sent while this is empty. |
| `From` | empty | Optional. A verified Postmark sender to send from, instead of Umbraco's own sender address (see below). |
| `MessageStream` | empty | The message stream ID. Falls back to `outbound`, Postmark's default transactional stream. |
| `VerifiedSenders` | empty | Optional. Comma-separated addresses and domains verified in Postmark, e.g. `noreply@example.com,example.org`. An email from one of them keeps its own From address (see below). |

```json
{
  "Postmark": {
    "MessageStream": "outbound"
  },
  "Umbraco": {
    "CMS": {
      "Global": {
        "Smtp": {
          "From": "noreply@example.com"
        }
      }
    }
  }
}
```

### Sender address
Every email is sent from the first of these that is set, which must be a sender signature or domain verified in
Postmark:

1. `Postmark:From`
2. `Umbraco:CMS:Global:Smtp:From`
3. `Umbraco:CMS:Content:Notifications:Email`

Umbraco and Umbraco Forms fall back from `Smtp:From` to `Notifications:Email` in the same way. So the simplest setup
is to set `Umbraco:CMS:Global:Smtp:From` and leave `Postmark:From` empty: Umbraco's emails and Forms' email workflows
then all send from that address. Set `Postmark:From` only to send from a different address. Password reset and user
invites are disabled until one of them is set.

If Umbraco's email had a different From address, such as the inviting user's on a user invite, that address is moved
to Reply-To, because Postmark only sends from verified senders. To keep some From addresses, list them in
`VerifiedSenders` (see below).

Forms checks for its own sender address (the workflow's **Sender Email**, `Smtp:From` or `Notifications:Email`)
before sending, so a site using Forms with only `Postmark:From` set gets "Error sending email, invalid sender
address." Set `Umbraco:CMS:Global:Smtp:From` instead.

### Verified senders
Some emails have a From address worth keeping, such as a Forms email workflow's **Sender Email**. List the senders
verified in Postmark in `VerifiedSenders`, as email addresses, whole domains, or both:

```json
{
  "Postmark": {
    "VerifiedSenders": "noreply@example.com,example.org"
  }
}
```

An email whose From address is listed, or is on a listed domain, is sent from that address, and its Reply-To is left as
Umbraco set it. Any other email is sent from the sender address, as above. Domains match exactly, as in Postmark: list
a subdomain such as `mail.example.org` separately. Matching ignores case, and entries that aren't a valid address or
domain are ignored, with a warning in the health check.

The package can't check the list against Postmark, so only list senders verified there. Postmark rejects an email from
any other address.

### Checking the setup
The **Postmark** health check in the backoffice (Settings > Health Check) validates these settings against the
Postmark API, shows which setting the sender address comes from, and can send a test email. The test email's result
appears as a **Last test email** row once the checks rerun, and is shown until the site restarts or the settings
change.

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
