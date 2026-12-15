using Umbraco.Community.Postmark.Configuration;

namespace Umbraco.Community.Postmark.Tests.Configuration;

public sealed class PostmarkSettingsTests
{
	[Theory]
	[InlineData("", PostmarkSettings.DefaultMessageStream)]
	[InlineData("   ", PostmarkSettings.DefaultMessageStream)]
	[InlineData("umbraco", "umbraco")]
	[InlineData("  umbraco  ", "umbraco")]
	public void GetMessageStreamOrDefault_falls_back_to_outbound(string configured, string expected)
		=> Assert.Equal(expected, new PostmarkSettings { MessageStream = configured }.GetMessageStreamOrDefault());

	[Fact]
	public void Enabled_defaults_to_true()
		=> Assert.True(new PostmarkSettings().Enabled);
}
