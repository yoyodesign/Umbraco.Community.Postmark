using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Umbraco.Community.Postmark.Tests.Infrastructure;

/// <summary>
/// A fake Postmark API on a random localhost port. It records every request and answers with canned JSON,
/// so the real Postmark SDK can be exercised without reaching postmarkapp.com.
/// </summary>
internal sealed class FakePostmarkApi : IAsyncDisposable
{
	private readonly WebApplication _app;
	private readonly ConcurrentQueue<RecordedRequest> _requests = new();
	private readonly ConcurrentDictionary<string, CannedResponse> _responses = new(StringComparer.OrdinalIgnoreCase);

	private FakePostmarkApi(WebApplication app) => _app = app;

	public string BaseUri { get; private set; } = string.Empty;

	public IReadOnlyList<RecordedRequest> Requests => [.. _requests];

	public static async Task<FakePostmarkApi> StartAsync()
	{
		WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();

		var api = new FakePostmarkApi(builder.Build());
		api._app.Run(api.HandleAsync);
		await api._app.StartAsync();
		api.BaseUri = api._app.Urls.Single();
		return api;
	}

	/// <summary>
	/// Sets the response for a method and path, e.g. <c>Respond("POST", "/email", 422, new { ErrorCode = 300 })</c>.
	/// </summary>
	public void Respond(string method, string path, int statusCode, object body)
		=> _responses[Key(method, path)] = new CannedResponse(statusCode, JsonSerializer.Serialize(body));

	/// <summary>A Postmark message stream, as returned by <c>GET /message-streams/{id}</c>.</summary>
	public static object MessageStream(string id, string type = "Transactional", DateTime? archivedAt = null) => new
	{
		ID = id,
		ServerID = 1,
		Name = $"{id} stream",
		Description = "",
		MessageStreamType = type,
		CreatedAt = "2024-01-01T00:00:00Z",
		UpdatedAt = (string?)null,
		ArchivedAt = archivedAt,
		ExpectedPurgeDate = (DateTime?)null,
		SubscriptionManagementConfiguration = new { UnsubscribeHandlingType = "None" },
	};

	public async ValueTask DisposeAsync()
	{
		await _app.StopAsync();
		await _app.DisposeAsync();
	}

	private async Task HandleAsync(HttpContext context)
	{
		using var reader = new StreamReader(context.Request.Body);
		string body = await reader.ReadToEndAsync();
		string path = context.Request.Path.Value ?? "/";

		_requests.Enqueue(new RecordedRequest(
			context.Request.Method,
			path,
			context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
			body));

		CannedResponse response = _responses.TryGetValue(Key(context.Request.Method, path), out CannedResponse? canned)
			? canned
			: DefaultResponse(context.Request.Method, path);

		context.Response.StatusCode = response.StatusCode;
		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(response.Body);
	}

	private static CannedResponse DefaultResponse(string method, string path)
	{
		if (method == HttpMethods.Post && path == "/email")
		{
			return new CannedResponse(200, JsonSerializer.Serialize(new
			{
				To = "recipient@example.com",
				SubmittedAt = "2024-01-01T00:00:00Z",
				MessageID = "b7bc2f4a-e38e-4336-af7d-e6c392c2f817",
				ErrorCode = 0,
				Message = "OK",
			}));
		}

		const string streamsPrefix = "/message-streams/";
		if (method == HttpMethods.Get && path.StartsWith(streamsPrefix, StringComparison.Ordinal))
		{
			return new CannedResponse(200, JsonSerializer.Serialize(MessageStream(path[streamsPrefix.Length..])));
		}

		return new CannedResponse(404, JsonSerializer.Serialize(new { ErrorCode = 404, Message = "Not found in fake API" }));
	}

	private static string Key(string method, string path) => $"{method.ToUpperInvariant()} {path}";

	private sealed record CannedResponse(int StatusCode, string Body);
}

internal sealed record RecordedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body)
{
	public JsonElement Json => JsonDocument.Parse(Body).RootElement;

	/// <summary>A string property of the JSON body, or null when it is missing or null.</summary>
	public string? Property(string name)
		=> Json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
