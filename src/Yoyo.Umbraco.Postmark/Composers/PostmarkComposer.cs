using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Mail;
using Umbraco.Extensions;
using Yoyo.Umbraco.Postmark.Configuration;
using Yoyo.Umbraco.Postmark.Mail;

namespace Yoyo.Umbraco.Postmark.Composers;

/// <summary>
/// Binds <see cref="PostmarkSettings"/> and replaces Umbraco's SMTP <see cref="IEmailSender"/> with Postmark.
/// </summary>
public class PostmarkComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.Configure<PostmarkSettings>(builder.Config.GetSection(PostmarkSettings.SectionName));
        builder.Services.AddUnique<IEmailSender, PostmarkEmailSender>();
    }
}
