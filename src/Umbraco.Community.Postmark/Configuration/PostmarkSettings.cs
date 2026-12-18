namespace Umbraco.Community.Postmark.Configuration;

/// <summary>
/// Settings bound from the <c>Postmark</c> section of appsettings.json.
/// </summary>
public class PostmarkSettings
{
	public const string SectionName = "Postmark";

	/// <summary>
	/// Postmark's default transactional message stream, used when <see cref="MessageStream"/> is empty.
	/// </summary>
	public const string DefaultMessageStream = "outbound";

	/// <summary>
	/// Whether Postmark replaces Umbraco's own email sender. Set to <c>false</c> to go back to Umbraco's SMTP
	/// sender (configured under <c>Umbraco:CMS:Global:Smtp</c>) without uninstalling the package.
	/// Read once at startup, so changing it needs an app restart.
	/// </summary>
	public bool Enabled { get; set; } = true;

	/// <summary>
	/// The Postmark Server API token. Email is not sent while this is empty.
	/// </summary>
	public string ServerToken { get; set; } = string.Empty;

	/// <summary>
	/// The ID of the Postmark message stream to send through. Empty when not configured, in which case
	/// <see cref="DefaultMessageStream"/> is used (see <see cref="GetMessageStreamOrDefault"/>).
	/// </summary>
	public string MessageStream { get; set; } = string.Empty;

	/// <summary>
	/// The message stream ID to send through: <see cref="MessageStream"/>, or <see cref="DefaultMessageStream"/> when it is empty.
	/// </summary>
	public string GetMessageStreamOrDefault()
		=> string.IsNullOrWhiteSpace(MessageStream) ? DefaultMessageStream : MessageStream.Trim();

	/// <summary>
	/// The verified Postmark sender used as the From address on every email. Umbraco's own From
	/// (e.g. the inviting user's address) is moved to Reply-To. Optional: when empty, Umbraco's
	/// <c>Umbraco:CMS:Global:Smtp:From</c> is used, then <c>Umbraco:CMS:Content:Notifications:Email</c>
	/// (see <see cref="SenderAddress"/>). Email is not sent while none of them is set.
	/// </summary>
	public string From { get; set; } = string.Empty;

	/// <summary>
	/// Optional. A comma-separated list of senders verified in Postmark, as email addresses and whole domains, e.g.
	/// <c>noreply@example.com,example.org</c>. An email whose own From is on the list is sent from it, as Umbraco
	/// asked, instead of from the sender address. A domain doesn't cover its subdomains.
	/// </summary>
	public string VerifiedSenders { get; set; } = string.Empty;
}
