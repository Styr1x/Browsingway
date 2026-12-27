using System;
using System.Collections.Generic;
using System.Linq;

namespace Browsingway.Common;

/// <summary>
/// Rules for the list of allowed sites. A site is a host name and includes its subdomains.
/// </summary>
public static class SiteFilter
{
	/// <summary>
	/// Gets the site of an address or of something a user typed, e.g. "https://www.example.com/page" or "example.com".
	/// Returns null if it is not a valid site.
	/// </summary>
	public static string? GetSite(string text)
	{
		text = text.Trim();
		if (text.StartsWith("*."))
		{
			text = text[2..];
		}

		if (!text.Contains("://"))
		{
			text = "https://" + text;
		}

		string? host = GetHost(text);
		if (host == null)
		{
			return null;
		}

		// Whoever allows www.example.com expects example.com to work as well
		if (host.StartsWith("www.") && host.IndexOf('.', 4) > 0)
		{
			host = host[4..];
		}

		// "com" would allow a big part of the internet
		return host.Contains('.') || host.Contains(':') || host == "localhost" ? host : null;
	}

	/// <summary>
	/// Checks if a page may be opened.
	/// </summary>
	public static bool IsAllowed(string url, IEnumerable<string> allowedSites)
	{
		if (url == "about:blank")
		{
			return true;
		}

		// Everything but websites is blocked, e.g. file: and data:
		string? host = GetHost(url);
		return host != null && allowedSites.Any(site => host == site || host.EndsWith("." + site, StringComparison.Ordinal));
	}

	/// <summary>
	/// Checks if two pages see the same storage, provided that they use the same cache.
	/// </summary>
	public static bool IsSameOrigin(string url, string otherUrl)
	{
		return GetHost(url) != null
			&& Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
			&& Uri.TryCreate(otherUrl, UriKind.Absolute, out Uri? otherUri)
			&& uri.Scheme == otherUri.Scheme && uri.IdnHost == otherUri.IdnHost && uri.Port == otherUri.Port;
	}

	private static string? GetHost(string url)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
		{
			return null;
		}

		// IdnHost: shows lookalike characters as what they are
		string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
		return host.Length > 0 ? host : null;
	}
}