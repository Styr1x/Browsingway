using System.Net;
using System.Text.RegularExpressions;

namespace Browsingway.Services;

/// <summary>
/// Finds the local programs that overlays connect to. Chromium protects them from websites, so they have to be known at the start of the renderer.
/// </summary>
internal static partial class LocalEndpoints
{
	/// <summary>Port of ACT and IINACT, unless the user changes it.</summary>
	private const int _defaultPort = 10501;

	[GeneratedRegex(@"\b(?:wss?|https?)://[^/\s&?#]+", RegexOptions.IgnoreCase)]
	private static partial Regex AddressRegex();

	/// <summary>
	/// Gets the endpoints from addresses like "https://example.com/?OVERLAY_WS=ws://127.0.0.1:10501/ws".
	/// </summary>
	public static HashSet<string> Find(IEnumerable<string> overlayUrls)
	{
		HashSet<string> endpoints = [];
		Add(endpoints, "localhost", _defaultPort);

		foreach (string url in overlayUrls)
		{
			// Only the parameters: the page itself doesn't need it
			int start = url.IndexOfAny(['?', '#']);
			if (start < 0) continue;

			foreach (Match match in AddressRegex().Matches(Uri.UnescapeDataString(url[start..])))
			{
				if (Uri.TryCreate(match.Value, UriKind.Absolute, out Uri? address))
				{
					Add(endpoints, address.DnsSafeHost, address.Port);
				}
			}
		}

		return endpoints;
	}

	private static void Add(HashSet<string> endpoints, string host, int port)
	{
		if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
		{
			endpoints.Add($"127.0.0.1:{port}");
			endpoints.Add($"[::1]:{port}");
		}
		else if (IPAddress.TryParse(host, out IPAddress? address))
		{
			endpoints.Add(new IPEndPoint(address, port).ToString());
		}
	}
}
