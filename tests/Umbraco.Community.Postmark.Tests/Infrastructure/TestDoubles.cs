using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PostmarkDotNet;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.HealthChecks;
using Umbraco.Cms.Core.Mail;
using Umbraco.Cms.Core.Models.Email;
using Umbraco.Community.Postmark.Configuration;
using Umbraco.Community.Postmark.HealthChecks;
using Umbraco.Community.Postmark.Mail;

namespace Umbraco.Community.Postmark.Tests.Infrastructure;

/// <summary>An options monitor over one settings object, which tests may change between calls.</summary>
internal sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
	public T CurrentValue => value;

	public T Get(string? name) => value;

	public IDisposable? OnChange(Action<T, string?> listener) => null;
}

/// <summary>A clock that only moves when a test advances it.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
	private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

	public override DateTimeOffset GetUtcNow() => _utcNow;

	public void Advance(TimeSpan by) => _utcNow += by;
}

/// <summary>A logger that keeps every entry so tests can assert on what was logged.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
	private readonly List<(LogLevel Level, string Message, Exception? Exception)> _entries = [];

	public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries
	{
		get
		{
			lock (_entries)
			{
				return [.. _entries];
			}
		}
	}

	public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

	public bool IsEnabled(LogLevel logLevel) => true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		lock (_entries)
		{
			_entries.Add((logLevel, formatter(state, exception), exception));
		}
	}
}

/// <summary>The Postmark sender, pointed at a fake Postmark API.</summary>
/// <remarks>Umbraco's settings default to a site with no SMTP or notification email settings.</remarks>
internal sealed class TestPostmarkEmailSender(
	IOptionsMonitor<PostmarkSettings> settingsMonitor,
	ILogger<PostmarkEmailSender> logger,
	string apiBaseUri,
	GlobalSettings? globalSettings = null,
	ContentSettings? contentSettings = null)
	: PostmarkEmailSender(
		settingsMonitor,
		new TestOptionsMonitor<GlobalSettings>(globalSettings ?? new GlobalSettings()),
		new TestOptionsMonitor<ContentSettings>(contentSettings ?? new ContentSettings()),
		logger)
{
	internal override PostmarkClient CreateClient(string serverToken) => new(serverToken, apiBaseUri);
}

/// <summary>The Postmark health check, pointed at a fake Postmark API.</summary>
/// <remarks>
/// Umbraco's <see cref="HealthCheck"/> constructor requires the attribute on the concrete type itself. Umbraco's
/// settings default to a site with no SMTP or notification email settings.
/// </remarks>
[HealthCheck("0b6a2f1e-8d4c-4b7a-9e3f-1c5d7a9b2e40", "Postmark (test)")]
internal sealed class TestPostmarkHealthCheck(
	IOptionsMonitor<PostmarkSettings> settingsMonitor,
	IEmailSender emailSender,
	PostmarkTestEmailResults testEmailResults,
	ILogger<PostmarkHealthCheck> logger,
	string apiBaseUri,
	GlobalSettings? globalSettings = null,
	ContentSettings? contentSettings = null)
	: PostmarkHealthCheck(
		settingsMonitor,
		new TestOptionsMonitor<GlobalSettings>(globalSettings ?? new GlobalSettings()),
		new TestOptionsMonitor<ContentSettings>(contentSettings ?? new ContentSettings()),
		emailSender,
		testEmailResults,
		logger)
{
	internal override PostmarkClient CreateClient(string serverToken) => new(serverToken, apiBaseUri);
}

/// <summary>Stands in for Umbraco's SMTP sender, or any other sender that replaced Postmark.</summary>
internal sealed class OtherEmailSender : IEmailSender
{
	public Task SendAsync(EmailMessage message, string emailType) => Task.CompletedTask;

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification) => Task.CompletedTask;

	public Task SendAsync(EmailMessage message, string emailType, bool enableNotification = false, TimeSpan? expires = null)
		=> Task.CompletedTask;

	public bool CanSendRequiredEmail() => true;
}

internal static class HealthCheckStatusExtensions
{
	/// <summary>The one status whose message starts with <paramref name="prefix"/>.</summary>
	public static HealthCheckStatus Row(this IEnumerable<HealthCheckStatus> statuses, string prefix)
		=> Assert.Single(statuses, s => s.Message.StartsWith(prefix, StringComparison.Ordinal));
}
