using System.Net.Mail;

namespace Umbraco.Community.Postmark.Configuration;

/// <summary>
/// The addresses and domains in <see cref="PostmarkSettings.VerifiedSenders"/>: the senders verified in Postmark that
/// an email may keep as its From address.
/// </summary>
internal sealed class VerifiedSenders
{
	private readonly List<string> _addresses = [];
	private readonly List<string> _domains = [];
	private readonly List<string> _invalid = [];

	private VerifiedSenders()
	{
	}

	/// <summary>The listed email addresses, in their order in the setting.</summary>
	public IReadOnlyList<string> Addresses => _addresses;

	/// <summary>The listed domains, in their order in the setting.</summary>
	public IReadOnlyList<string> Domains => _domains;

	/// <summary>Entries that are neither a valid email address nor a valid domain, and so are ignored.</summary>
	public IReadOnlyList<string> Invalid => _invalid;

	public bool IsEmpty => _addresses.Count == 0 && _domains.Count == 0;

	/// <summary>
	/// Parses a comma-separated list such as <c>noreply@example.com,example.org</c>. An entry with an <c>@</c> is an
	/// email address; any other entry is a domain, with an optional leading <c>@</c>. Blank entries are ignored.
	/// </summary>
	public static VerifiedSenders Parse(string? value)
	{
		var senders = new VerifiedSenders();
		if (string.IsNullOrWhiteSpace(value))
		{
			return senders;
		}

		foreach (string entry in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			string domain = entry.TrimStart('@');
			if (domain.Contains('@'))
			{
				// A bare address only: a display name or a list in one entry is a mistake, not a sender.
				if (MailAddress.TryCreate(entry, out MailAddress? address) && address.Address == entry)
				{
					AddOnce(senders._addresses, address.Address);
				}
				else
				{
					senders._invalid.Add(entry);
				}
			}
			else if (domain.Contains('.') && Uri.CheckHostName(domain) == UriHostNameType.Dns)
			{
				AddOnce(senders._domains, domain);
			}
			else
			{
				senders._invalid.Add(entry);
			}
		}

		return senders;
	}

	/// <summary>
	/// True when the address is listed, or its domain is. A listed domain doesn't cover its subdomains, as a domain
	/// verified in Postmark doesn't.
	/// </summary>
	public bool Contains(MailAddress address)
		=> _addresses.Contains(address.Address, StringComparer.OrdinalIgnoreCase)
			|| _domains.Contains(address.Host, StringComparer.OrdinalIgnoreCase);

	private static void AddOnce(List<string> list, string value)
	{
		if (list.Contains(value, StringComparer.OrdinalIgnoreCase) == false)
		{
			list.Add(value);
		}
	}
}
