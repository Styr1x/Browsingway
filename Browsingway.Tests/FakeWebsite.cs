using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Answers all requests of a page to <see cref="Url"/> and <see cref="InsecureUrl"/> through the developer tools.
/// Chromium treats it like a website from the internet, pages of <see cref="TestServer"/> have more rights because they come from the same PC.
/// </summary>
internal sealed class FakeWebsite : IDisposable
{
	// Has to look like a normal domain, Chromium treats e.g. .test differently
	private const string _host = "website.example.com";
	public const string Url = $"https://{_host}/";
	public const string InsecureUrl = $"http://{_host}/";

	private readonly ClientWebSocket _devTools = new();
	private readonly ConcurrentDictionary<string, int> _hits = new();
	private readonly string _html;
	private int _lastId;

	private FakeWebsite(string html) => _html = html;

	/// <param name="openPage">Address of the page that is going to open the website.</param>
	public static async Task<FakeWebsite> Attach(int remoteDebuggingPort, string openPage, string html)
	{
		using HttpClient client = new();
		JsonArray pages = JsonNode.Parse(await client.GetStringAsync($"http://localhost:{remoteDebuggingPort}/json"))!.AsArray();
		JsonNode page = pages.Single(p => p!["url"]!.ToString() == openPage)!;

		FakeWebsite website = new(html);
		await website._devTools.ConnectAsync(new Uri(page["webSocketDebuggerUrl"]!.ToString()), CancellationToken.None);
		await website.Send("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = $"*://{_host}/*" }) });
		// Enabled as soon as there is an answer
		await website.Receive();
		_ = Task.Run(website.AnswerRequests);
		return website;
	}

	public int Hits(string path) => _hits.GetValueOrDefault(path);

	public void Dispose() => _devTools.Dispose();

	private async Task AnswerRequests()
	{
		try
		{
			while (true)
			{
				JsonNode message = await Receive();
				if (message["method"]?.ToString() != "Fetch.requestPaused") continue;

				string path = new Uri(message["params"]!["request"]!["url"]!.ToString()).AbsolutePath;
				_hits.AddOrUpdate(path, 1, (_, count) => count + 1);
				await Send("Fetch.fulfillRequest", new JsonObject
				{
					["requestId"] = message["params"]!["requestId"]!.ToString(),
					["responseCode"] = 200,
					["responseHeaders"] = new JsonArray(new JsonObject { ["name"] = "Content-Type", ["value"] = "text/html" }),
					["body"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(path == "/" ? _html : ""))
				});
			}
		}
		catch (Exception e) when (e is WebSocketException or ObjectDisposedException or OperationCanceledException)
		{
			// The test is finished
		}
	}

	private Task Send(string method, JsonObject parameters)
	{
		JsonObject message = new() { ["id"] = ++_lastId, ["method"] = method, ["params"] = parameters };
		return _devTools.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
	}

	private async Task<JsonNode> Receive()
	{
		using MemoryStream stream = new();
		byte[] buffer = new byte[16 * 1024];
		WebSocketReceiveResult result;
		do
		{
			result = await _devTools.ReceiveAsync(buffer, CancellationToken.None);
			stream.Write(buffer, 0, result.Count);
		} while (!result.EndOfMessage);

		return JsonNode.Parse(stream.ToArray())!;
	}
}