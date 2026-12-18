using Umbraco.Cms.Core.Configuration.Models;

namespace Umbraco.Community.Postmark.Configuration;

/// <summary>
/// The address every email is sent from, and the setting it came from.
/// </summary>
/// <param name="Address">The configured value, trimmed. It may include a display name, e.g. <c>Site &lt;noreply@example.com&gt;</c>.</param>
/// <param name="Setting">The setting's path, e.g. <c>Postmark:From</c>, for log and health check messages.</param>
internal sealed record SenderAddress(string Address, string Setting)
{
	public const string PostmarkFromSetting = "Postmark:From";
	public const string SmtpFromSetting = "Umbraco:CMS:Global:Smtp:From";
	public const string NotificationsEmailSetting = "Umbraco:CMS:Content:Notifications:Email";

	/// <summary>
	/// The first sender address that is set: <c>Postmark:From</c>, then <c>Umbraco:CMS:Global:Smtp:From</c>, then
	/// <c>Umbraco:CMS:Content:Notifications:Email</c>. Umbraco and Umbraco Forms fall back in the same order, so a site
	/// can set its sender once in <c>Smtp:From</c>, and <c>Postmark:From</c> is only needed to send from a different one.
	/// </summary>
	/// <returns>The sender address, or null when none of them is set.</returns>
	public static SenderAddress? Resolve(PostmarkSettings postmark, GlobalSettings global, ContentSettings content)
		=> Create(postmark.From, PostmarkFromSetting)
			?? Create(global.Smtp?.From, SmtpFromSetting)
			?? Create(content.Notifications?.Email, NotificationsEmailSetting);

	private static SenderAddress? Create(string? value, string setting)
		=> string.IsNullOrWhiteSpace(value) ? null : new SenderAddress(value.Trim(), setting);
}
