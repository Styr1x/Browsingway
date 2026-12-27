using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Services.PluginIpc;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Browsingway.Services.PluginIpc;

/// <summary>
/// Functions for other plugins, see IPC_API.md. Within an API version things are only added, never changed.
/// </summary>
internal sealed class PluginIpcService : IDisposable
{
	private const int _apiVersion = 1;
	private const int _maxWebContents = 20;

	private static readonly string[] _features = ["webContent.draw", "webContent.texture", "webContent.input", "webContent.html", "webContent.folder", "webContent.window", "overlay.suggest"];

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
	private readonly PluginWebContentManager _webContents;
	private readonly PluginPermissions _permissions;
	private readonly Action<OverlayConfiguration, string> _suggestOverlay;
	private readonly List<ICallGateProvider> _functions = [];
	private bool _isDisposed;

	/// <param name="suggestOverlay">Shows a new overlay to the user, with the name of the plugin that suggests it.</param>
	public PluginIpcService(ServiceContainer services, PluginWebContentManager webContents, PluginPermissions permissions, Action<OverlayConfiguration, string> suggestOverlay)
	{
		_services = services;
		_webContents = webContents;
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
		Register("WebContent.Create", CreateWebContent);
		Register("WebContent.Update", UpdateWebContent);
		Register("WebContent.Action", RunAction);
		Register("WebContent.Draw", DrawWebContent);
		Register("WebContent.GetTexture", GetTexture);
		Register("WebContent.Input", SendInput);
		Register("WebContent.Remove", RemoveWebContent);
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

	private delegate JsonObject? Handler(PluginIpcRequest request, CallingPlugin caller);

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
				throw new PluginIpcException("wrong_thread", "Call this function from the framework or draw thread");
			}

			// Dalamud always knows it for plugins
			IExposedPlugin plugin = provider.GetContext()?.SourcePlugin ?? throw new PluginIpcException("permission_denied", "Only plugins can use this function");
			CallingPlugin caller = new(plugin.InternalName, plugin.Name);
			if (needsPermission && _permissions.Get(caller.InternalName) == PermissionState.Denied)
			{
				throw new PluginIpcException("permission_denied", "The user doesn't allow this plugin to show web content");
			}

			PluginIpcRequest request = PluginIpcRequest.Parse(json);
			JsonObject answer = handler(request, caller) ?? [];
			answer.Insert(0, "success", true);

			string[] ignoredFields = request.IgnoredFields.ToArray();
			if (ignoredFields.Length > 0) answer["ignoredFields"] = new JsonArray([.. ignoredFields.Select(f => (JsonNode)f)]);
			return answer.ToJsonString();
		}
		catch (PluginIpcException e)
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
				_webContents.RemoveAll(plugin);
			}
		});
	}

	#endregion

	#region Permission

	private JsonObject GetInfo(PluginIpcRequest request, CallingPlugin caller) => new()
	{
		["apiVersion"] = _apiVersion,
		["pluginVersion"] = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),
		["features"] = new JsonArray([.. _features.Select(f => (JsonNode)f)]),
		["permission"] = GetPermission(caller.InternalName)
	};

	private JsonObject RequestPermission(PluginIpcRequest request, CallingPlugin caller)
	{
		_permissions.Ask(caller, isExplicit: true);
		return new JsonObject { ["permission"] = GetPermission(caller.InternalName) };
	}

	private string GetPermission(string internalName) => _permissions.Get(internalName).ToString().ToLowerInvariant();

	private void OnPermissionChanged(string internalName)
	{
		bool isGranted = _permissions.Get(internalName) == PermissionState.Granted;
		if (isGranted) _webContents.OnAllowed(internalName);

		// Removed answers are reported as "denied" too: the plugin loses its web contents either way, but may ask again
		string permission = isGranted ? "granted" : "denied";
		foreach (PluginWebContent webContent in _webContents.All.Where(p => p.Owner == internalName).ToArray())
		{
			webContent.RaiseEvent(new JsonObject { ["event"] = "permission", ["permission"] = permission });
		}

		if (!isGranted) _webContents.RemoveAll(internalName);
		SendMessage($"Permission.{internalName}", new JsonObject { ["permission"] = permission });
	}

	#endregion

	#region Web contents

	private JsonObject CreateWebContent(PluginIpcRequest request, CallingPlugin caller)
	{
		PluginWebContentOptions options = ReadOptions(request, new PluginWebContentOptions());
		if (options is { Url: null, Html: null, Folder: null }) throw PluginIpcException.Missing("url");

		if (_webContents.All.Count(p => p.Owner == caller.InternalName) >= _maxWebContents)
		{
			throw new PluginIpcException("limit_reached", $"A plugin can have {_maxWebContents} web contents");
		}

		_permissions.Ask(caller, isExplicit: false);
		PluginWebContent webContent = _webContents.Create(caller.InternalName, options);
		string id = webContent.Id.ToString("N");
		webContent.EventRaised += data => SendMessage($"WebContent.Event.{id}", data);
		return new JsonObject { ["webContent"] = id };
	}

	private JsonObject? UpdateWebContent(PluginIpcRequest request, CallingPlugin caller)
	{
		PluginWebContent webContent = GetWebContent(request, caller);
		_webContents.Update(webContent, ReadOptions(request, webContent.Options));
		return null;
	}

	private JsonObject? RemoveWebContent(PluginIpcRequest request, CallingPlugin caller)
	{
		_webContents.Remove(GetWebContent(request, caller));
		return null;
	}

	private JsonObject? RunAction(PluginIpcRequest request, CallingPlugin caller)
	{
		PluginWebContent webContent = GetWebContent(request, caller);
		string action = request.GetString("action") ?? throw PluginIpcException.Missing("action");
		switch (action)
		{
			case "navigate":
				webContent.Navigate(ReadUrl(request) ?? throw PluginIpcException.Missing("url"));
				break;
			case "reload":
				webContent.Reload(request.GetBool("ignoreCache") ?? false);
				break;
			case "back":
				webContent.GoBack();
				break;
			case "forward":
				webContent.GoForward();
				break;
			case "executeJs":
				webContent.ExecuteJs(request.GetString("js", PluginContentConstants.MaxLength) ?? throw PluginIpcException.Missing("js"));
				break;
			case "postMessage":
				if (!request.Contains("message")) throw PluginIpcException.Missing("message");

				JsonNode? message = request.GetNode("message");
				if (message?.ToJsonString().Length > PluginContentConstants.MaxLength) throw PluginIpcException.Invalid("message", "at most 1 MB long");
				webContent.PostMessage(message);
				break;
			case "openDevTools":
				webContent.OpenDevTools();
				break;
			default:
				throw new PluginIpcException("unknown_action", $"There is no action {action}", "action");
		}

		return null;
	}

	private JsonObject DrawWebContent(PluginIpcRequest request, CallingPlugin caller)
	{
		PluginWebContent webContent = GetWebContent(request, caller);
		float width = request.GetFloat("width", float.MinValue, float.MaxValue) ?? throw PluginIpcException.Missing("width");
		float height = request.GetFloat("height", float.MinValue, float.MaxValue) ?? throw PluginIpcException.Missing("height");
		float opacity = request.GetFloat("opacity", 0, 100) ?? 100;
		bool hasInput = request.GetBool("input") ?? true;

		// ImGui would crash the game
		if (!ImGui.GetCurrentContext().WithinFrameScope) throw new PluginIpcException("not_drawing", "Call this function while you draw your window");

		// Without permission there is nothing that could handle the input
		hasInput &= _permissions.Get(caller.InternalName) == PermissionState.Granted;
		WebContentDrawResult result = webContent.Draw(new Vector2(width, height), opacity / 100, hasInput);
		return new JsonObject { ["drawn"] = result.IsDrawn, ["hovered"] = result.IsHovered, ["focused"] = result.HasFocus };
	}

	private JsonObject GetTexture(PluginIpcRequest request, CallingPlugin caller)
	{
		ImGuiSharedTexture? texture = GetWebContent(request, caller).GetTexture();
		return new JsonObject
		{
			["texture"] = texture?.Id.Handle ?? 0,
			["width"] = (int)(texture?.Size.X ?? 0),
			["height"] = (int)(texture?.Size.Y ?? 0)
		};
	}

	private JsonObject? SendInput(PluginIpcRequest request, CallingPlugin caller)
	{
		PluginWebContent webContent = GetWebContent(request, caller);
		string type = request.GetString("type") ?? throw PluginIpcException.Missing("type");
		switch (type)
		{
			case "mouseMove":
				webContent.SendMouse(ReadPosition(request));
				break;
			case "mouseDown":
				MouseButton down = request.GetChoice("button", _mouseButtons) ?? MouseButton.Primary;
				bool isDoubleClick = request.GetInt("clicks", 1, 2) == 2;
				webContent.SendMouse(ReadPosition(request), down: down, doubleClicked: isDoubleClick ? down : MouseButton.None);
				break;
			case "mouseUp":
				webContent.SendMouse(ReadPosition(request), up: request.GetChoice("button", _mouseButtons) ?? MouseButton.Primary);
				break;
			case "mouseWheel":
				webContent.SendMouse(ReadPosition(request), wheel: new Vector2(request.GetFloat("deltaX", -1000, 1000) ?? 0, request.GetFloat("deltaY", -1000, 1000) ?? 0));
				break;
			case "mouseLeave":
				webContent.SendMouse(Vector2.Zero, isLeaving: true);
				break;
			case "focus":
				webContent.SetKeyboardFocus(request.GetBool("focused") ?? throw PluginIpcException.Missing("focused"));
				break;
			case "text":
				webContent.InsertText(request.GetString("text", PluginContentConstants.MaxLength) ?? throw PluginIpcException.Missing("text"));
				break;
			default:
				throw PluginIpcException.Invalid("type", "one of mouseMove, mouseDown, mouseUp, mouseWheel, mouseLeave, focus, text");
		}

		return null;
	}

	private PluginWebContent GetWebContent(PluginIpcRequest request, CallingPlugin caller)
	{
		string id = request.GetString("webContent") ?? throw PluginIpcException.Missing("webContent");
		return Guid.TryParse(id, out Guid guid) && _webContents.Find(guid) is { } webContent && webContent.Owner == caller.InternalName
			? webContent
			: throw new PluginIpcException("unknown_web_content", "The web content doesn't exist", "webContent");
	}

	private static Vector2 ReadPosition(PluginIpcRequest request) => new(
		request.GetFloat("x", -100_000, 100_000) ?? throw PluginIpcException.Missing("x"),
		request.GetFloat("y", -100_000, 100_000) ?? throw PluginIpcException.Missing("y"));

	#endregion

	#region Options

	/// <summary>
	/// Reads the options of a web content, fields that are not given keep their current value.
	/// </summary>
	private static PluginWebContentOptions ReadOptions(PluginIpcRequest request, PluginWebContentOptions current)
	{
		string? url = ReadUrl(request);
		string? html = request.GetString("html", PluginContentConstants.MaxHtmlLength);
		string? folder = request.GetString("folder");
		string[] contents = new[] { url != null ? "url" : null, html != null ? "html" : null, folder != null ? "folder" : null }.OfType<string>().ToArray();
		if (contents.Length > 1) throw PluginIpcException.Invalid(contents[1], $"left out, because there is already {contents[0]}");
		if (folder != null && (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))) throw PluginIpcException.Invalid("folder", "the full path of an existing directory");

		if (contents.Length > 0) current = current with { Url = url, Html = html, Folder = folder };

		PluginWebContentWindowOptions? window = current.Window;
		if (request.GetObject("window") is { } windowRequest)
		{
			window = ReadWindow(windowRequest, window ?? new PluginWebContentWindowOptions());
		}
		else if (request.Contains("window"))
		{
			// Explicitly null
			window = null;
		}

		return current with
		{
			Name = request.GetString("name", 100) ?? current.Name,
			Width = request.GetInt("width", 1, PluginWebContent.MaxSize) ?? current.Width,
			Height = request.GetInt("height", 1, PluginWebContent.MaxSize) ?? current.Height,
			Zoom = ReadZoom(request) ?? current.Zoom,
			Framerate = ReadFramerate(request) ?? current.Framerate,
			Muted = request.GetBool("muted") ?? current.Muted,
			Transparent = request.GetBool("transparent") ?? current.Transparent,
			Paused = request.GetBool("paused") ?? current.Paused,
			Css = request.GetString("css", PluginContentConstants.MaxLength) ?? current.Css,
			Js = request.GetString("js", PluginContentConstants.MaxLength) ?? current.Js,
			Window = window
		};
	}

	private static PluginWebContentWindowOptions ReadWindow(PluginIpcRequest request, PluginWebContentWindowOptions current)
	{
		WindowPlacement placement = request.GetChoice("placement", _placements) ?? current.Placement;
		if (placement != current.Placement)
		{
			// Pixels and percent can't be converted
			current = current with { X = null, Y = null, Width = null, Height = null };
		}

		bool isFree = placement == WindowPlacement.Free;
		float maxPosition = isFree ? 100_000 : 100;
		float maxSize = isFree ? PluginWebContent.MaxSize : 100;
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

	private static string? ReadUrl(PluginIpcRequest request)
	{
		if (request.GetString("url", 10_000) is not { } url) return null;

		return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
			? url
			: throw PluginIpcException.Invalid("url", "an http or https address");
	}

	private static float? ReadZoom(PluginIpcRequest request) => request.GetFloat("zoom", 10, 500);

	private static int? ReadFramerate(PluginIpcRequest request) => request.GetInt("framerate", 1, 144);

	#endregion

	#region Overlays

	private JsonObject? SuggestOverlay(PluginIpcRequest request, CallingPlugin caller)
	{
		string name = request.GetString("name", 100) ?? "";
		OverlayConfiguration overlay = new()
		{
			Name = name.Trim().Length > 0 ? name : throw PluginIpcException.Missing("name"),
			Url = ReadUrl(request) ?? throw PluginIpcException.Missing("url")
		};
		if (request.GetObject("window") is { } window)
		{
			PluginWebContentWindowOptions options = ReadWindow(window, new PluginWebContentWindowOptions());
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
		overlay.CustomCss = request.GetString("css", PluginContentConstants.MaxLength) ?? overlay.CustomCss;
		overlay.CustomJs = request.GetString("js", PluginContentConstants.MaxLength) ?? overlay.CustomJs;
		overlay.BaseVisibility = request.GetChoice("visibility", _visibilities) ?? overlay.BaseVisibility;
		foreach (PluginIpcRequest rule in request.GetObjects("visibilityRules"))
		{
			overlay.VisibilityRules.Add(new VisibilityRule
			{
				Trigger = rule.GetChoice("trigger", _triggers) ?? throw PluginIpcException.Missing(rule.GetPath("trigger")),
				Action = rule.GetChoice("action", _actions) ?? throw PluginIpcException.Missing(rule.GetPath("action")),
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