using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Services.Pages;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Browsingway.Services;

/// <summary>
/// Functions for other plugins, see IPC_API.md. Within an API version things are only added, never changed.
/// </summary>
internal sealed class IpcService : IDisposable
{
	private const int _apiVersion = 1;
	private const int _maxPages = 20;

	private static readonly string[] _features = ["page.draw", "page.texture", "page.input", "page.html", "page.folder", "page.window", "overlay.suggest"];

	private static readonly Dictionary<string, WindowPlacement> _placements = new()
	{
		["free"] = WindowPlacement.Free,
		["anchored"] = WindowPlacement.Anchored,
		["fullscreen"] = WindowPlacement.Fullscreen
	};

	private static readonly Dictionary<string, ScreenPositionMode> _anchors = new()
	{
		["topLeft"] = ScreenPositionMode.TopLeft,
		["top"] = ScreenPositionMode.Top,
		["topRight"] = ScreenPositionMode.TopRight,
		["left"] = ScreenPositionMode.CenterLeft,
		["center"] = ScreenPositionMode.Center,
		["right"] = ScreenPositionMode.CenterRight,
		["bottomLeft"] = ScreenPositionMode.BottomLeft,
		["bottom"] = ScreenPositionMode.BottomCenter,
		["bottomRight"] = ScreenPositionMode.BottomRight
	};

	private static readonly Dictionary<string, MouseButton> _mouseButtons = new()
	{
		["left"] = MouseButton.Primary,
		["right"] = MouseButton.Secondary,
		["middle"] = MouseButton.Tertiary
	};

	private static readonly Dictionary<string, BaseVisibility> _visibilities = new()
	{
		["visible"] = BaseVisibility.Visible,
		["hidden"] = BaseVisibility.Hidden,
		["disabled"] = BaseVisibility.Disabled
	};

	private static readonly Dictionary<string, VisibilityTrigger> _triggers = new()
	{
		["actAvailable"] = VisibilityTrigger.ActAvailable,
		["inCombat"] = VisibilityTrigger.InCombat,
		["inPvp"] = VisibilityTrigger.InPvp,
		["inDuty"] = VisibilityTrigger.InDuty,
		["loggedIn"] = VisibilityTrigger.LoggedIn
	};

	private static readonly Dictionary<string, VisibilityAction> _actions = new()
	{
		["show"] = VisibilityAction.Show,
		["hide"] = VisibilityAction.Hide,
		["enable"] = VisibilityAction.Enable,
		["disable"] = VisibilityAction.Disable
	};

	private readonly ServiceContainer _services;
	private readonly WebPageManager _pages;
	private readonly PluginPermissions _permissions;
	private readonly Action<OverlayConfiguration, string> _suggestOverlay;
	private readonly List<ICallGateProvider> _functions = [];
	private bool _isDisposed;

	/// <param name="suggestOverlay">Shows a new overlay to the user, with the name of the plugin that suggests it.</param>
	public IpcService(ServiceContainer services, WebPageManager pages, PluginPermissions permissions, Action<OverlayConfiguration, string> suggestOverlay)
	{
		_services = services;
		_pages = pages;
		_permissions = permissions;
		_suggestOverlay = suggestOverlay;
	}

	/// <summary>
	/// Makes the functions available and tells the other plugins about it. Has to be called on the framework thread.
	/// </summary>
	public void Start()
	{
		if (_isDisposed) return;

		_permissions.Changed += OnPermissionChanged;
		_services.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;

		// Plugins check with GetInfo if we are there, usually while they are loaded in another thread
		Register("GetInfo", GetInfo, needsPermission: false, anyThread: true);
		Register("RequestPermission", RequestPermission, needsPermission: false);
		Register("Page.Create", CreatePage);
		Register("Page.Update", UpdatePage);
		Register("Page.Action", RunAction);
		Register("Page.Draw", DrawPage);
		Register("Page.GetTexture", GetTexture);
		Register("Page.Input", SendInput);
		Register("Page.Remove", RemovePage);
		Register("Overlay.Suggest", SuggestOverlay);

		SendMessage("Ready", new JsonObject { ["apiVersion"] = _apiVersion });
	}

	public void Dispose()
	{
		if (_isDisposed) return;
		_isDisposed = true;

		_permissions.Changed -= OnPermissionChanged;
		_services.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;
		foreach (ICallGateProvider function in _functions)
		{
			function.UnregisterFunc();
		}

		if (_functions.Count > 0) SendMessage("Disposing", new JsonObject());
	}

	#region Infrastructure

	private delegate JsonObject? Handler(IpcRequest request, CallingPlugin caller);

	private void Register(string name, Handler handler, bool needsPermission = true, bool anyThread = false)
	{
		ICallGateProvider<string, string> provider = _services.PluginInterface.GetIpcProvider<string, string>($"Browsingway.{name}");
		provider.RegisterFunc(json => Invoke(name, provider, json, handler, needsPermission, anyThread));
		_functions.Add(provider);
	}

	private string Invoke(string name, ICallGateProvider provider, string json, Handler handler, bool needsPermission, bool anyThread)
	{
		try
		{
			if (!anyThread && !_services.Framework.IsInFrameworkUpdateThread)
			{
				throw new IpcException("wrong_thread", "Call this function from the framework or draw thread");
			}

			// Dalamud always knows it for plugins
			IExposedPlugin plugin = provider.GetContext()?.SourcePlugin ?? throw new IpcException("permission_denied", "Only plugins can use this function");
			CallingPlugin caller = new(plugin.InternalName, plugin.Name);
			if (needsPermission && _permissions.Get(caller.InternalName) == PermissionState.Denied)
			{
				throw new IpcException("permission_denied", "The user doesn't allow this plugin to show web content");
			}

			IpcRequest request = IpcRequest.Parse(json);
			JsonObject answer = handler(request, caller) ?? [];
			answer.Insert(0, "success", true);

			string[] ignoredFields = request.IgnoredFields.ToArray();
			if (ignoredFields.Length > 0) answer["ignoredFields"] = new JsonArray([.. ignoredFields.Select(f => (JsonNode)f)]);
			return answer.ToJsonString();
		}
		catch (IpcException e)
		{
			JsonObject answer = new() { ["success"] = false, ["error"] = e.Code, ["message"] = e.Message };
			if (e.FieldName != null) answer["field"] = e.FieldName;
			return answer.ToJsonString();
		}
		catch (Exception e)
		{
			_services.PluginLog.Error(e, $"IPC function {name} failed");
			return new JsonObject { ["success"] = false, ["error"] = "internal_error", ["message"] = e.Message }.ToJsonString();
		}
	}

	private void SendMessage(string channel, JsonObject data)
	{
		try
		{
			_services.PluginInterface.GetIpcProvider<string, object>($"Browsingway.{channel}").SendMessage(data.ToJsonString());
		}
		catch (Exception e)
		{
			// Errors of the other plugin end up here
			_services.PluginLog.Error(e, $"A plugin failed to handle a message of {channel}");
		}
	}

	private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args)
	{
		// Updates unload the old version as well. The new one may already be loaded when "Update" is reported.
		if (args.Kind != PluginListInvalidationKind.Unloaded) return;

		string[] plugins = args.AffectedInternalNames.ToArray();
		_services.Framework.RunOnFrameworkThread(() =>
		{
			foreach (string plugin in plugins)
			{
				_permissions.Withdraw(plugin);
				_pages.RemoveAll(plugin);
			}
		});
	}

	#endregion

	#region Permission

	private JsonObject GetInfo(IpcRequest request, CallingPlugin caller) => new()
	{
		["apiVersion"] = _apiVersion,
		["pluginVersion"] = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),
		["features"] = new JsonArray([.. _features.Select(f => (JsonNode)f)]),
		["permission"] = GetPermission(caller.InternalName)
	};

	private JsonObject RequestPermission(IpcRequest request, CallingPlugin caller)
	{
		_permissions.Ask(caller, isExplicit: true);
		return new JsonObject { ["permission"] = GetPermission(caller.InternalName) };
	}

	private string GetPermission(string internalName) => _permissions.Get(internalName).ToString().ToLowerInvariant();

	private void OnPermissionChanged(string internalName)
	{
		bool isGranted = _permissions.Get(internalName) == PermissionState.Granted;
		if (isGranted) _pages.OnAllowed(internalName);

		string permission = GetPermission(internalName);
		foreach (WebPage page in _pages.Pages.Where(p => p.Owner == internalName).ToArray())
		{
			page.RaiseEvent(new JsonObject { ["event"] = "permission", ["permission"] = permission });
		}

		if (!isGranted) _pages.RemoveAll(internalName);
		SendMessage($"Permission.{internalName}", new JsonObject { ["permission"] = permission });
	}

	#endregion

	#region Pages

	private JsonObject CreatePage(IpcRequest request, CallingPlugin caller)
	{
		WebPageOptions options = ReadOptions(request, new WebPageOptions());
		if (options is { Url: null, Html: null, Folder: null }) throw IpcException.Missing("url");

		if (_pages.Pages.Count(p => p.Owner == caller.InternalName) >= _maxPages)
		{
			throw new IpcException("limit_reached", $"A plugin can have {_maxPages} pages");
		}

		_permissions.Ask(caller, isExplicit: false);
		WebPage page = _pages.Create(caller.InternalName, options);
		string id = page.Id.ToString("N");
		page.EventRaised += data => SendMessage($"Page.Event.{id}", data);
		return new JsonObject { ["page"] = id };
	}

	private JsonObject? UpdatePage(IpcRequest request, CallingPlugin caller)
	{
		WebPage page = GetPage(request, caller);
		_pages.Update(page, ReadOptions(request, page.Options));
		return null;
	}

	private JsonObject? RemovePage(IpcRequest request, CallingPlugin caller)
	{
		_pages.Remove(GetPage(request, caller));
		return null;
	}

	private JsonObject? RunAction(IpcRequest request, CallingPlugin caller)
	{
		WebPage page = GetPage(request, caller);
		string action = request.GetString("action") ?? throw IpcException.Missing("action");
		switch (action)
		{
			case "navigate":
				page.Navigate(ReadUrl(request) ?? throw IpcException.Missing("url"));
				break;
			case "reload":
				page.Reload(request.GetBool("ignoreCache") ?? false);
				break;
			case "back":
				page.GoBack();
				break;
			case "forward":
				page.GoForward();
				break;
			case "executeJs":
				page.ExecuteJs(request.GetString("js", PageContent.MaxLength) ?? throw IpcException.Missing("js"));
				break;
			case "postMessage":
				if (!request.Contains("message")) throw IpcException.Missing("message");

				JsonNode? message = request.GetNode("message");
				if (message?.ToJsonString().Length > PageContent.MaxLength) throw IpcException.Invalid("message", "at most 1 MB long");
				page.PostMessage(message);
				break;
			case "openDevTools":
				page.OpenDevTools();
				break;
			default:
				throw new IpcException("unknown_action", $"There is no action {action}", "action");
		}

		return null;
	}

	private JsonObject DrawPage(IpcRequest request, CallingPlugin caller)
	{
		WebPage page = GetPage(request, caller);
		float width = request.GetFloat("width", float.MinValue, float.MaxValue) ?? throw IpcException.Missing("width");
		float height = request.GetFloat("height", float.MinValue, float.MaxValue) ?? throw IpcException.Missing("height");
		float opacity = request.GetFloat("opacity", 0, 100) ?? 100;
		bool hasInput = request.GetBool("input") ?? true;

		// ImGui would crash the game
		if (!ImGui.GetCurrentContext().WithinFrameScope) throw new IpcException("not_drawing", "Call this function while you draw your window");

		// Without permission there is nothing that could handle the input
		hasInput &= _permissions.Get(caller.InternalName) == PermissionState.Granted;
		PageDrawResult result = page.Draw(new Vector2(width, height), opacity / 100, hasInput);
		return new JsonObject { ["drawn"] = result.IsDrawn, ["hovered"] = result.IsHovered, ["focused"] = result.HasFocus };
	}

	private JsonObject GetTexture(IpcRequest request, CallingPlugin caller)
	{
		ImGuiSharedTexture? texture = GetPage(request, caller).GetTexture();
		return new JsonObject
		{
			["texture"] = texture?.Id.Handle ?? 0,
			["width"] = (int)(texture?.Size.X ?? 0),
			["height"] = (int)(texture?.Size.Y ?? 0)
		};
	}

	private JsonObject? SendInput(IpcRequest request, CallingPlugin caller)
	{
		WebPage page = GetPage(request, caller);
		string type = request.GetString("type") ?? throw IpcException.Missing("type");
		switch (type)
		{
			case "mouseMove":
				page.SendMouse(ReadPosition(request));
				break;
			case "mouseDown":
				MouseButton down = request.GetChoice("button", _mouseButtons) ?? MouseButton.Primary;
				bool isDoubleClick = request.GetInt("clicks", 1, 2) == 2;
				page.SendMouse(ReadPosition(request), down: down, doubleClicked: isDoubleClick ? down : MouseButton.None);
				break;
			case "mouseUp":
				page.SendMouse(ReadPosition(request), up: request.GetChoice("button", _mouseButtons) ?? MouseButton.Primary);
				break;
			case "mouseWheel":
				page.SendMouse(ReadPosition(request), wheel: new Vector2(request.GetFloat("deltaX", -1000, 1000) ?? 0, request.GetFloat("deltaY", -1000, 1000) ?? 0));
				break;
			case "mouseLeave":
				page.SendMouse(Vector2.Zero, isLeaving: true);
				break;
			case "focus":
				page.SetKeyboardFocus(request.GetBool("focused") ?? throw IpcException.Missing("focused"));
				break;
			case "text":
				page.InsertText(request.GetString("text", PageContent.MaxLength) ?? throw IpcException.Missing("text"));
				break;
			default:
				throw IpcException.Invalid("type", "one of mouseMove, mouseDown, mouseUp, mouseWheel, mouseLeave, focus, text");
		}

		return null;
	}

	private WebPage GetPage(IpcRequest request, CallingPlugin caller)
	{
		string id = request.GetString("page") ?? throw IpcException.Missing("page");
		return Guid.TryParse(id, out Guid guid) && _pages.Find(guid) is { } page && page.Owner == caller.InternalName
			? page
			: throw new IpcException("unknown_page", "The page doesn't exist", "page");
	}

	private static Vector2 ReadPosition(IpcRequest request) => new(
		request.GetFloat("x", -100_000, 100_000) ?? throw IpcException.Missing("x"),
		request.GetFloat("y", -100_000, 100_000) ?? throw IpcException.Missing("y"));

	#endregion

	#region Options

	/// <summary>
	/// Reads the options of a page, fields that are not given keep their current value.
	/// </summary>
	private static WebPageOptions ReadOptions(IpcRequest request, WebPageOptions current)
	{
		string? url = ReadUrl(request);
		string? html = request.GetString("html", PageContent.MaxLength);
		string? folder = request.GetString("folder");
		string[] contents = new[] { url != null ? "url" : null, html != null ? "html" : null, folder != null ? "folder" : null }.OfType<string>().ToArray();
		if (contents.Length > 1) throw IpcException.Invalid(contents[1], $"left out, because there is already {contents[0]}");
		if (folder != null && (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))) throw IpcException.Invalid("folder", "the full path of an existing directory");

		if (contents.Length > 0) current = current with { Url = url, Html = html, Folder = folder };

		WebPageWindowOptions? window = current.Window;
		if (request.GetObject("window") is { } windowRequest)
		{
			window = ReadWindow(windowRequest, window ?? new WebPageWindowOptions());
		}
		else if (request.Contains("window"))
		{
			// Explicitly null
			window = null;
		}

		return current with
		{
			Name = request.GetString("name", 100) ?? current.Name,
			Width = request.GetInt("width", 1, WebPage.MaxSize) ?? current.Width,
			Height = request.GetInt("height", 1, WebPage.MaxSize) ?? current.Height,
			Zoom = ReadZoom(request) ?? current.Zoom,
			Framerate = ReadFramerate(request) ?? current.Framerate,
			Muted = request.GetBool("muted") ?? current.Muted,
			Transparent = request.GetBool("transparent") ?? current.Transparent,
			Paused = request.GetBool("paused") ?? current.Paused,
			Css = request.GetString("css", PageContent.MaxLength) ?? current.Css,
			Js = request.GetString("js", PageContent.MaxLength) ?? current.Js,
			Window = window
		};
	}

	private static WebPageWindowOptions ReadWindow(IpcRequest request, WebPageWindowOptions current)
	{
		WindowPlacement placement = request.GetChoice("placement", _placements) ?? current.Placement;
		if (placement != current.Placement)
		{
			// Pixels and percent can't be converted
			current = current with { X = null, Y = null, Width = null, Height = null };
		}

		bool isFree = placement == WindowPlacement.Free;
		float maxPosition = isFree ? 100_000 : 100;
		float maxSize = isFree ? WebPage.MaxSize : 100;
		return current with
		{
			Placement = placement,
			Anchor = request.GetChoice("anchor", _anchors) ?? current.Anchor,
			X = request.GetFloat("x", -maxPosition, maxPosition) ?? current.X,
			Y = request.GetFloat("y", -maxPosition, maxPosition) ?? current.Y,
			Width = request.GetFloat("width", 1, maxSize) ?? current.Width,
			Height = request.GetFloat("height", 1, maxSize) ?? current.Height,
			Visible = request.GetBool("visible") ?? current.Visible,
			Opacity = request.GetFloat("opacity", 0, 100) ?? current.Opacity,
			Locked = request.GetBool("locked") ?? current.Locked,
			ClickThrough = request.GetBool("clickThrough") ?? current.ClickThrough,
			TypeThrough = request.GetBool("typeThrough") ?? current.TypeThrough
		};
	}

	private static string? ReadUrl(IpcRequest request)
	{
		if (request.GetString("url", 10_000) is not { } url) return null;

		return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
			? url
			: throw IpcException.Invalid("url", "an http or https address");
	}

	private static float? ReadZoom(IpcRequest request) => request.GetFloat("zoom", 10, 500);

	private static int? ReadFramerate(IpcRequest request) => request.GetInt("framerate", 1, 144);

	#endregion

	#region Overlays

	private JsonObject? SuggestOverlay(IpcRequest request, CallingPlugin caller)
	{
		string name = request.GetString("name", 100) ?? "";
		OverlayConfiguration overlay = new()
		{
			Name = name.Trim().Length > 0 ? name : throw IpcException.Missing("name"),
			Url = ReadUrl(request) ?? throw IpcException.Missing("url")
		};
		if (request.GetObject("window") is { } window)
		{
			WebPageWindowOptions options = ReadWindow(window, new WebPageWindowOptions());
			options.ApplyTo(overlay);
			if (options.Placement != WindowPlacement.Anchored)
			{
				// Overlays can't store it, the user places them
				window.Ignore("x", "y", "width", "height");
			}
		}

		overlay.Zoom = ReadZoom(request) ?? overlay.Zoom;
		overlay.Framerate = ReadFramerate(request) ?? overlay.Framerate;
		overlay.Muted = request.GetBool("muted") ?? overlay.Muted;
		overlay.CustomCss = request.GetString("css", PageContent.MaxLength) ?? overlay.CustomCss;
		overlay.CustomJs = request.GetString("js", PageContent.MaxLength) ?? overlay.CustomJs;
		overlay.BaseVisibility = request.GetChoice("visibility", _visibilities) ?? overlay.BaseVisibility;
		foreach (IpcRequest rule in request.GetObjects("visibilityRules"))
		{
			overlay.VisibilityRules.Add(new VisibilityRule
			{
				Trigger = rule.GetChoice("trigger", _triggers) ?? throw IpcException.Missing(rule.GetPath("trigger")),
				Action = rule.GetChoice("action", _actions) ?? throw IpcException.Missing(rule.GetPath("action")),
				Enabled = rule.GetBool("enabled") ?? true,
				Negated = rule.GetBool("negated") ?? false,
				DelaySeconds = rule.GetInt("delay", 0, 3600) ?? 0
			});
		}

		_suggestOverlay(overlay, caller.Name);
		return null;
	}

	#endregion
}