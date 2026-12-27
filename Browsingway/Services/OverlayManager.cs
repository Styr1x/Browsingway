using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.Interop;
using Browsingway.UI.Windows;
using Dalamud.Interface.Windowing;
using System.Diagnostics;
using TerraFX.Interop.Windows;

namespace Browsingway.Services;

/// <summary>
/// Manages overlay lifecycle - creation, updates, and removal.
/// </summary>
internal sealed class OverlayManager : IDisposable
{
	private const int _syncDebounceMs = 200;

	private readonly Dictionary<Guid, OverlayWindow> _overlays = [];
	private readonly Dictionary<Guid, OverlayConfiguration> _activeConfigs = [];
	private readonly HashSet<Guid> _ephemeralOverlays = [];
	private readonly Dictionary<Guid, string?> _browserTabs = []; // with the address of the overlay they belong to
	private readonly HashSet<Guid> _pausedTabs = [];
	private readonly ServiceContainer _services;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly string _pluginDir;
	private readonly WindowSystem _windowSystem;
	private readonly GameEnvTracker _visibilityTracker;
	private readonly AllowedSites _allowedSites;

	/// <summary>
	/// Adds the pages of other plugins to every sync.
	/// </summary>
	public Func<IEnumerable<OverlayState>>? GetPageStates { get; set; }

	/// <summary>Changes are waiting to be sent to the renderer.</summary>
	internal bool IsSyncPending => _syncPending;

	// Debounce sync to renderer
	private readonly Stopwatch _syncDebounceTimer = new();
	private bool _syncPending;

	public OverlayManager(
		ServiceContainer services,
		RenderProcessManager renderProcessManager,
		string pluginDir,
		WindowSystem windowSystem,
		GameEnvTracker visibilityTracker,
		AllowedSites allowedSites)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_pluginDir = pluginDir;
		_windowSystem = windowSystem;
		_visibilityTracker = visibilityTracker;
		_allowedSites = allowedSites;

		// Subscribe to visibility environment changes
		_visibilityTracker.EnvironmentChanged += OnVisibilityEnvironmentChanged;

		// Subscribe to Framework.Update for debounced sync
		_services.Framework.Update += OnFrameworkUpdate;

		// Subscribe to RPC events
		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.SetCursor += OnSetCursor;
			_renderProcessManager.Rpc.UpdateTexture += OnUpdateTexture;
		}
	}

	public void Dispose()
	{
		_visibilityTracker.EnvironmentChanged -= OnVisibilityEnvironmentChanged;
		_services.Framework.Update -= OnFrameworkUpdate;

		foreach (var overlay in _overlays.Values)
		{
			_windowSystem.RemoveWindow(overlay);
			overlay.Dispose();
		}
		_overlays.Clear();
		_activeConfigs.Clear();
		_ephemeralOverlays.Clear();
		_browserTabs.Clear();
		_pausedTabs.Clear();
	}

	#region Sync to Renderer

	private void OnFrameworkUpdate(Dalamud.Plugin.Services.IFramework framework)
	{
		// Check if sync is pending and debounce time has passed
		if (_syncPending && _syncDebounceTimer.ElapsedMilliseconds >= _syncDebounceMs)
		{
			_syncPending = false;
			_syncDebounceTimer.Reset();
			ExecuteSync();
		}
	}

	/// <summary>
	/// Requests a sync to the renderer. Debounced to 200ms.
	/// </summary>
	public void RequestSync()
	{
		if (!_syncPending)
		{
			_syncDebounceTimer.Restart();
		}
		_syncPending = true;
	}

	/// <summary>
	/// Immediately syncs all overlay states to the renderer.
	/// </summary>
	public void SyncNow()
	{
		_syncPending = false;
		_syncDebounceTimer.Reset();
		ExecuteSync();
	}

	private void ExecuteSync()
	{
		if (_renderProcessManager.Rpc == null) return;

		var states = new List<OverlayState>();
		foreach (var (guid, overlay) in _overlays)
		{
			// Disabled = browser should not exist in renderer
			if (overlay.ComputedVisibility == BaseVisibility.Disabled) continue;

			if (!_activeConfigs.TryGetValue(guid, out var config)) continue;

			bool isBrowserTab = _browserTabs.TryGetValue(guid, out string? overlayUrl);

			// Visible windows get their size with the next frame, hidden ones maybe never. The page of a hidden overlay has to run anyway.
			var size = overlay.GetContentSize();
			if (size == null && !isBrowserTab && overlay.ComputedVisibility == BaseVisibility.Hidden) size = overlay.EstimateContentSize();
			if (size == null) continue;

			states.Add(new OverlayState
			{
				Guid = guid.ToByteArray(),
				Id = config.StorageName,
				Url = config.Url,
				Width = (int)size.Value.X,
				Height = (int)size.Value.Y,
				Framerate = config.Framerate,
				Zoom = config.Zoom,
				Muted = config.Muted,
				CustomCss = config.CustomCss ?? "",
				CustomJs = config.CustomJs ?? "",
				Kind = isBrowserTab ? PageKind.BrowserTab : PageKind.Overlay,
				Transparent = !isBrowserTab,
				Paused = _pausedTabs.Contains(guid),
				OverlayUrl = overlayUrl
			});
		}

		if (GetPageStates != null)
		{
			states.AddRange(GetPageStates());
		}

		_renderProcessManager.Rpc.SyncOverlays(states, _allowedSites.GetRestriction()).FireAndForget(_services.PluginLog);
	}

	#endregion

	private void OnVisibilityEnvironmentChanged(object? sender, GameEnvironment environment)
	{
		UpdateAllVisibility(environment);
	}

	/// <summary>
	/// Updates visibility for all active overlays based on current environment.
	/// Only syncs to renderer if any visibility actually changed.
	/// </summary>
	public void UpdateAllVisibility(GameEnvironment environment)
	{
		bool anyChanged = false;
		foreach (var overlay in _overlays.Values)
		{
			if (overlay.UpdateVisibility(environment))
				anyChanged = true;
		}

		// Only sync if visibility actually changed to avoid unnecessary renderer updates
		if (anyChanged)
			RequestSync();
	}


	public void AddOrUpdateOverlay(OverlayConfiguration config)
	{
		if (_overlays.TryGetValue(config.Guid, out var existing))
		{
			// Overlay exists - check if we need to recreate it (framerate changed)
			if (_activeConfigs.TryGetValue(config.Guid, out var oldConfig) && oldConfig.Framerate != config.Framerate)
			{
				// Framerate change requires recreation
				_windowSystem.RemoveWindow(existing);
				existing.Dispose();
				_overlays.Remove(config.Guid);
				CreateOverlay(config);
			}
			else
			{
				// Config changed - update visibility with current environment
				existing.UpdateVisibility(_visibilityTracker.CurrentEnvironment);
			}
		}
		else
		{
			CreateOverlay(config);
		}

		_activeConfigs[config.Guid] = config;
	}

	private void CreateOverlay(OverlayConfiguration config)
	{
		var overlay = new OverlayWindow(_services, _renderProcessManager, config, _pluginDir, RequestSync);
		_overlays[config.Guid] = overlay;
		_windowSystem.AddWindow(overlay);

		// Set initial visibility based on current environment
		overlay.UpdateVisibility(_visibilityTracker.CurrentEnvironment);
	}

	internal IReadOnlyDictionary<Guid, OverlayConfiguration> ActiveConfigs => _activeConfigs;

	// Without the tabs of the browser window
	private IEnumerable<OverlayWindow> ConfiguredOverlays => _overlays.Where(o => !_ephemeralOverlays.Contains(o.Key)).Select(o => o.Value);

	public int GetOverlayCount() => ConfiguredOverlays.Count();

	public int GetEnabledCount() => ConfiguredOverlays.Count(o => o.ComputedVisibility != BaseVisibility.Disabled);

	public int GetVisibleCount() => ConfiguredOverlays.Count(o => o.ComputedVisibility == BaseVisibility.Visible);

	public void RemoveOverlay(Guid guid)
	{
		if (_overlays.Remove(guid, out var overlay))
		{
			_windowSystem.RemoveWindow(overlay);
			overlay.Dispose();
		}
		_activeConfigs.Remove(guid);

		// Sync to renderer so it removes the overlay
		RequestSync();
	}

	/// <summary>
	/// Imperatively navigate an overlay to a new URL (user action).
	/// </summary>
	public void NavigateOverlay(Guid guid, string url)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.Navigate(url);

			// Update active config so sync doesn't revert to old URL
			if (_activeConfigs.TryGetValue(guid, out var config))
			{
				config.Url = url;
			}
		}
	}

	/// <summary>
	/// Imperatively open DevTools for an overlay (user action).
	/// </summary>
	public void OpenDevTools(Guid guid)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.Debug();
		}
	}

	/// <summary>
	/// Imperatively go back in browser history for an overlay (user action).
	/// </summary>
	public void GoBack(Guid guid)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.GoBack();
		}
	}

	/// <summary>
	/// Imperatively go forward in browser history for an overlay (user action).
	/// </summary>
	public void GoForward(Guid guid)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.GoForward();
		}
	}

	/// <summary>
	/// Imperatively reload an overlay (user action).
	/// </summary>
	public void Reload(Guid guid, bool ignoreCache = false)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.Reload(ignoreCache);
		}
	}

	/// <summary>
	/// Sets the size for a headless/hidden overlay externally.
	/// Used by BrowserWindow to set the size of tab overlays that don't draw their own window.
	/// </summary>
	public void SetOverlaySize(Guid guid, System.Numerics.Vector2 size)
	{
		if (_overlays.TryGetValue(guid, out var overlay))
		{
			overlay.SetSize(size);
		}
	}

	#region Ephemeral Overlays

	public Guid AddEphemeralOverlay(OverlayConfiguration config)
	{
		// Ensure unique GUID
		if (_overlays.ContainsKey(config.Guid))
		{
			config.Guid = Guid.NewGuid();
		}

		CreateOverlay(config);
		_activeConfigs[config.Guid] = config;
		_ephemeralOverlays.Add(config.Guid);
		return config.Guid;
	}

	public void RemoveEphemeralOverlay(Guid guid)
	{
		if (_ephemeralOverlays.Contains(guid))
		{
			RemoveOverlay(guid);
			_ephemeralOverlays.Remove(guid);
		}
	}

	/// <summary>
	/// Adds an ephemeral overlay that is displayed as a tab of the browser window.
	/// </summary>
	/// <param name="overlayUrl">Address of the overlay if the tab uses its storage.</param>
	public Guid AddBrowserTab(OverlayConfiguration config, string? overlayUrl)
	{
		Guid guid = AddEphemeralOverlay(config);
		_browserTabs.Add(guid, overlayUrl);
		return guid;
	}

	public void RemoveBrowserTab(Guid guid)
	{
		_browserTabs.Remove(guid);
		_pausedTabs.Remove(guid);
		RemoveEphemeralOverlay(guid);
	}

	/// <summary>
	/// Sets the activity state of a browser tab. Paused tabs keep running but are not painted.
	/// </summary>
	public void SetBrowserTabState(Guid guid, bool paused, bool muted)
	{
		if (!_browserTabs.ContainsKey(guid) || !_activeConfigs.TryGetValue(guid, out var config))
			return;

		bool changed = paused ? _pausedTabs.Add(guid) : _pausedTabs.Remove(guid);
		if (config.Muted != muted)
		{
			config.Muted = muted;
			changed = true;
		}

		if (changed)
			RequestSync();
	}

	public bool IsEphemeral(Guid guid) => _ephemeralOverlays.Contains(guid);

	public IReadOnlyCollection<Guid> GetEphemeralGuids() => _ephemeralOverlays;

	#endregion

	public void ReloadAllFromConfig(Configuration config, bool actAvailable)
	{
		_renderProcessManager.AddLocalEndpoints(LocalEndpoints.Find(config.Overlays.Select(o => o.Url)));

		// Track which overlays should exist based on config
		HashSet<Guid> configuredOverlays = [];

		foreach (var overlayConfig in config.Overlays)
		{
			configuredOverlays.Add(overlayConfig.Guid);
			// Create all overlays - visibility rules may enable disabled ones
			// GetState() handles not syncing disabled overlays to renderer
			AddOrUpdateOverlay(overlayConfig);
		}

		// Remove overlays that are no longer in config
		// Preserve ephemeral overlays - they are not managed by config
		var toRemove = _overlays.Keys
			.Where(guid => !configuredOverlays.Contains(guid) && !_ephemeralOverlays.Contains(guid))
			.ToList();
		foreach (var guid in toRemove)
		{
			// Use internal remove to avoid duplicate sync calls
			if (_overlays.Remove(guid, out var overlay))
			{
				_windowSystem.RemoveWindow(overlay);
				overlay.Dispose();
			}
			_activeConfigs.Remove(guid);
		}

		// Sync all state to renderer
		RequestSync();
	}

	public WndProcResult HandleWndProc(WindowsMessage msg, ulong wParam, long lParam)
	{
		foreach (var overlay in _overlays.Values)
		{
			var result = overlay.WndProcMessage(msg, wParam, lParam);
			if (result.Handled)
				return result;
		}
		return WndProcResult.NotHandled;
	}

	private void OnSetCursor(Common.Ipc.SetCursorMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			if (_overlays.TryGetValue(guid, out var overlay))
			{
				overlay.SetCursor(msg.Cursor);
			}
		});
	}

	private void OnUpdateTexture(Common.Ipc.UpdateTextureMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			if (_overlays.TryGetValue(guid, out var overlay))
			{
				overlay.SetTexture((HANDLE)msg.TextureHandle);
			}
		});
	}
}
