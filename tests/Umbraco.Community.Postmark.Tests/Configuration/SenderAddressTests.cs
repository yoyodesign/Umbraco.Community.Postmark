using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Community.Postmark.Configuration;

namespace Umbraco.Community.Postmark.Tests.Configuration;

public sealed class SenderAddressTests
{
	[Theory]
	[InlineData("postmark@example.com", "smtp@example.com", "notifications@example.com", "postmark@example.com", SenderAddress.PostmarkFromSetting)]
	[InlineData("", "smtp@example.com", "notifications@example.com", "smtp@example.com", SenderAddress.SmtpFromSetting)]
	[InlineData(" ", null, "notifications@example.com", "notifications@example.com", SenderAddress.NotificationsEmailSetting)]
	[InlineData("", " ", "notifications@example.com", "notifications@example.com", SenderAddress.NotificationsEmailSetting)]
	public void Uses_the_first_setting_that_is_set(
		string postmarkFrom, string? smtpFrom, string? notificationsEmail, string expectedAddress, string expectedSetting)
	{
		SenderAddress? sender = Resolve(postmarkFrom, smtpFrom, notificationsEmail);

		Assert.Equal(new SenderAddress(expectedAddress, expectedSetting), sender);
	}

	[Fact]
	public void Trims_the_address_and_keeps_a_display_name()
		=> Assert.Equal("Site <smtp@example.com>", Resolve("", "  Site <smtp@example.com> ", null)?.Address);

	[Fact]
	public void Uses_a_set_but_invalid_address_rather_than_skipping_it()
		=> Assert.Equal(new SenderAddress("not an address", SenderAddress.PostmarkFromSetting), Resolve("not an address", "smtp@example.com", null));

	[Theory]
	[InlineData("", null, null)]
	[InlineData(" ", " ", " ")]
	public void Is_null_when_none_is_set(string postmarkFrom, string? smtpFrom, string? notificationsEmail)
		=> Assert.Null(Resolve(postmarkFrom, smtpFrom, notificationsEmail));

	private static SenderAddress? Resolve(string postmarkFrom, string? smtpFrom, string? notificationsEmail)
		=> SenderAddress.Resolve(
			new PostmarkSettings { From = postmarkFrom },
			new GlobalSettings { Smtp = smtpFrom is null ? null : new SmtpSettings { From = smtpFrom } },
			new ContentSettings { Notifications = new ContentNotificationSettings { Email = notificationsEmail } });
}
