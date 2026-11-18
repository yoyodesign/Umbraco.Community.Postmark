namespace Yoyo.Umbraco.Postmark.Configuration;

/// <summary>
/// Settings bound from the <c>Postmark</c> section of appsettings.json.
/// </summary>
public class PostmarkSettings
{
    public const string SectionName = "Postmark";

    /// <summary>
    /// The Postmark Server API token. Email is not sent while this is empty.
    /// </summary>
    public string ServerToken { get; set; } = string.Empty;

    /// <summary>
    /// The alias of the Postmark message stream to send through.
    /// </summary>
    public string MessageStream { get; set; } = "outbound";

    /// <summary>
    /// The verified Postmark sender used as the From address on every email. Umbraco's own From
    /// (e.g. the inviting user's address) is moved to Reply-To. Email is not sent while this is empty.
    /// </summary>
    public string From { get; set; } = string.Empty;
}
