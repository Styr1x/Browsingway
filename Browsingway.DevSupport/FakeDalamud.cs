using Browsingway.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using System.Collections.Concurrent;

namespace Browsingway.DevSupport;

/// <summary>
/// The part of Dalamud the plugin uses, with a game state that can be changed by hand.
/// </summary>
internal sealed class FakeDalamud
{
	private readonly ConcurrentQueue<Action> _frameworkQueue = new();
	private readonly Dictionary<string, CommandInfo> _commands = [];
	private readonly IFramework _framework;
	private int _livingTextures;

	public FakeDalamud(nint device = 0, nint windowHandle = 0)
	{
		_framework = Fake.Create<IFramework>(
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

		ICallGateSubscriber<bool> actListening = Fake.Create<ICallGateSubscriber<bool>>(("InvokeFunc", _ => IsActRunning));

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
				("GetPluginConfigDirectory", _ => ConfigDirectory),
				("Create", _ => Services),
				("GetIpcSubscriber", _ => actListening),
				("GetPluginConfig", _ => SavedConfig),
				("SavePluginConfig", a =>
				{
					SavedConfig = (IPluginConfiguration?)a[0];
					ConfigSaved?.Invoke();
					return null;
				})),
			TextureProvider = Fake.Create<ITextureProvider>(
				("CreateFromImageAsync", a => Task.Run(() => CreateCountedTexture((ReadOnlyMemory<byte>)a[0]!))),
				("GetFromFile", a =>
				{
					string path = a[0] as string ?? ((FileInfo)a[0]!).FullName;
					Lazy<IDalamudTextureWrap> texture = new(() => CreateTexture(File.ReadAllBytes(path)));
					return Fake.Create<ISharedImmediateTexture>(("GetWrapOrEmpty", _ => texture.Value));
				})),
			Condition = Fake.Create<ICondition>(("get_Item", a => a[0] is ConditionFlag.InCombat && IsInCombat)),
			ClientState = Fake.Create<IClientState>(("get_IsPvP", _ => IsInPvP)),
			ObjectTable = Fake.Create<IObjectTable>(),
			Chat = Fake.Create<IChatGui>(
				("Print", a => Log("CHAT", [a[0]])),
				("PrintError", a => Log("CHAT ERROR", [a[0]]))),
			CommandManager = Fake.Create<ICommandManager>(
				("AddHandler", a => _commands.TryAdd((string)a[0]!, (CommandInfo)a[1]!)),
				("RemoveHandler", a => _commands.Remove((string)a[0]!)))
		};
	}

	public ServiceContainer Services { get; }
	public IUiBuilder UiBuilder { get; }

	public bool IsActRunning { get; set; }
	public bool IsInCombat { get; set; }
	public bool IsInPvP { get; set; }

	public IPluginConfiguration? SavedConfig { get; set; }
	public event Action? ConfigSaved;
	public string ConfigDirectory { get; init; } = "";

	/// <summary>Uploads an image and returns its handle. Without it textures stay empty.</summary>
	public Func<ReadOnlyMemory<byte>, (ImTextureID Handle, Action Release)>? TextureLoader { get; init; }

	/// <summary>Makes the icon font the current ImGui font until the result is disposed.</summary>
	public Func<IDisposable>? PushIconFont { get; set; }

	/// <summary>Textures the plugin created from image data and has not disposed yet. Shared file textures don't count.</summary>
	public int LivingTextures => _livingTextures;

	public event Action<string>? LogWritten;

	/// <summary>
	/// Runs one framework tick: everything queued from other threads, then the update event.
	/// </summary>
	public void Update()
	{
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

	private IDalamudTextureWrap CreateCountedTexture(ReadOnlyMemory<byte> image)
	{
		Interlocked.Increment(ref _livingTextures);
		return CreateTexture(image, () => Interlocked.Decrement(ref _livingTextures));
	}

	private IDalamudTextureWrap CreateTexture(ReadOnlyMemory<byte> image, Action? disposing = null)
	{
		(ImTextureID handle, Action release) = TextureLoader?.Invoke(image) ?? (default, () => { });
		bool disposed = false;
		return Fake.Create<IDalamudTextureWrap>(
			("get_Handle", _ => handle),
			("Dispose", _ =>
			{
				if (disposed) return null;
				disposed = true;
				disposing?.Invoke();
				release();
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
