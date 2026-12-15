using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Mail;
using Umbraco.Extensions;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.HealthChecks;
using Umbraco.Community.Postmark.Mail;

namespace Umbraco.Community.Postmark.Composers;

/// <summary>
/// Binds <see cref="PostmarkSettings"/> and, unless <see cref="PostmarkSettings.Enabled"/> is <c>false</c>,
/// replaces Umbraco's SMTP <see cref="IEmailSender"/> with Postmark.
/// </summary>
public class PostmarkComposer : IComposer
{
	public void Compose(IUmbracoBuilder builder)
	{
		IConfigurationSection section = builder.Config.GetSection(PostmarkSettings.SectionName);
		builder.Services.Configure<PostmarkSettings>(section);

		// The health check is transient, so its last test email result is kept here.
		builder.Services.AddSingleton<PostmarkTestEmailResults>();

		// Bound here so the default for Enabled lives only on PostmarkSettings.
		PostmarkSettings settings = section.Get<PostmarkSettings>() ?? new PostmarkSettings();
		if (settings.Enabled)
		{
			builder.Services.AddUnique<IEmailSender, PostmarkEmailSender>();
		}
	}
}
