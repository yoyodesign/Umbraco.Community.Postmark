using System.Net.Mail;
using Umbraco.Community.Postmark.Configuration;

namespace Umbraco.Community.Postmark.Tests.Configuration;

public sealed class VerifiedSendersTests
{
	[Fact]
	public void Parses_addresses_and_domains_in_order()
	{
		VerifiedSenders senders = VerifiedSenders.Parse(" noreply@example.com , example.org,,@example.net, sales@example.com");

		Assert.Equal(["noreply@example.com", "sales@example.com"], senders.Addresses);
		Assert.Equal(["example.org", "example.net"], senders.Domains);
		Assert.Empty(senders.Invalid);
	}

	[Fact]
	public void Lists_each_sender_once()
	{
		VerifiedSenders senders = VerifiedSenders.Parse("example.org,EXAMPLE.org,a@example.com,A@example.com");

		Assert.Equal(["example.org"], senders.Domains);
		Assert.Equal(["a@example.com"], senders.Addresses);
	}

	[Theory]
	[InlineData("not a domain")]
	[InlineData("localhost")]
	[InlineData("Site <noreply@example.com>")]
	[InlineData("noreply@")]
	[InlineData("a@b@example.com")]
	public void Ignores_entries_that_are_not_an_address_or_a_domain(string entry)
	{
		VerifiedSenders senders = VerifiedSenders.Parse($"example.org,{entry}");

		Assert.Equal([entry], senders.Invalid);
		Assert.Equal(["example.org"], senders.Domains);
	}

	[Theory]
	[InlineData("")]
	[InlineData(" , ")]
	public void Is_empty_when_nothing_is_listed(string value)
		=> Assert.True(VerifiedSenders.Parse(value).IsEmpty);

	[Theory]
	[InlineData("noreply@example.com", true)]
	[InlineData("NoReply@Example.com", true)]
	[InlineData("other@example.com", false)]
	[InlineData("anyone@example.org", true)]
	[InlineData("anyone@EXAMPLE.ORG", true)]
	[InlineData("anyone@mail.example.org", false)]
	[InlineData("anyone@example.org.evil.com", false)]
	[InlineData("anyone@notexample.org", false)]
	public void Contains_listed_addresses_and_addresses_on_listed_domains(string address, bool expected)
	{
		VerifiedSenders senders = VerifiedSenders.Parse("noreply@example.com,example.org");

		Assert.Equal(expected, senders.Contains(new MailAddress(address)));
	}
}
