#nullable enable

using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BrowsingwayApi;

/// <summary>
/// Shows web content with Browsingway. Copy this file into your plugin, it doesn't need anything else.
/// Everything is described in https://github.com/Styr1x/Browsingway/blob/main/IPC_API.md
/// <code>
/// client = new BrowsingwayClient(pluginInterface, framework, log);
/// content = client.CreateWebContent(new WebContentOptions { Url = "https://dalamud.dev" });
///
/// // Every frame, inside of your ImGui window
/// content.Draw(ImGui.GetContentRegionAvail());
/// </code>
/// Web contents can be created at any time. They appear as soon as Browsingway is loaded and the user has allowed it.
/// </summary>
public sealed class BrowsingwayClient : IDisposable
{
	internal static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	private readonly IDalamudPluginInterface _pluginInterface;
	private readonly IFramework _framework;
	private readonly IPluginLog _log;
	private readonly ICallGateSubscriber<string, object> _ready;
	private readonly ICallGateSubscriber<string, object> _disposing;
	private readonly ICallGateSubscriber<string, object> _permission;
	private readonly Dictionary<string, ICallGateSubscriber<string, string>> _functions = [];
	private readonly List<WebContent> _webContents = [];
	private readonly HashSet<string> _loggedErrors = [];
	private string[] _features = [];
	private bool _isDisposed;

	public BrowsingwayClient(IDalamudPluginInterface pluginInterface, IFramework framework, IPluginLog log)
	{
		_pluginInterface = pluginInterface;
		_framework = framework;
		_log = log;
		_ready = pluginInterface.GetIpcSubscriber<string, object>("Browsingway.Ready");
		_disposing = pluginInterface.GetIpcSubscriber<string, object>("Browsingway.Disposing");
		_permission = pluginInterface.GetIpcSubscriber<string, object>($"Browsingway.Permission.{pluginInterface.InternalName}");
		_ready.Subscribe(OnReady);
		_disposing.Subscribe(OnDisposing);
		_permission.Subscribe(OnPermission);
		_framework.RunOnFrameworkThread(Connect);
	}

	/// <summary>Browsingway is loaded.</summary>
	public bool IsAvailable { get; private set; }

	/// <summary>Whether the user allows your plugin to show web content.</summary>
	public BrowsingwayPermission Permission { get; private set; }

	/// <summary><see cref="IsAvailable"/> or <see cref="Permission"/> has changed.</summary>
	public event Action? StateChanged;

	/// <summary>Checks if the loaded version of Browsingway supports something, e.g. "webContent.html".</summary>
	public bool Supports(string feature) => _features.Contains(feature);

	/// <summary>Asks the user, if they haven't decided yet. Otherwise this happens with the first web content.</summary>
	public void RequestPermission() => _framework.RunOnFrameworkThread(() => { Call("RequestPermission", []); });

	/// <summary>Creates a web content, it can show any website or your own files. It stays valid if Browsingway is loaded later or gets updated, but then starts from the beginning.</summary>
	public WebContent CreateWebContent(WebContentOptions options)
	{
		WebContent webContent = new(this, ToJson(options));
		_framework.RunOnFrameworkThread(() =>
		{
			if (_isDisposed || webContent.IsDisposed) return;

			_webContents.Add(webContent);
			webContent.Create();
		});
		return webContent;
	}

	/// <summary>Opens the settings of Browsingway with a new overlay. The user decides whether to save it.</summary>
	public void SuggestOverlay(OverlaySuggestion overlay) => _framework.RunOnFrameworkThread(() => { Call("Overlay.Suggest", ToJson(overlay)); });

	public void Dispose()
	{
		if (_isDisposed) return;
		_isDisposed = true;

		_ready.Unsubscribe(OnReady);
		_disposing.Unsubscribe(OnDisposing);
		_permission.Unsubscribe(OnPermission);

		// Browsingway removes the web contents of unloaded plugins on its own
		foreach (WebContent webContent in _webContents.ToArray()) webContent.Forget();
	}

	internal static JsonObject ToJson(object value) => (JsonObject)JsonSerializer.SerializeToNode(value, value.GetType(), _jsonOptions)!;

	internal ICallGateSubscriber<string, object> GetEvents(string webContent) => _pluginInterface.GetIpcSubscriber<string, object>($"Browsingway.WebContent.Event.{webContent}");

	internal void RunOnFrameworkThread(Action action) => _framework.RunOnFrameworkThread(action);

	internal void Remove(WebContent webContent) => _webContents.Remove(webContent);

	/// <summary>
	/// Calls a function and returns the answer, or null if it failed. Errors are only logged once, many functions are called in every frame.
	/// </summary>
	internal JsonObject? Call(string function, JsonObject request)
	{
		if (_isDisposed) return null;

		if (!_functions.TryGetValue(function, out ICallGateSubscriber<string, string>? subscriber))
		{
			_functions[function] = subscriber = _pluginInterface.GetIpcSubscriber<string, string>($"Browsingway.{function}");
		}

		JsonObject answer;
		try
		{
			answer = (JsonObject)JsonNode.Parse(subscriber.InvokeFunc(request.ToJsonString()))!;
		}
		catch (IpcNotReadyError)
		{
			return null;
		}

		if (answer["ignoredFields"] is JsonArray ignored)
		{
			LogOnce($"The installed version of Browsingway doesn't support these fields of {function}: {string.Join(", ", ignored)}");
		}

		if ((bool)answer["success"]!) return answer;

		// Not an error, see Permission
		if ((string?)answer["error"] != "permission_denied") LogOnce($"Browsingway.{function} failed: {answer["message"]} ({answer["error"]})");
		return null;
	}

	internal void LogOnce(string message)
	{
		if (_loggedErrors.Add(message)) _log.Warning(message);
	}

	private void Connect()
	{
		if (Call("GetInfo", []) is not { } info) return;

		IsAvailable = true;
		_features = info["features"]!.AsArray().Select(f => (string)f!).ToArray();
		Permission = ParsePermission(info);
		foreach (WebContent webContent in _webContents.ToArray()) webContent.Create();
		StateChanged?.Invoke();
	}

	private void OnReady(string _) => Connect();

	// Can arrive in another thread
	private void OnDisposing(string _) => _framework.RunOnFrameworkThread(() =>
	{
		IsAvailable = false;
		foreach (WebContent webContent in _webContents.ToArray()) webContent.Forget();
		StateChanged?.Invoke();
	});

	private void OnPermission(string json)
	{
		Permission = ParsePermission((JsonObject)JsonNode.Parse(json)!);
		foreach (WebContent webContent in _webContents.ToArray())
		{
			// Browsingway has removed them if the answer is no
			if (Permission == BrowsingwayPermission.Denied) webContent.Forget();
			else webContent.Create();
		}

		StateChanged?.Invoke();
	}

	private static BrowsingwayPermission ParsePermission(JsonObject data) =>
		Enum.TryParse((string?)data["permission"], true, out BrowsingwayPermission permission) ? permission : BrowsingwayPermission.Undecided;
}

public enum BrowsingwayPermission
{
	Undecided,
	Granted,
	Denied
}

/// <summary>
/// Web content that belongs to your plugin. It stays the same when it loads another page.
/// </summary>
public sealed class WebContent : IDisposable
{
	private readonly BrowsingwayClient _client;
	private readonly JsonObject _options;
	private ICallGateSubscriber<string, object>? _events;
	private string? _id;

	internal WebContent(BrowsingwayClient client, JsonObject options)
	{
		_client = client;
		_options = options;
	}

	/// <summary>A page was loaded, with its address and HTTP status.</summary>
	public event Action<string, int>? Loaded;

	/// <summary>A page couldn't be loaded, with its address and the reason.</summary>
	public event Action<string, string>? LoadFailed;

	/// <summary>The page has called browsingway.postMessage, with the message and the address of the page.</summary>
	public event Action<JsonNode?, string>? MessageReceived;

	/// <summary>The user clicked a link that opens a new window. Nothing happens unless you handle it.</summary>
	public event Action<string>? WindowRequested;

	/// <summary>The render process has crashed. The page is loaded again, its state is lost.</summary>
	public event Action? Restarted;

	/// <summary>Current address.</summary>
	public string Address { get; private set; } = "";

	/// <summary>Current title.</summary>
	public string Title { get; private set; } = "";

	/// <summary>Mouse cursor the page wants, as in CSS. <see cref="Draw"/> already uses it.</summary>
	public string Cursor { get; private set; } = "default";

	internal bool IsDisposed { get; private set; }

	/// <summary>Changes the options, properties that are not set stay as they are.</summary>
	public void Update(WebContentOptions changes)
	{
		JsonObject json = BrowsingwayClient.ToJson(changes);
		_client.RunOnFrameworkThread(() =>
		{
			Remember(json);
			Call("WebContent.Update", json);
		});
	}

	/// <summary>Removes the window of Browsingway, the web content itself stays.</summary>
	public void RemoveWindow() => _client.RunOnFrameworkThread(() =>
	{
		_options.Remove("window");
		Call("WebContent.Update", new JsonObject { ["window"] = null });
	});

	/// <summary>
	/// Draws it at the cursor of the current ImGui window and forwards mouse and keyboard. Has to be called in every frame.
	/// </summary>
	/// <param name="size">Size in pixels, it is resized to that.</param>
	/// <param name="opacity">0 to 100.</param>
	/// <param name="input">Whether mouse and keyboard are forwarded.</param>
	public WebContentDrawResult Draw(Vector2 size, float opacity = 100, bool input = true)
	{
		JsonObject? answer = Call("WebContent.Draw", new JsonObject { ["width"] = size.X, ["height"] = size.Y, ["opacity"] = opacity, ["input"] = input });
		if (answer == null)
		{
			// Same layout as with a picture
			ImGui.Dummy(Vector2.Max(size, Vector2.One));
			return default;
		}

		return new WebContentDrawResult((bool)answer["drawn"]!, (bool)answer["hovered"]!, (bool)answer["focused"]!);
	}

	/// <summary>
	/// Gets the current picture to draw it on your own, or null if there is none yet. Only valid for the current frame, never store it.
	/// </summary>
	public WebContentTexture? GetTexture()
	{
		return Call("WebContent.GetTexture", []) is { } answer && (ulong)answer["texture"]! is var handle and not 0
			? new WebContentTexture(new ImTextureID(handle), new Vector2((int)answer["width"]!, (int)answer["height"]!))
			: null;
	}

	/// <summary>
	/// Sends a message, it arrives as the "browsingway" event of the window. Wait for <see cref="Loaded"/> before you send the first one.
	/// </summary>
	public void PostMessage(object? message) =>
		RunAction("postMessage", new JsonObject { ["message"] = JsonSerializer.SerializeToNode(message, BrowsingwayClient._jsonOptions) });

	/// <summary>Opens an address, like entering it in a browser.</summary>
	public void Navigate(string url)
	{
		_client.RunOnFrameworkThread(() => Remember(new JsonObject { ["url"] = url }));
		RunAction("navigate", new JsonObject { ["url"] = url });
	}

	public void ExecuteJs(string js) => RunAction("executeJs", new JsonObject { ["js"] = js });
	public void Reload(bool ignoreCache = false) => RunAction("reload", new JsonObject { ["ignoreCache"] = ignoreCache });
	public void GoBack() => RunAction("back", []);
	public void GoForward() => RunAction("forward", []);
	public void OpenDevTools() => RunAction("openDevTools", []);

	// Input if you draw it on your own, positions are in pixels of the texture
	public void MouseMove(Vector2 position) => SendInput("mouseMove", position, []);
	public void MouseDown(Vector2 position, WebContentMouseButton button = WebContentMouseButton.Left, bool isDoubleClick = false) =>
		SendInput("mouseDown", position, new JsonObject { ["button"] = GetName(button), ["clicks"] = isDoubleClick ? 2 : 1 });
	public void MouseUp(Vector2 position, WebContentMouseButton button = WebContentMouseButton.Left) => SendInput("mouseUp", position, new JsonObject { ["button"] = GetName(button) });
	public void MouseWheel(Vector2 position, Vector2 delta) => SendInput("mouseWheel", position, new JsonObject { ["deltaX"] = delta.X, ["deltaY"] = delta.Y });
	public void MouseLeave() => SendInput("mouseLeave", null, []);

	/// <summary>The keyboard goes to the page while it is true.</summary>
	public void SetKeyboardFocus(bool focused) => SendInput("focus", null, new JsonObject { ["focused"] = focused });

	/// <summary>Types a text.</summary>
	public void TypeText(string text) => SendInput("text", null, new JsonObject { ["text"] = text });

	public void Dispose() => _client.RunOnFrameworkThread(() =>
	{
		if (IsDisposed) return;
		IsDisposed = true;

		Call("WebContent.Remove", []);
		Forget();
		_client.Remove(this);
	});

	internal void Create()
	{
		if (_id != null || _client.Call("WebContent.Create", (JsonObject)_options.DeepClone()) is not { } answer) return;

		_id = (string)answer["webContent"]!;
		_events = _client.GetEvents(_id);
		_events.Subscribe(OnEvent);
	}

	/// <summary>
	/// It doesn't exist in Browsingway anymore.
	/// </summary>
	internal void Forget()
	{
		_events?.Unsubscribe(OnEvent);
		_events = null;
		_id = null;
	}

	/// <summary>
	/// Merges changes into the options, they are needed if it has to be created again.
	/// </summary>
	private void Remember(JsonObject changes)
	{
		if (changes.ContainsKey("url") || changes.ContainsKey("html") || changes.ContainsKey("folder"))
		{
			_options.Remove("url");
			_options.Remove("html");
			_options.Remove("folder");
		}

		foreach ((string name, JsonNode? value) in changes)
		{
			if (value is JsonObject window && _options[name] is JsonObject oldWindow)
			{
				if (window["placement"] is { } placement && (string?)placement != ((string?)oldWindow["placement"] ?? "free"))
				{
					// They have another unit now, Browsingway forgets them as well
					foreach (string field in new[] { "x", "y", "width", "height" }) oldWindow.Remove(field);
				}

				foreach ((string windowField, JsonNode? windowValue) in window) oldWindow[windowField] = windowValue?.DeepClone();
			}
			else
			{
				_options[name] = value?.DeepClone();
			}
		}
	}

	private JsonObject? Call(string function, JsonObject request)
	{
		if (_id == null) return null;

		request["webContent"] = _id;
		return _client.Call(function, request);
	}

	private void RunAction(string action, JsonObject request)
	{
		request["action"] = action;
		_client.RunOnFrameworkThread(() => Call("WebContent.Action", request));
	}

	private void SendInput(string type, Vector2? position, JsonObject request)
	{
		request["type"] = type;
		if (position != null)
		{
			request["x"] = position.Value.X;
			request["y"] = position.Value.Y;
		}

		_client.RunOnFrameworkThread(() => Call("WebContent.Input", request));
	}

	private void OnEvent(string json)
	{
		JsonObject data = (JsonObject)JsonNode.Parse(json)!;
		string url = (string?)data["url"] ?? "";
		switch ((string?)data["event"])
		{
			case "loaded":
				Loaded?.Invoke(url, (int)data["status"]!);
				break;
			case "loadFailed":
				LoadFailed?.Invoke(url, (string)data["reason"]!);
				break;
			case "address":
				Address = url;
				break;
			case "title":
				Title = (string)data["title"]!;
				break;
			case "cursor":
				Cursor = (string)data["cursor"]!;
				break;
			case "openWindow":
				WindowRequested?.Invoke(url);
				break;
			case "message":
				MessageReceived?.Invoke(data["message"], url);
				break;
			case "restarted":
				Restarted?.Invoke();
				break;
		}
	}

	private static string GetName(WebContentMouseButton button) => button.ToString().ToLowerInvariant();
}

/// <summary>Result of <see cref="WebContent.Draw"/>. <see cref="IsDrawn"/> is false while there is no picture yet.</summary>
public readonly record struct WebContentDrawResult(bool IsDrawn, bool IsHovered, bool IsFocused);

/// <summary>Current picture, only valid for the current frame.</summary>
public readonly record struct WebContentTexture(ImTextureID Handle, Vector2 Size);

public enum WebContentMouseButton
{
	Left,
	Right,
	Middle
}

/// <summary>
/// Exactly one of <see cref="Url"/>, <see cref="Html"/> and <see cref="Folder"/> is needed, everything else is optional.
/// </summary>
public sealed class WebContentOptions
{
	public string? Url { get; set; }

	/// <summary>The content itself, up to 10 MB.</summary>
	public string? Html { get; set; }

	/// <summary>Directory with your own files, starts with its index.html.</summary>
	public string? Folder { get; set; }

	/// <summary>Shown to the user. The position of windows is only remembered with a name.</summary>
	public string? Name { get; set; }

	public int? Width { get; set; }
	public int? Height { get; set; }

	/// <summary>10 to 500 percent.</summary>
	public float? Zoom { get; set; }

	/// <summary>1 to 144.</summary>
	public int? Framerate { get; set; }

	public bool? Muted { get; set; }

	/// <summary>True by default. Without it, pages that don't set a background are white.</summary>
	public bool? Transparent { get; set; }

	/// <summary>Stops painting, the page keeps running.</summary>
	public bool? Paused { get; set; }

	/// <summary>Added to every page that gets loaded.</summary>
	public string? Css { get; set; }

	/// <summary>Executed after every page was loaded.</summary>
	public string? Js { get; set; }

	/// <summary>Shows it in a window managed by Browsingway.</summary>
	public WebContentWindowOptions? Window { get; set; }
}

public sealed class WebContentWindowOptions
{
	public WebContentWindowPlacement? Placement { get; set; }

	/// <summary>Only for <see cref="WebContentWindowPlacement.Anchored"/>.</summary>
	public WebContentWindowAnchor? Anchor { get; set; }

	/// <summary>Free: first position in pixels. Anchored: distance from the anchor in percent of the screen.</summary>
	public float? X { get; set; }

	/// <inheritdoc cref="X"/>
	public float? Y { get; set; }

	/// <summary>Free: first size in pixels. Anchored: size in percent of the screen.</summary>
	public float? Width { get; set; }

	/// <inheritdoc cref="Width"/>
	public float? Height { get; set; }

	public bool? Visible { get; set; }

	/// <summary>0 to 100.</summary>
	public float? Opacity { get; set; }

	/// <summary>The user can't move or resize it.</summary>
	public bool? Locked { get; set; }

	/// <summary>Mouse and keyboard go to the game.</summary>
	public bool? ClickThrough { get; set; }

	/// <summary>Only the keyboard goes to the game.</summary>
	public bool? TypeThrough { get; set; }
}

public enum WebContentWindowPlacement
{
	Free,
	Anchored,
	Fullscreen
}

public enum WebContentWindowAnchor
{
	TopLeft,
	Top,
	TopRight,
	Left,
	Center,
	Right,
	BottomLeft,
	Bottom,
	BottomRight
}

public sealed class OverlaySuggestion
{
	public required string Name { get; set; }
	public required string Url { get; set; }
	public float? Zoom { get; set; }
	public int? Framerate { get; set; }
	public bool? Muted { get; set; }
	public string? Css { get; set; }
	public string? Js { get; set; }
	public WebContentWindowOptions? Window { get; set; }
	public OverlayVisibility? Visibility { get; set; }

	/// <summary>Evaluated in order, later rules win.</summary>
	public List<OverlayVisibilityRule>? VisibilityRules { get; set; }
}

public enum OverlayVisibility
{
	Visible,
	Hidden,
	Disabled
}

public sealed class OverlayVisibilityRule
{
	public required OverlayTrigger Trigger { get; set; }
	public required OverlayAction Action { get; set; }
	public bool? Enabled { get; set; }

	/// <summary>Applies if the trigger is not the case.</summary>
	public bool? Negated { get; set; }

	/// <summary>Seconds until the rule applies.</summary>
	public int? Delay { get; set; }
}

public enum OverlayTrigger
{
	ActAvailable,
	InCombat,
	InPvp,
	InDuty,
	LoggedIn
}

public enum OverlayAction
{
	Show,
	Hide,
	Enable,
	Disable
}