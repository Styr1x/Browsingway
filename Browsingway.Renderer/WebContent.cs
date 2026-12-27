using Browsingway.Common;
using Browsingway.Common.Ipc;
using CefSharp;
using CefSharp.Handler;
using CefSharp.OffScreen;
using CefSharp.Structs;
using BrowserSettings = CefSharp.BrowserSettings;
using RequestContext = CefSharp.RequestContext;
using RequestContextSettings = CefSharp.RequestContextSettings;
using Size = System.Drawing.Size;
using System.Text.Json;
using System.Text.Json.Nodes;
using WindowInfo = CefSharp.WindowInfo;

namespace Browsingway.Renderer;

/// <summary>
/// Shows web pages and paints them into a texture. Used for overlays, browser tabs and the web contents of other plugins, see <see cref="WebContentKind"/>.
/// It stays the same when another page is loaded.
/// </summary>
internal class WebContent : IDisposable
{
	private readonly string _id;
	private int _framerate;
	public readonly TextureRenderHandler RenderHandler;
	private ChromiumWebBrowser? _browser;
	private string _url; // last requested URL, not the live address (see Update)
	private float _zoom;
	private bool _muted;
	private string _customCss;
	private string _customJs;
	private readonly WebContentKind _kind;
	private readonly string? _overlayUrl;
	private readonly bool _isTransparent;
	private volatile PluginContent? _content;
	private volatile bool _hasLoadError;
	private readonly Func<string, bool> _isSiteAllowed;
	private bool _paused;
	private MouseButton _pressedButtons;
	private volatile int _faviconVersion; // changes when a pending favicon is outdated
	private (string Url, byte[] Pixels)? _lastFavicon;

	public event EventHandler<string>? AddressChanged;
	public event EventHandler<string>? TitleChanged;
	public event EventHandler<byte[]>? FaviconLoaded;
	public event EventHandler<string>? OpenTabRequested;
	public event EventHandler<string>? NavigationBlocked;
	public event EventHandler<JsonObject>? WebContentEvent;

	public WebContent(WebContentState state, PluginContent? content, Func<string, bool> isSiteAllowed, TextureRenderHandler renderHandler)
	{
		_id = state.Id;
		_url = state.Url;
		_zoom = state.Zoom;
		_framerate = state.Framerate;
		_muted = state.Muted;
		_customCss = state.CustomCss;
		_customJs = state.CustomJs;
		_kind = state.Kind;
		_overlayUrl = state.OverlayUrl;
		_isTransparent = state.Transparent;
		_paused = state.Paused;
		_content = content;
		_isSiteAllowed = isSiteAllowed;
		RenderHandler = renderHandler;
	}

	/// <summary>Address of the open page.</summary>
	public string Address => _browser?.Address ?? "";

	/// <summary>
	/// Checks if a change can't be applied to a running browser.
	/// </summary>
	public bool NeedsRecreation(WebContentState state) => state.Kind != _kind || state.Transparent != _isTransparent;

	public void Dispose()
	{
		if (_browser is not null)
		{
			_browser.RenderHandler = null;
			_browser.Dispose();
		}

		RenderHandler.Dispose();
	}

	/// <summary>
	/// Applies a new state.
	/// </summary>
	public void Update(WebContentState state)
	{
		// Handle resize
		var newSize = new Size(state.Width, state.Height);
		if (newSize != RenderHandler.Size)
		{
			Resize(newSize);
		}

		// Handle URL change. Compare against the last requested URL, not the live address - otherwise
		// every sync would undo redirects and in-page navigation.
		if (state.Url != _url)
		{
			Navigate(state.Url);
		}

		// Handle zoom change
		if (Math.Abs(state.Zoom - _zoom) > 0.01f)
		{
			Zoom(state.Zoom);
		}

		// Handle mute change
		if (state.Muted != _muted)
		{
			Mute(state.Muted);
		}

		// Handle CSS change
		if (state.CustomCss != _customCss)
		{
			InjectUserCss(state.CustomCss);
		}

		// Handle JS change
		if (state.CustomJs != _customJs)
		{
			InjectUserJs(state.CustomJs);
		}

		// Handle framerate change
		if (state.Framerate != _framerate)
		{
			SetFramerate(state.Framerate);
		}

		// Handle pause change
		if (state.Paused != _paused)
		{
			Pause(state.Paused);
		}
	}

	public void Initialise()
	{
		var requestContextSettings = new RequestContextSettings {CachePath = Path.Combine(CefHandler.RootCachePath, _id), PersistSessionCookies = true};
		var contextHandler = new RequestContextHandler();
		if (_kind != WebContentKind.BrowserTab || _overlayUrl != null)
		{
			// Don't replace http:// with https://. Ember Overlay redirects back to http:// then, and Chromium gives up.
			// Tabs of overlays need the same: the storage depends on it. Only works with both settings.
			contextHandler.SetPreferenceOnContextInitialized("https_upgrades.policy.upgrades_enabled", false);
			contextHandler.SetPreferenceOnContextInitialized("https_first_balanced_mode_enabled", false);
		}

		var rc = new RequestContext(requestContextSettings, contextHandler);

		string firstUrl = _url;
		ChromiumBrowser browser = new(firstUrl, rc);
		_browser = browser;
		_browser.RenderHandler = RenderHandler;
		_browser.MenuHandler = new CefMenuHandler();

		// Overlays and web contents of plugins were chosen on purpose, but the browser can end up on any website.
		// Chromium remembers the answer, so tabs of an overlay must not deny something that the overlay needs.
		_browser.PermissionHandler = new LocalAccessHandler(origin =>
			_kind != WebContentKind.BrowserTab || (_overlayUrl != null && UrlFilter.IsSameOrigin(origin, _overlayUrl)));

		var displayHandler = new DisplayHandler();
		displayHandler.TitleChanged += (_, title) => TitleChanged?.Invoke(this, title);
		if (_kind == WebContentKind.BrowserTab)
		{
			displayHandler.FaviconUrlChanged += (_, urls) => LoadFavicon([.. urls]);
		}

		_browser.DisplayHandler = displayHandler;

		var lifeSpanHandler = new PopupHandler();
		lifeSpanHandler.OpenTabRequested += (_, url) => OpenTabRequested?.Invoke(this, url);
		_browser.LifeSpanHandler = lifeSpanHandler;

		if (_kind == WebContentKind.Plugin)
		{
			InitialisePluginWebContent(browser);
		}

		if (_kind == WebContentKind.BrowserTab)
		{
			var requestHandler = new TabRequestHandler(_isSiteAllowed);
			requestHandler.NavigationBlocked += (_, url) => NavigationBlocked?.Invoke(this, url);
			_browser.RequestHandler = requestHandler;
		}

		Rect size = RenderHandler.GetViewRect();

		// General _browser config
		WindowInfo windowInfo = new() {Width = size.Width, Height = size.Height};
		windowInfo.SetAsWindowless(IntPtr.Zero);

		// WindowInfo gets ignored sometimes, be super sure:
		_browser.BrowserInitialized += (_, _) =>
		{
			_browser.Size = new Size(size.Width, size.Height);
			Mute(_muted);
			Pause(_paused);
			SetFramerate(_framerate);

			// The address was changed in the meantime
			if (_url != firstUrl)
			{
				_browser.Load(_url);
			}
		};

		_browser.FrameLoadStart += (_, args) =>
		{
			// Chromium resets it with every new page. This is raised before the page can play anything.
			if (args.Frame.IsMain) Mute(_muted);
		};

		_browser.LoadingStateChanged += (_, args) =>
		{
			if (!args.IsLoading)
			{
				_browser.SetZoomLevel(ScaleZoomLevel(_zoom));
				InjectUserCss(_customCss);
			}
		};

		_browser.FrameLoadEnd += (_, args) =>
		{
			// Once per page. LoadingStateChanged is also raised if the page adds an iframe or changes its address.
			if (args.Frame.IsMain) InjectUserJs(_customJs);
		};

		_browser.AddressChanged += (_, args) =>
		{
			_faviconVersion++;
			AddressChanged?.Invoke(this, args.Address);
		};

		BrowserSettings browserSettings = new() {WindowlessFrameRate = _framerate};
		if (!_isTransparent)
		{
			// Transparent is the default here, but websites expect the usual white background
			browserSettings.BackgroundColor = 0xFFFFFFFF;
		}

		// Ready, boot up the _browser
		_browser.CreateBrowser(windowInfo, browserSettings);

		browserSettings.Dispose();
		windowInfo.Dispose();
	}

	/// <summary>
	/// Reports everything that happens in the page, see IPC_API.md.
	/// </summary>
	private void InitialisePluginWebContent(ChromiumBrowser browser)
	{
		browser.RequestHandler = new PluginRequestHandler(() => _content);

		// Adds browsingway.postMessage to the page
		browser.JavascriptObjectRepository.Settings.JavascriptBindingApiGlobalObjectName = "browsingway";
		browser.MessageReceived += (_, args) =>
		{
			if (!args.Frame.IsMain)
			{
				return;
			}

			JsonNode? message = JsonSerializer.SerializeToNode(args.Message);
			if ((message?.ToJsonString().Length ?? 0) > PluginContentConstants.MaxLength)
			{
				Console.WriteLine("Ignored a message of a page, it is too long.");
				return;
			}

			WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "message", ["message"] = message, ["url"] = args.Frame.Url });
		};

		browser.FrameLoadStart += (_, args) =>
		{
			if (args.Frame.IsMain) _hasLoadError = false;
		};
		browser.LoadError += (_, args) =>
		{
			// Aborted: replaced by another navigation
			if (!args.Frame.IsMain || args.ErrorCode == CefErrorCode.Aborted) return;

			_hasLoadError = true;
			WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "loadFailed", ["url"] = args.FailedUrl, ["reason"] = args.ErrorText });
		};
		browser.FrameLoadEnd += (_, args) =>
		{
			if (!args.Frame.IsMain || _hasLoadError) return;

			WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "loaded", ["url"] = args.Url, ["status"] = args.HttpStatusCode });
		};

		string? title = null;
		TitleChanged += (_, newTitle) =>
		{
			if (newTitle == title) return;
			title = newTitle;
			WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "title", ["title"] = newTitle });
		};
		AddressChanged += (_, url) => WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "address", ["url"] = url });
		OpenTabRequested += (_, url) => WebContentEvent?.Invoke(this, new JsonObject { ["event"] = "openWindow", ["url"] = url });
	}

	/// <summary>
	/// Replaces the own content of another plugin, and loads it.
	/// </summary>
	public void SetContent(PluginContent content)
	{
		// The plugin sends it again if it isn't sure that we have it
		if (content == _content)
		{
			return;
		}

		_content = content;
		Navigate(PluginContentConstants.Address);
	}

	/// <summary>
	/// Loads the first usable favicon.
	/// </summary>
	private async void LoadFavicon(string[] urls)
	{
		int version = ++_faviconVersion;
		foreach (string url in urls.Take(5))
		{
			byte[]? pixels = null;
			try
			{
				// Chromium reports it again after navigating inside of a page
				pixels = _lastFavicon is { } last && last.Url == url ? last.Pixels : await FaviconLoader.LoadAsync(_browser!, url);
			}
			catch (Exception e)
			{
				Console.WriteLine($"Could not load favicon: {e.Message}");
			}

			if (version != _faviconVersion)
			{
				return;
			}

			if (pixels != null)
			{
				_lastFavicon = (url, pixels);
				FaviconLoaded?.Invoke(this, pixels);
				return;
			}
		}
	}

	public void InjectUserCss(string css)
	{
		if (css.Length == 0 && _customCss.Length == 0)
			return; // nothing to do

		_customCss = css; // to reapply correctly on load

		// (()=>{...})() self executable function to prevent scope issues
		_browser?.GetMainFrame()?.ExecuteJavaScriptAsync(
			"(()=>{const style = document.getElementById('user-css') ?? document.createElement('style');"
			+ "style.id = 'user-css'; style.textContent = " + JsonSerializer.Serialize(css) + ";document.head.append(style);})()");
	}

	public void InjectUserJs(string js)
	{
		if (js.Length == 0 && _customJs.Length == 0)
			return; // nothing to do

		_customJs = js; // to reapply correctly on load
		_browser?.GetMainFrame()?.ExecuteJavaScriptAsync(js);
	}

	public void ExecuteJs(string js)
	{
		_browser?.GetMainFrame()?.ExecuteJavaScriptAsync(js);
	}

	/// <summary>
	/// Types a text into the focused element.
	/// </summary>
	public void InsertText(string text)
	{
		if (_browser is { IsBrowserInitialized: true })
		{
			_browser.GetBrowserHost().ImeCommitText(text, null, 0);
		}
	}

	public void Navigate(string newUrl)
	{
		_url = newUrl;

		// Loads it on BrowserInitialized otherwise
		if (_browser is not { IsBrowserInitialized: true })
		{
			return;
		}

		// If navigating to the current address, force a clean reload
		if (_browser.Address == newUrl)
		{
			_browser.Reload(true);
			return;
		}

		// Otherwise load regularly
		_browser.Load(newUrl);
	}

	public void Zoom(float zoom)
	{
		_zoom = zoom;
		_browser?.SetZoomLevel(ScaleZoomLevel(zoom));
	}

	public void Mute(bool mute)
	{
		_muted = mute;

		// Gets applied on BrowserInitialized otherwise
		if (_browser is { IsBrowserInitialized: true })
		{
			_browser.GetBrowserHost().SetAudioMuted(mute);
		}
	}

	public void Pause(bool pause)
	{
		_paused = pause;

		// Gets applied on BrowserInitialized otherwise
		if (_browser is { IsBrowserInitialized: true })
		{
			_browser.GetBrowserHost().WasHidden(pause);
		}
	}

	private void SetFramerate(int framerate)
	{
		_framerate = framerate;

		// Gets applied on BrowserInitialized otherwise
		if (_browser is { IsBrowserInitialized: true })
		{
			_browser.GetBrowserHost().WindowlessFrameRate = framerate;
		}
	}

	public void Debug()
	{
		_browser?.ShowDevTools();
	}

	public void GoBack()
	{
		_browser?.Back();
	}

	public void GoForward()
	{
		_browser?.Forward();
	}

	public void Reload(bool ignoreCache)
	{
		_browser?.Reload(ignoreCache);
	}

	public void HandleMouseEvent(MouseButtonMessage msg)
	{
		// If the _browser isn't ready yet, noop
		if (_browser == null || !_browser.IsBrowserInitialized) { return; }

		var cursor = DpiScaling.ScaleViewPoint(msg.X, msg.Y);

		// Update the renderer's concept of the mouse cursor. It looks at the picture of the page, that one has real pixels.
		RenderHandler.SetMousePosition((int)msg.X, (int)msg.Y);

		// Pages only recognize drags (text selection, sliders, ...) if moves contain the held buttons
		CefEventFlags modifier = DecodeInputModifier(msg.Modifier);
		MouseEvent CreateEvent() => new(cursor.X, cursor.Y, modifier | DecodeHeldButtons(_pressedButtons));

		IBrowserHost? host = _browser.GetBrowserHost();

		// Ensure the mouse position is up to date
		host.SendMouseMoveEvent(CreateEvent(), msg.Leaving);
		if (msg.Leaving)
		{
			// Releases outside of the window are not reported
			_pressedButtons = MouseButton.None;
		}

		// Fire any relevant click events
		List<MouseButtonType> doubleClicks = DecodeMouseButtons(msg.Double);
		_pressedButtons |= msg.Down;
		DecodeMouseButtons(msg.Down)
			.ForEach(button => host.SendMouseClickEvent(CreateEvent(), button, false, doubleClicks.Contains(button) ? 2 : 1));
		_pressedButtons &= ~msg.Up;
		DecodeMouseButtons(msg.Up).ForEach(button => host.SendMouseClickEvent(CreateEvent(), button, true, 1));

		// CEF treats the wheel delta as mode 0, pixels. Bump up the numbers to match typical in-_browser experience.
		int deltaMult = 100;
		host.SendMouseWheelEvent(CreateEvent(), (int)(msg.WheelX * deltaMult), (int)(msg.WheelY * deltaMult));
	}

	public void HandleKeyEvent(KeyEventMessage request)
	{
		_browser?.GetBrowserHost()?.SendKeyEvent(request.Msg, request.WParam, request.LParam);
	}

	public void Resize(Size size)
	{
		// Need to resize renderer first, the _browser will check it (and hence the texture) when _browser.Size is set.
		RenderHandler.Resize(size);
		if (_browser is not null)
		{
			_browser.Size = size;
		}
	}

	private List<MouseButtonType> DecodeMouseButtons(MouseButton buttons)
	{
		List<MouseButtonType> result = new();
		if ((buttons & MouseButton.Primary) == MouseButton.Primary) { result.Add(MouseButtonType.Left); }

		if ((buttons & MouseButton.Secondary) == MouseButton.Secondary) { result.Add(MouseButtonType.Right); }

		if ((buttons & MouseButton.Tertiary) == MouseButton.Tertiary) { result.Add(MouseButtonType.Middle); }

		return result;
	}

	private static CefEventFlags DecodeHeldButtons(MouseButton buttons)
	{
		CefEventFlags result = CefEventFlags.None;
		if ((buttons & MouseButton.Primary) == MouseButton.Primary) { result |= CefEventFlags.LeftMouseButton; }

		if ((buttons & MouseButton.Secondary) == MouseButton.Secondary) { result |= CefEventFlags.RightMouseButton; }

		if ((buttons & MouseButton.Tertiary) == MouseButton.Tertiary) { result |= CefEventFlags.MiddleMouseButton; }

		return result;
	}

	private CefEventFlags DecodeInputModifier(InputModifier modifier)
	{
		CefEventFlags result = CefEventFlags.None;
		if ((modifier & InputModifier.Shift) == InputModifier.Shift) { result |= CefEventFlags.ShiftDown; }

		if ((modifier & InputModifier.Control) == InputModifier.Control) { result |= CefEventFlags.ControlDown; }

		if ((modifier & InputModifier.Alt) == InputModifier.Alt) { result |= CefEventFlags.AltDown; }

		return result;
	}

	/// <summary>
	/// Converts a percentage zoom level (e.g., 100 = 100%) to CEF's logarithmic zoom level.
	/// CEF uses a logarithmic scale where 0 = 100%, positive = zoom in, negative = zoom out.
	/// Formula derived from CEF's zoom level calculation: level = log(percent/100) / log(1.2)
	/// See: https://magpcss.org/ceforum/viewtopic.php?f=6&t=11491
	/// </summary>
	private double ScaleZoomLevel(float zoom)
	{
		if (Math.Abs(zoom - 100f) < 0.5f)
		{
			return 0;
		}

		// Constants: 5.46149645 ≈ 1/log(1.2), and 25.12 ≈ log(100)/log(1.2)
		return (5.46149645 * Math.Log(_zoom)) - 25.12;
	}
}