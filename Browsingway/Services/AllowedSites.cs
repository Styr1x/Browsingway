using Browsingway.Common;

namespace Browsingway.Services;

/// <summary>
/// The sites the browser window may open. The renderer enforces it.
/// </summary>
internal sealed class AllowedSites
{
	private readonly Configuration _config;
	private readonly Action _saveConfig;
	private readonly HashSet<string> _allowedUntilRestart = [];

	public AllowedSites(Configuration config, Action saveConfig)
	{
		_config = config;
		_saveConfig = saveConfig;
	}

	/// <summary>
	/// Raised after a site was permanently allowed from the browser window.
	/// </summary>
	public event Action<string>? SiteAdded;

	/// <summary>
	/// Gets the sites, or null if there is no restriction.
	/// </summary>
	public IReadOnlyList<string>? GetRestriction()
	{
		if (!_config.OnlyAllowedSites)
		{
			return null;
		}

		// The user has chosen the start page as well
		string? startPage = SiteFilter.GetSite(_config.BrowserStartPage);
		return [.. _config.AllowedSites, .. _allowedUntilRestart, .. startPage != null ? [startPage] : Array.Empty<string>()];
	}

	public void Allow(string site)
	{
		if (!_config.AllowedSites.Contains(site))
		{
			_config.AllowedSites.Add(site);
			_saveConfig();
		}

		SiteAdded?.Invoke(site);
	}

	public void AllowUntilRestart(string site) => _allowedUntilRestart.Add(site);
}