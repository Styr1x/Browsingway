using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using System.Collections.Concurrent;

namespace Browsingway.Dev.Support;

/// <summary>
/// The part of Dalamud the plugin uses, with a game state that can be changed by hand.
/// </summary>
internal sealed class FakeDalamud
{
	private readonly ConcurrentQueue<Action> _frameworkQueue = new();
	private readonly Dictionary<string, CommandInfo> _commands = [];
	private readonly Dictionary<uint, Action<uint, SeString>> _linkHandlers = [];
	private readonly List<IExposedPlugin> _installedPlugins = [];
	private readonly IFramework _framework;
	private int _livingTextures;
	private int _frameworkThread = Environment.CurrentManagedThreadId;

	public FakeDalamud(nint device = 0, nint windowHandle = 0)
	{
		_framework = Fake.Create<IFramework>(
			("get_IsInFrameworkUpdateThread", _ => Environment.CurrentManagedThreadId == _frameworkThread),
			("RunOnFrameworkThread", a =>
			{
				_frameworkQueue.Enqueue((Action)a[0]!);
				return Task.CompletedTask;
			}));

		IFontHandle iconFont = Fake.Create<IFontHandle>(("Push", _ => PushIconFont?.Invoke() ?? Fake.Create<IDisposable>()));
		UiBuilder = Fake.Create<IUiBuilder>(
			("get_DeviceHandle", _ => device),
			("get_WindowHandlePtr", _ => windowHandle),
			("get_IconFontHandle", _ => iconFont));

		Services = new ServiceContainer
		{
			Framework = _framework,
			PluginLog = Fake.Create<IPluginLog>(
				("Info", a => Log("INF", a)),
				("Warning", a => Log("WRN", a)),
				("Error", a => Log("ERR", a))),
			PluginInterface = Fake.Create<IDalamudPluginInterface>(
				("get_UiBuilder", _ => UiBuilder),
				("get_AssemblyLocation", _ => new FileInfo(Path.Combine(DevPaths.PluginDir, "Browsingway.dll"))),
				("get_InstalledPlugins", _ => _installedPlugins),
				("GetPluginConfigDirectory", _ => ConfigDirectory),
				("get_ConfigFile", _ => new FileInfo(Path.Combine(ConfigDirectory, "Browsingway.json"))),
				("Create", _ => Services),
				("GetPluginConfig", _ => SavedConfig),
				("SavePluginConfig", a =>
				{
					SavedConfig = (IPluginConfiguration?)a[0];
					ConfigSaved?.Invoke();
					return null;
				})),
			TextureProvider = Fake.Create<ITextureProvider>(
				("CreateFromRawAsync", a => Task.Run(() => CreateRawTexture((RawImageSpecification)a[0]!, (ReadOnlyMemory<byte>)a[1]!))),
				("GetFromFile", a =>
				{
					string path = a[0] as string ?? ((FileInfo)a[0]!).FullName;
					Lazy<IDalamudTextureWrap> texture = new(() => CreateTexture(ImageLoader?.Invoke(path)));
					return Fake.Create<ISharedImmediateTexture>(("GetWrapOrEmpty", _ => texture.Value));
				})),
			Condition = Fake.Create<ICondition>(("get_Item", a => (a[0] is ConditionFlag.InCombat && IsInCombat) || (a[0] is ConditionFlag flag && flag == DutyCondition))),
			ClientState = Fake.Create<IClientState>(("get_IsPvP", _ => IsInPvP), ("get_IsLoggedIn", _ => IsLoggedIn)),
			ObjectTable = Fake.Create<IObjectTable>(),
			Chat = Fake.Create<IChatGui>(
				("AddChatLinkHandler", a =>
				{
					_linkHandlers[(uint)a[0]!] = (Action<uint, SeString>)a[1]!;
					return new DalamudLinkPayload();
				}),
				("RemoveChatLinkHandler", a => _linkHandlers.Remove((uint)a[0]!)),
				("Print", a => Log("CHAT", [a[0]])),
				("PrintError", a => Log("CHAT ERROR", [a[0]]))),
			CommandManager = Fake.Create<ICommandManager>(
				("AddHandler", a => _commands.TryAdd((string)a[0]!, (CommandInfo)a[1]!)),
				("RemoveHandler", a => _commands.Remove((string)a[0]!)))
		};
		Ipc.Attach(Services.PluginInterface, "Browsingway", "Browsingway");
		CreatePluginInterface("IINACT", "IINACT").GetIpcProvider<bool>("IINACT.Server.Listening").RegisterFunc(() => IsActRunning);
	}

	public FakeIpc Ipc { get; } = new();

	/// <summary>
	/// Creates the interface of another plugin, it can use the IPC functions of all plugins.
	/// </summary>
	/// <param name="directory">Directory with the files of the plugin.</param>
	public IDalamudPluginInterface CreatePluginInterface(string internalName, string name, string directory = "")
	{
		IDalamudPluginInterface pluginInterface = Fake.Create<IDalamudPluginInterface>(
			("get_InternalName", _ => internalName),
			("get_UiBuilder", _ => UiBuilder),
			("get_AssemblyLocation", _ => new FileInfo(Path.Combine(directory, $"{internalName}.dll"))));
		Ipc.Attach(pluginInterface, internalName, name);
		_installedPlugins.Add(Fake.Create<IExposedPlugin>(("get_InternalName", _ => internalName)));
		return pluginInterface;
	}

	/// <summary>
	/// Tells our plugin that something happened to another plugin.
	/// </summary>
	public void ReportPluginChange(PluginListInvalidationKind kind, string internalName)
	{
		Fake.Raise(Services.PluginInterface, "ActivePluginsChanged", Fake.Create<IActivePluginsChangedEventArgs>(
			("get_Kind", _ => kind),
			("get_AffectedInternalNames", _ => new[] { internalName })));
	}

	public ServiceContainer Services { get; }
	public IUiBuilder UiBuilder { get; }

	public bool IsActRunning { get; set; }
	public bool IsInCombat { get; set; }
	public bool IsInPvP { get; set; }
	public bool IsLoggedIn { get; set; } = true;

	/// <summary>One of the conditions for duties, null outside of them.</summary>
	public ConditionFlag? DutyCondition { get; set; }

	public IPluginConfiguration? SavedConfig { get; set; }
	public event Action? ConfigSaved;
	public string ConfigDirectory { get; init; } = "";

	/// <summary>Uploads an image file and returns its handle. Without it textures stay empty.</summary>
	public Func<string, (ImTextureID Handle, Action Release)>? ImageLoader { get; init; }

	/// <summary>Uploads pixels and returns the handle. Without it textures stay empty.</summary>
	public Func<RawImageSpecification, ReadOnlyMemory<byte>, (ImTextureID Handle, Action Release)>? PixelLoader { get; init; }

	/// <summary>Makes the icon font the current ImGui font until the result is disposed.</summary>
	public Func<IDisposable>? PushIconFont { get; set; }

	/// <summary>Textures the plugin created from pixels and has not disposed yet. Shared file textures don't count.</summary>
	public int LivingTextures => _livingTextures;

	public event Action<string>? LogWritten;

	/// <summary>
	/// Runs one framework tick: everything queued from other threads, then the update event.
	/// </summary>
	public void Update()
	{
		_frameworkThread = Environment.CurrentManagedThreadId;
		while (_frameworkQueue.TryDequeue(out Action? action))
		{
			action();
		}

		Fake.Raise(_framework, "Update", _framework);
	}

	/// <summary>
	/// Runs a chat command like "/bw config".
	/// </summary>
	public bool RunCommand(string text)
	{
		string[] parts = text.Trim().Split(' ', 2);
		if (!_commands.TryGetValue(parts[0], out CommandInfo? command)) return false;

		command.Handler(parts[0], parts.Length > 1 ? parts[1] : "");
		return true;
	}

	/// <summary>
	/// Lets the plugin process a chat message and returns the result.
	/// </summary>
	public SeString ReceiveChatMessage(SeString message)
	{
		SeString result = message;
		IHandleableChatMessage chatMessage = Fake.Create<IHandleableChatMessage>(
			("get_Message", _ => result),
			("set_Message", a => result = (SeString)a[0]!));
		Fake.Raise(Services.Chat, "ChatMessage", chatMessage);
		Fake.Raise(Services.Chat, "CheckMessageHandled", chatMessage);

		// The game only stores the encoded message
		return SeString.Parse(result.Encode());
	}

	/// <summary>
	/// Gets the parts of a message that belong to links of the plugin, the way they are passed to the link handler.
	/// </summary>
	public static List<SeString> GetLinks(SeString message)
	{
		List<SeString> links = [];
		List<Payload>? current = null;
		foreach (Payload payload in message.Payloads)
		{
			if (payload is DalamudLinkPayload) current = [];
			current?.Add(payload);
			if (current != null && RawPayload.LinkTerminator.Equals(payload))
			{
				links.Add(new SeString(current));
				current = null;
			}
		}

		return links;
	}

	public void ClickLink(SeString link)
	{
		foreach ((uint id, Action<uint, SeString> handler) in _linkHandlers.ToArray())
		{
			handler(id, link);
		}
	}

	private IDalamudTextureWrap CreateRawTexture(RawImageSpecification specification, ReadOnlyMemory<byte> pixels)
	{
		Interlocked.Increment(ref _livingTextures);
		return CreateTexture(PixelLoader?.Invoke(specification, pixels), () => Interlocked.Decrement(ref _livingTextures));
	}

	private static IDalamudTextureWrap CreateTexture((ImTextureID Handle, Action Release)? texture, Action? disposing = null)
	{
		bool disposed = false;
		return Fake.Create<IDalamudTextureWrap>(
			("get_Handle", _ => texture?.Handle ?? default(ImTextureID)),
			("Dispose", _ =>
			{
				if (disposed) return null;
				disposed = true;
				disposing?.Invoke();
				texture?.Release();
				return null;
			}));
	}

	private object? Log(string level, object?[] args)
	{
		IEnumerable<object?> parts = args.SelectMany(a => a is object?[] values ? values : [a]);
		LogWritten?.Invoke($"[{level}] {string.Join(" ", parts)}");
		return null;
	}
}
