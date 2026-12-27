using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Extensions;
using Browsingway.Interop;
using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using System.Diagnostics;
using System.Numerics;
using TerraFX.Interop.Windows;

namespace Browsingway.UI.Windows;

internal sealed class BrowserTab
{
	public Guid OverlayGuid;

	// Set if the tab shares logins and settings with an overlay
	public OverlayConfiguration? Overlay;
	public string? OverlayUrl;

	public string Name = "New Tab";
	public string Url = "about:blank";
	public string UrlInput = "about:blank";
	public ImGuiSharedTexture? Texture;
	public ImGuiMouseCursor Cursor = ImGuiMouseCursor.Arrow;
	public bool CaptureCursor;

	// The page that is really open. Url and Name are ahead of it while a page is loading or blocked.
	public string? LoadedUrl;
	public string LoadedName = "New Tab";

	// Set if the page is not allowed, see AllowedSites
	public string? BlockedUrl;
	public long BlockedAt;
	public object? FaviconRequest; // the latest one, older ones are discarded
	public IDalamudTextureWrap? FaviconTexture;

	/// <summary>The favicon belongs to the page that is really open, a blocked site must not look like it.</summary>
	public IDalamudTextureWrap? VisibleFavicon => BlockedUrl == null ? FaviconTexture : null;
}

internal sealed class BrowserWindow : Window, IDisposable
{
	private const int _maxUrlLength = 2048;
	private const int _maxFaviconSize = 64;
	private static readonly TimeSpan _blockedButtonDelay = TimeSpan.FromSeconds(0.5);

	private readonly ServiceContainer _services;
	private readonly OverlayManager _overlayManager;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly Configuration _config;
	private readonly AllowedSites _allowedSites;
	private readonly Action<string> _openInDefaultBrowser;
	private readonly ISharedImmediateTexture? _logoTexture;

	private readonly List<BrowserTab> _tabs = [];
	private int _activeTabIndex = -1;
	private BrowserTab? _tabToSelect; // selected programmatically, ImGui follows with the next frame
	private readonly PageInput _input;
	private bool _expandRequested;
	private bool _urlBarFocused;
	private int _urlBarFocusFrames;
	private Vector2 _contentPos = Vector2.Zero;

	public BrowserWindow(
		ServiceContainer services,
		OverlayManager overlayManager,
		RenderProcessManager renderProcessManager,
		Configuration config,
		string pluginDir,
		AllowedSites allowedSites,
		Action<string>? openInDefaultBrowser = null)
		: base("Browser###BrowsingwayBrowser")
	{
		_allowedSites = allowedSites;
		_openInDefaultBrowser = openInDefaultBrowser ?? Util.OpenLink;
		_services = services;
		_overlayManager = overlayManager;
		_renderProcessManager = renderProcessManager;
		_input = new PageInput(services, renderProcessManager);
		_config = config;

		_logoTexture = _services.TextureProvider.GetFromFile(Path.Combine(pluginDir, "icon.png"));

		SizeConstraints = new WindowSizeConstraints
		{
			MinimumSize = new Vector2(400, 300),
			MaximumSize = new Vector2(1920, 1080)
		};

		Size = new Vector2(800, 600);
		SizeCondition = ImGuiCond.FirstUseEver;
		IsOpen = false;

		// Subscribe to texture and cursor updates
		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.UpdateTexture += OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor += OnSetCursor;
			_renderProcessManager.Rpc.UrlChanged += OnUrlChanged;
			_renderProcessManager.Rpc.OpenTab += OnOpenTab;
			_renderProcessManager.Rpc.Favicon += OnFavicon;
			_renderProcessManager.Rpc.NavigationBlocked += OnNavigationBlocked;
		}

		// Register as main UI window
		_services.PluginInterface.UiBuilder.OpenMainUi += Open;
	}

	internal IReadOnlyList<BrowserTab> Tabs => _tabs;
	internal BrowserTab ActiveTab => _tabs[_activeTabIndex];
	internal Vector2 ContentPos => _contentPos;
	internal bool IsMouseInContent => _input.IsMouseInside;

	public void Open() => IsOpen = true;

	/// <summary>
	/// Opens an address and brings the window to the front.
	/// </summary>
	public void OpenUrl(string url)
	{
		Open();
		BringToFront();
		_expandRequested = true;

		BrowserTab? unusedTab = _tabs.Find(IsUnused);
		if (unusedTab != null)
		{
			SelectTab(unusedTab);
			NavigateCurrentTab(url);
		}
		else
		{
			OpenTab(url, GetDomainFromUrl(url));
		}
	}

	/// <summary>
	/// Opens the page of an overlay in a tab that shares its logins and settings.
	/// </summary>
	public void OpenOverlay(OverlayConfiguration overlay) => OpenOverlayTab(overlay.Url, overlay, overlay.Url);

	private void OpenOverlayTab(string url, OverlayConfiguration overlay, string overlayUrl)
	{
		Open();
		BringToFront();
		_expandRequested = true;

		// Can't be reused, it has another storage
		BrowserTab? unusedTab = _tabs.Find(IsUnused);
		OpenTab(url, GetDomainFromUrl(url), overlay, overlayUrl);
		if (unusedTab != null)
		{
			CloseTab(_tabs.IndexOf(unusedTab));
		}
	}

	public override void PreDraw()
	{
		if (_expandRequested)
		{
			ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
			_expandRequested = false;
		}
	}

	public void Dispose()
	{
		// Unsubscribe from main UI callback
		_services.PluginInterface.UiBuilder.OpenMainUi -= Open;

		// Unsubscribe from RPC events
		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.UpdateTexture -= OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor -= OnSetCursor;
			_renderProcessManager.Rpc.UrlChanged -= OnUrlChanged;
			_renderProcessManager.Rpc.OpenTab -= OnOpenTab;
			_renderProcessManager.Rpc.Favicon -= OnFavicon;
			_renderProcessManager.Rpc.NavigationBlocked -= OnNavigationBlocked;
		}

		foreach (BrowserTab tab in _tabs)
		{
			RemoveTab(tab);
		}
		_tabs.Clear();
	}

	public override void OnClose()
	{
		// Tabs stay open, but nobody wants to pay for or listen to a closed browser
		foreach (BrowserTab tab in _tabs)
		{
			_overlayManager.SetBrowserTabState(tab.OverlayGuid, paused: true, muted: true);
		}
	}

	public override void Draw()
	{
		_input.MarkDrawn();

		// Top area: Icon menu + Tab bar
		DrawTabBar();

		// Navigation bar
		DrawNavigationBar();

		// Content area
		DrawContentArea();

		// Only paint the visible tab. Background tabs may keep playing audio, like in every other browser.
		for (int i = 0; i < _tabs.Count; i++)
		{
			_overlayManager.SetBrowserTabState(_tabs[i].OverlayGuid, paused: i != _activeTabIndex, muted: false);
		}
	}

	private void DrawTabBar()
	{
		float iconSize = ImGui.GetFrameHeight() * 1.25f;

		// Icon button with dropdown
		if (_logoTexture != null)
		{
			ImGui.Image(_logoTexture.GetWrapOrEmpty().Handle, new Vector2(iconSize, iconSize));
			if (ImGui.IsItemClicked())
			{
				ImGui.OpenPopup("BrowserMenuPopup");
			}
		}
		else
		{
			if (ImGui.Button("Menu", new Vector2(iconSize * 2, iconSize)))
			{
				ImGui.OpenPopup("BrowserMenuPopup");
			}
		}

		// Menu popup
		if (ImGui.BeginPopup("BrowserMenuPopup"))
		{
			if (ImGui.MenuItem("Close All Tabs", "", false, _tabs.Count > 0))
			{
				CloseAllTabs();
			}
			ImGui.EndPopup();
		}

		ImGui.SameLine();

		// Calculate extra padding to make tabs match icon height
		float defaultFrameHeight = ImGui.GetFrameHeight();
		float extraPadding = (iconSize - defaultFrameHeight) / 2f;
		Vector2 currentPadding = ImGui.GetStyle().FramePadding;

		// Use native ImGui tab bar with close buttons
		using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(currentPadding.X, currentPadding.Y + extraPadding)))
		{
			if (ImGui.BeginTabBar("BrowserTabs", ImGuiTabBarFlags.AutoSelectNewTabs | ImGuiTabBarFlags.FittingPolicyScroll))
			{
				// Track which tabs to close after iteration
				int? tabToClose = null;

				float faviconSize = ImGui.GetFrameHeight() * 0.8f;

				for (int i = 0; i < _tabs.Count; i++)
				{
					BrowserTab tab = _tabs[i];
					string tabLabel = tab.Name.Length > 20 ? tab.Name[..17] + "..." : tab.Name;

					// Add space for favicon - calculate actual width needed
					string faviconPadding = tab.VisibleFavicon != null
						? new string(' ', (int)Math.Ceiling(faviconSize / ImGui.CalcTextSize(" ").X) + 1)
						: "";
					string displayLabel = faviconPadding + tabLabel;

					// p_open parameter adds the close button inside the tab
					bool tabOpen = true;
					ImGuiTabItemFlags flags = ImGuiTabItemFlags.None;
					if (tab == _tabToSelect)
					{
						flags |= ImGuiTabItemFlags.SetSelected;
					}

					// ### keeps the ID independent of the title, changed IDs would count as new tabs and steal the selection
					if (ImGui.BeginTabItem($"{displayLabel}###{tab.OverlayGuid}", ref tabOpen, flags))
					{
						// ImGui still reports the previous tab until it has processed SetSelected
						if (_tabToSelect == null || _tabToSelect == tab)
						{
							_activeTabIndex = i;
						}
						ImGui.EndTabItem();
					}

					// Draw favicon inside the tab
					if (tab.VisibleFavicon is { } favicon)
					{
						Vector2 tabMin = ImGui.GetItemRectMin();
						Vector2 tabMax = ImGui.GetItemRectMax();
						float tabHeight = tabMax.Y - tabMin.Y;
						float faviconY = tabMin.Y + (tabHeight - faviconSize) / 2f;
						float faviconX = tabMin.X + ImGui.GetStyle().FramePadding.X;

						// Tabs can be partially scrolled out of the tab bar
						ImGuiTabBarPtr tabBar = ImGui.GetCurrentContext().CurrentTabBar;
						ImDrawListPtr drawList = ImGui.GetWindowDrawList();
						drawList.PushClipRect(new Vector2(tabBar.ScrollingRectMinX, tabMin.Y), new Vector2(tabBar.ScrollingRectMaxX, tabMax.Y), true);
						drawList.AddImage(
							favicon.Handle,
							new Vector2(faviconX, faviconY),
							new Vector2(faviconX + faviconSize, faviconY + faviconSize));
						drawList.PopClipRect();
					}

					// Tab tooltip
					if (ImGui.IsItemHovered())
					{
						ImGui.SetTooltip(tab.Url);
					}

					// Mark for closing if close button was clicked
					if (!tabOpen)
					{
						tabToClose = i;
					}
				}

				_tabToSelect = null;

				// Add tab button as a special tab item
				if (ImGui.TabItemButton("+", ImGuiTabItemFlags.Trailing | ImGuiTabItemFlags.NoTooltip))
				{
					AddTab();
				}
				if (ImGui.IsItemHovered())
				{
					ImGui.SetTooltip("Open new tab");
				}

				ImGui.EndTabBar();

				// Close tab after iteration to avoid index issues
				if (tabToClose.HasValue)
				{
					CloseTab(tabToClose.Value);
				}
			}
		}
	}

	/// <summary>
	/// Same as ImGuiComponents.IconButton, but doesn't need the font service of a running Dalamud instance.
	/// </summary>
	private bool IconButton(FontAwesomeIcon icon)
	{
		using (_services.PluginInterface.UiBuilder.IconFontHandle.Push())
		{
			return ImGui.Button(icon.ToIconString(), new Vector2(0, ImGui.GetFrameHeight()));
		}
	}

	private void DrawNavigationBar()
	{
		// Ensure we have at least one tab
		if (_tabs.Count == 0)
		{
			AddTab();
		}

		if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count)
		{
			_activeTabIndex = 0;
		}

		BrowserTab activeTab = _tabs[_activeTabIndex];

		// Back button
		if (IconButton(FontAwesomeIcon.ArrowLeft))
		{
			_overlayManager.GoBack(activeTab.OverlayGuid);
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Go back");
		}

		ImGui.SameLine();

		// Forward button
		if (IconButton(FontAwesomeIcon.ArrowRight))
		{
			_overlayManager.GoForward(activeTab.OverlayGuid);
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Go forward");
		}

		ImGui.SameLine();

		// Reload button
		if (IconButton(FontAwesomeIcon.Redo))
		{
			_overlayManager.Reload(activeTab.OverlayGuid, BrowserInputHelper.GetModifiers().HasFlag(InputModifier.Control));
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Reload (Ctrl+click to ignore cache)");
		}

		ImGui.SameLine();

		if (activeTab.Overlay != null)
		{
			ImGui.AlignTextToFramePadding();
			string overlayName = activeTab.Overlay.Name;
			ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), overlayName.Length > 20 ? overlayName[..17] + "..." : overlayName);
			if (ImGui.IsItemHovered())
			{
				ImGui.SetTooltip("This tab uses the logins and settings of this overlay, not those of the other tabs.");
			}

			ImGui.SameLine();
		}

		// URL input with styled domain display
		float urlWidth = ImGui.GetContentRegionAvail().X;
		ImGui.SetNextItemWidth(urlWidth);

		if (_urlBarFocused)
		{
			// Set focus on the input for first few frames
			if (_urlBarFocusFrames > 0)
			{
				ImGui.SetKeyboardFocusHere();
				_urlBarFocusFrames--;
			}

			// Editing mode - regular input
			if (ImGui.InputText("##UrlInput", ref activeTab.UrlInput, _maxUrlLength, ImGuiInputTextFlags.EnterReturnsTrue))
			{
				NavigateCurrentTab(activeTab.UrlInput);
				_urlBarFocused = false;
			}

			// Check if we lost focus (but not during initial focus frames)
			if (_urlBarFocusFrames == 0 && !ImGui.IsItemActive())
			{
				_urlBarFocused = false;
				activeTab.UrlInput = activeTab.Url; // Reset to actual URL
			}
		}
		else
		{
			// Display mode - styled URL
			DrawStyledUrlBar(activeTab, urlWidth);
		}
	}

	private void DrawStyledUrlBar(BrowserTab tab, float width)
	{
		Vector2 pos = ImGui.GetCursorScreenPos();
		float height = ImGui.GetFrameHeight();
		Vector2 padding = ImGui.GetStyle().FramePadding;

		// Draw frame background
		uint bgColor = ImGui.GetColorU32(ImGuiCol.FrameBg);
		uint bgHoverColor = ImGui.GetColorU32(ImGuiCol.FrameBgHovered);

		ImDrawListPtr drawList = ImGui.GetWindowDrawList();
		bool hovered = ImGui.IsMouseHoveringRect(pos, new Vector2(pos.X + width, pos.Y + height));

		drawList.AddRectFilled(pos, new Vector2(pos.X + width, pos.Y + height),
			hovered ? bgHoverColor : bgColor, ImGui.GetStyle().FrameRounding);

		// Parse URL to find domain parts
		string url = tab.Url.Length > _maxUrlLength ? tab.Url[.._maxUrlLength] : tab.Url;
		string scheme = "";
		string subdomain = "";
		string mainDomain = "";
		string path = "";

		try
		{
			Uri uri = new(url);

			// Handle special schemes that don't use "://" (about:, javascript:, data:, etc.)
			if (uri.Scheme is "about" or "javascript" or "data" or "blob")
			{
				scheme = uri.Scheme + ":";
				mainDomain = uri.AbsoluteUri[(uri.Scheme.Length + 1)..];
			}
			else
			{
				scheme = uri.Scheme + "://";
				string host = uri.Host;

				// Extract subdomain (www, www2, m, mobile, etc.)
				string[] parts = host.Split('.');
				if (parts.Length > 2)
				{
					// Check for common subdomains
					string firstPart = parts[0].ToLowerInvariant();
					if (firstPart is "www" or "www2" or "www3" or "m" or "mobile" or "app" or "api")
					{
						subdomain = parts[0] + ".";
						mainDomain = string.Join(".", parts[1..]);
					}
					else
					{
						mainDomain = host;
					}
				}
				else
				{
					mainDomain = host;
				}

				path = uri.PathAndQuery;
				if (path == "/") path = "";
			}
		}
		catch
		{
			mainDomain = url;
		}

		// Calculate text positions
		float textY = pos.Y + padding.Y;
		float textX = pos.X + padding.X;

		// Colors
		uint greyColor = ImGui.GetColorU32(new Vector4(0.5f, 0.5f, 0.5f, 1.0f));
		uint domainColor = ImGui.GetColorU32(ImGuiCol.Text);

		drawList.PushClipRect(new Vector2(textX, pos.Y), new Vector2(pos.X + width - padding.X, pos.Y + height), true);

		// Draw scheme (grey)
		if (!string.IsNullOrEmpty(scheme))
		{
			drawList.AddText(new Vector2(textX, textY), greyColor, scheme);
			textX += ImGui.CalcTextSize(scheme).X;
		}

		// Draw subdomain (grey)
		if (!string.IsNullOrEmpty(subdomain))
		{
			drawList.AddText(new Vector2(textX, textY), greyColor, subdomain);
			textX += ImGui.CalcTextSize(subdomain).X;
		}

		// Draw main domain (normal color)
		if (!string.IsNullOrEmpty(mainDomain))
		{
			drawList.AddText(new Vector2(textX, textY), domainColor, mainDomain);
			textX += ImGui.CalcTextSize(mainDomain).X;
		}

		// Draw path (grey)
		if (!string.IsNullOrEmpty(path))
		{
			drawList.AddText(new Vector2(textX, textY), greyColor, path);
		}

		drawList.PopClipRect();

		// Invisible button for click detection
		ImGui.SetCursorScreenPos(pos);
		if (ImGui.InvisibleButton("##UrlDisplay", new Vector2(width, height)))
		{
			_urlBarFocused = true;
			_urlBarFocusFrames = 3; // Give a few frames for focus to settle
			tab.UrlInput = tab.Url;
		}
	}

	private void DrawContentArea()
	{
		Vector2 contentRegion = ImGui.GetContentRegionAvail();
		_contentPos = ImGui.GetCursorScreenPos();

		// Tab is guaranteed to exist due to DrawNavigationBar ensuring at least one tab
		BrowserTab activeTab = _tabs[_activeTabIndex];

		// Update overlay size so it renders at the correct size for this content area
		_overlayManager.SetOverlaySize(activeTab.OverlayGuid, contentRegion);

		// Content child without padding so texture fills exactly
		using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
		{
			// NoMove: dragging inside of the page must not move the whole window
			ImGui.BeginChild("BrowserContent", contentRegion, true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoMove);

			// Update content position after entering child (for mouse input)
			_contentPos = ImGui.GetCursorScreenPos();

			if (activeTab.BlockedUrl != null)
			{
				DrawBlockedPage(activeTab, activeTab.BlockedUrl);
			}
			else if (activeTab.Texture != null)
			{
				// Render the texture
				activeTab.Texture.Render();

				// Handle mouse input
				_input.HandleMouse(activeTab.OverlayGuid, ImGui.GetIO().MousePos - _contentPos, ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows));

				// Set cursor
				if (_input.IsMouseInside && activeTab.CaptureCursor)
				{
					ImGui.SetMouseCursor(activeTab.Cursor);
				}
			}
			else
			{
				ImGuiHelpers.CenteredText("Loading...");
			}

			ImGui.EndChild();
		}

		// Handle focus
		if (ImGui.IsItemClicked())
		{
			_input.Focus();
		}
	}

	private void DrawBlockedPage(BrowserTab tab, string url)
	{
		// The page underneath must not get any input
		_input.Release();

		float padding = 20 * ImGuiHelpers.GlobalScale;
		ImGui.SetCursorPos(new Vector2(padding, padding));
		ImGui.BeginGroup();
		ImGui.PushTextWrapPos(ImGui.GetWindowWidth() - padding);

		string? site = SiteFilter.GetSite(url);
		ImGui.TextColored(new Vector4(1f, 0.8f, 0f, 1f), site != null ? $"{site} is not an allowed site" : "This address is not allowed");
		ImGui.Spacing();
		ImGui.TextWrapped(url.Length > 300 ? url[..300] + "..." : url);
		ImGui.Spacing();
		ImGui.TextWrapped("You have limited the browser to allowed sites. If you don't fully trust this site, open it in your default browser: " +
			"it is better protected against harmful websites.");
		ImGui.PopTextWrapPos();
		ImGuiHelpers.ScaledDummy(10);

		// A page could open this right under the cursor of someone who is clicking
		using (ImRaii.Disabled(Stopwatch.GetElapsedTime(tab.BlockedAt) < _blockedButtonDelay))
		{
			if (site != null)
			{
				if (ImGui.Button("Open in default browser")) ResolveBlockedPage(tab, BlockedPageChoice.OpenInDefaultBrowser);
				if (ImGui.Button("Allow this site")) ResolveBlockedPage(tab, BlockedPageChoice.Allow);
				if (ImGui.Button("Allow until restart")) ResolveBlockedPage(tab, BlockedPageChoice.AllowUntilRestart);
			}

			if (ImGui.Button("Cancel")) ResolveBlockedPage(tab, BlockedPageChoice.Cancel);
		}

		ImGui.EndGroup();
	}

	internal enum BlockedPageChoice { OpenInDefaultBrowser, Allow, AllowUntilRestart, Cancel }

	internal void ResolveBlockedPage(BrowserTab tab, BlockedPageChoice choice)
	{
		if (tab.BlockedUrl is not { } url)
		{
			return;
		}

		tab.BlockedUrl = null;
		string? site = SiteFilter.GetSite(url);
		if (site != null && choice is BlockedPageChoice.Allow or BlockedPageChoice.AllowUntilRestart)
		{
			if (choice == BlockedPageChoice.Allow)
			{
				_allowedSites.Allow(site!);
			}
			else
			{
				_allowedSites.AllowUntilRestart(site!);
			}

			// The renderer has to know the site before it can open it
			_overlayManager.SyncNow();
			_overlayManager.NavigateOverlay(tab.OverlayGuid, url);
			return;
		}

		if (site != null && choice == BlockedPageChoice.OpenInDefaultBrowser)
		{
			_openInDefaultBrowser(url);
		}

		// Back to the page before
		if (tab.LoadedUrl == null)
		{
			_overlayManager.NavigateOverlay(tab.OverlayGuid, "about:blank");
		}

		tab.Url = tab.LoadedUrl ?? "about:blank";
		tab.UrlInput = tab.Url;
		tab.Name = tab.LoadedName;
	}

	public WndProcResult WndProcMessage(WindowsMessage msg, ulong wParam, long lParam)
	{
		return _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count
			? _input.HandleWndProc(_tabs[_activeTabIndex].OverlayGuid, msg, wParam, lParam)
			: WndProcResult.NotHandled;
	}

	internal void SelectTab(BrowserTab tab)
	{
		_activeTabIndex = _tabs.IndexOf(tab);
		_tabToSelect = tab;
	}

	internal void AddTab()
	{
		// Check if a "New Tab" already exists - if so, just switch to it
		BrowserTab? unusedTab = _tabs.Find(IsUnused);
		if (unusedTab != null)
		{
			SelectTab(unusedTab);
			return;
		}

		OpenTab(GetStartPage(), "New Tab");
	}

	private bool IsUnused(BrowserTab tab) => tab.Url == GetStartPage() && tab.Name == "New Tab" && tab.Overlay == null;

	internal void OpenTab(string url, string name, OverlayConfiguration? overlay = null, string? overlayUrl = null)
	{
		// Create ephemeral overlay with Hidden visibility (renders but doesn't display in its own window)
		OverlayConfiguration config = new()
		{
			Guid = Guid.NewGuid(),
			Name = "Browser Tab",
			StorageName = overlay?.StorageName ?? Configuration.BrowserStorageName,
			Url = url,
			Zoom = 100f,
			Opacity = 100f,
			Framerate = 60,
			BaseVisibility = BaseVisibility.Hidden,
			PositionMode = ScreenPositionMode.System,
			PositionWidth = 50f,
			PositionHeight = 50f,
			ClickThrough = true,
			CustomCss = "",
			CustomJs = ""
		};

		Guid guid = _overlayManager.AddBrowserTab(config, overlayUrl);

		BrowserTab tab = new()
		{
			OverlayGuid = guid,
			Overlay = overlay,
			OverlayUrl = overlayUrl,
			Name = name,
			Url = url,
			UrlInput = url
		};

		_tabs.Add(tab);
		SelectTab(tab);
	}

	internal void CloseTab(int index)
	{
		if (index < 0 || index >= _tabs.Count)
		{
			return;
		}

		// Don't close the last tab - instead reset it to "New Tab"
		if (_tabs.Count == 1)
		{
			ResetLastTab();
			return;
		}

		RemoveTab(_tabs[index]);
		_tabs.RemoveAt(index);

		// Adjust active index
		if (index < _activeTabIndex || _activeTabIndex >= _tabs.Count)
		{
			_activeTabIndex--;
		}
	}

	private void RemoveTab(BrowserTab tab)
	{
		_overlayManager.RemoveBrowserTab(tab.OverlayGuid);
		tab.Texture?.Dispose();
		ClearFavicon(tab);
	}

	/// <summary>
	/// Turns the last tab back into a fresh "New Tab".
	/// </summary>
	private void ResetLastTab()
	{
		BrowserTab tab = _tabs[0];
		if (tab.Overlay != null)
		{
			// Has another storage
			RemoveTab(tab);
			_tabs.Clear();
			AddTab();
			return;
		}

		string startPage = GetStartPage();
		tab.Name = "New Tab";
		tab.Url = startPage;
		tab.UrlInput = startPage;
		tab.BlockedUrl = null;
		ClearFavicon(tab);
		_overlayManager.NavigateOverlay(tab.OverlayGuid, startPage);
	}

	private static void ClearFavicon(BrowserTab tab)
	{
		tab.FaviconTexture?.Dispose();
		tab.FaviconTexture = null;
		tab.FaviconRequest = null;
	}

	private string GetStartPage()
	{
		return string.IsNullOrWhiteSpace(_config.BrowserStartPage) ? "about:blank" : _config.BrowserStartPage;
	}

	internal void CloseAllTabs()
	{
		// Close all tabs except the first one
		for (int i = _tabs.Count - 1; i > 0; i--)
		{
			RemoveTab(_tabs[i]);
			_tabs.RemoveAt(i);
		}

		// Reset the first tab to "New Tab"
		if (_tabs.Count > 0)
		{
			ResetLastTab();
		}

		_activeTabIndex = 0;
	}

	internal void NavigateCurrentTab(string url)
	{
		if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count)
		{
			return;
		}

		BrowserTab tab = _tabs[_activeTabIndex];

		// Add protocol if missing
		if (!url.StartsWith("http://") && !url.StartsWith("https://") && !url.StartsWith("about:"))
		{
			url = "https://" + url;
		}

		tab.BlockedUrl = null;
		tab.Url = url;
		tab.UrlInput = url;
		tab.Name = GetDomainFromUrl(url);

		_overlayManager.NavigateOverlay(tab.OverlayGuid, url);
	}

	private static string GetDomainFromUrl(string url)
	{
		try
		{
			Uri uri = new(url);
			return uri.Host;
		}
		catch
		{
			return url.Length > 20 ? url[..17] + "..." : url;
		}
	}

	private void OnUpdateTexture(UpdateTextureMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			BrowserTab? tab = _tabs.FirstOrDefault(t => t.OverlayGuid == guid);
			if (tab == null) return;

			// Create new texture first, only dispose old one on success
			ImGuiSharedTexture? oldTexture = tab.Texture;

			try
			{
				tab.Texture = new ImGuiSharedTexture((HANDLE)msg.TextureHandle);
				oldTexture?.Dispose();
			}
			catch (Exception e)
			{
				_services.PluginLog.Error(e, "Failed to create texture for browser tab");
				// Keep using old texture if new one failed
			}
		});
	}

	private void OnSetCursor(SetCursorMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			BrowserTab? tab = _tabs.FirstOrDefault(t => t.OverlayGuid == guid);
			if (tab == null) return;

			tab.CaptureCursor = msg.Cursor != Cursor.BrowsingwayNoCapture;
			tab.Cursor = BrowserInputHelper.DecodeCursor(msg.Cursor);
		});
	}

	private void OnUrlChanged(Common.Ipc.UrlChangedMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			BrowserTab? tab = _tabs.FirstOrDefault(t => t.OverlayGuid == guid);
			if (tab == null) return;

			if (string.IsNullOrEmpty(msg.Url))
			{
				return;
			}

			if (tab.BlockedUrl != null)
			{
				// Still the old page, e.g. with a new title
				if (msg.Url == (tab.LoadedUrl ?? "about:blank"))
				{
					if (!string.IsNullOrEmpty(msg.Title)) tab.LoadedName = msg.Title;
					return;
				}

				tab.BlockedUrl = null;
			}

			// Blank pages have no title or favicon, e.g. when going back to the start
			if (msg.Url == "about:blank")
			{
				tab.Name = "New Tab";
				tab.Url = msg.Url;
				tab.UrlInput = msg.Url;
				tab.LoadedUrl = tab.Url;
				tab.LoadedName = tab.Name;
				ClearFavicon(tab);
				return;
			}

			// Not tab.Url: it already is the new address if the user has entered it
			bool isNewUrl = tab.LoadedUrl != msg.Url;
			tab.Url = msg.Url;
			tab.UrlInput = msg.Url;

			// Clear favicon when navigating to a new URL
			if (isNewUrl)
			{
				ClearFavicon(tab);
			}

			// Use page title if available, otherwise fall back to domain only if URL changed
			if (!string.IsNullOrEmpty(msg.Title))
			{
				tab.Name = msg.Title;
			}
			else if (isNewUrl || tab.Name == "New Tab")
			{
				// Only reset to domain if navigating to a new URL or we don't have a name yet
				tab.Name = GetDomainFromUrl(msg.Url);
			}

			tab.LoadedUrl = tab.Url;
			tab.LoadedName = tab.Name;
		});
	}

	private void OnNavigationBlocked(NavigationBlockedMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			BrowserTab? tab = _tabs.Find(t => t.OverlayGuid == guid);
			if (tab == null) return;

			tab.BlockedUrl = msg.Url;
			tab.BlockedAt = Stopwatch.GetTimestamp();
			tab.Url = msg.Url;
			tab.UrlInput = msg.Url;
			tab.Name = GetDomainFromUrl(msg.Url);
		});
	}

	private void OnOpenTab(OpenTabMessage msg)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			Guid guid = new(msg.Guid.Span);
			BrowserTab? tab = _tabs.Find(t => t.OverlayGuid == guid);

			// Settings of an overlay are useless without its storage. Other sites don't belong to the overlay.
			OverlayConfiguration? overlay = tab != null ? tab.Overlay : _overlayManager.ActiveConfigs.GetValueOrDefault(guid);
			if (overlay != null && SiteFilter.IsSameOrigin(msg.Url, msg.PageUrl))
			{
				OpenOverlayTab(msg.Url, overlay, tab?.OverlayUrl ?? msg.PageUrl);
			}
			else if (tab != null)
			{
				OpenTab(msg.Url, GetDomainFromUrl(msg.Url));
			}
			else
			{
				// Clicked in an overlay
				OpenUrl(msg.Url);
			}
		});
	}

	private void OnFavicon(FaviconMessage msg)
	{
		// Never trust the size, the renderer deals with untrusted content
		int size = msg.Size;
		if (size is <= 0 or > _maxFaviconSize || msg.Pixels.Length != size * size * 4)
		{
			_services.PluginLog.Warning("Ignored a favicon with an invalid size");
			return;
		}

		Guid guid = new(msg.Guid.Span);
		byte[] pixels = msg.Pixels.ToArray();
		_services.Framework.RunOnFrameworkThread(() =>
		{
			BrowserTab? tab = _tabs.FirstOrDefault(t => t.OverlayGuid == guid);
			if (tab != null)
			{
				SetFaviconAsync(tab, size, pixels).FireAndForget(_services.PluginLog);
			}
		});
	}

	private async Task SetFaviconAsync(BrowserTab tab, int size, byte[] pixels)
	{
		object request = new();
		tab.FaviconRequest = request;
		IDalamudTextureWrap texture = await _services.TextureProvider.CreateFromRawAsync(RawImageSpecification.Rgba32(size, size), pixels);

		_ = _services.Framework.RunOnFrameworkThread(() =>
		{
			// The tab was closed, reset or has a newer favicon
			if (tab.FaviconRequest != request)
			{
				texture.Dispose();
				return;
			}

			tab.FaviconTexture?.Dispose();
			tab.FaviconTexture = texture;
		});
	}
}