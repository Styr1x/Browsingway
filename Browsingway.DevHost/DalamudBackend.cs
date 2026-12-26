using Dalamud.Interface.Windowing;
using System.Reflection;
using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Browsingway.DevHost;

/// <summary>
/// Dalamud's own ImGui backend, so drawing and input behave like in the game.
/// It is internal and therefore used through reflection. A Dalamud update can break this, everything that depends on
/// its internals is in this class.
/// </summary>
internal sealed unsafe class DalamudBackend : IDisposable
{
	private const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

	private static readonly Assembly Dalamud = typeof(WindowSystem).Assembly;

	private readonly object _backend;
	private readonly Action _render;
	private readonly Action _rebuildFonts;
	private readonly Action _preResize;
	private readonly Action<int, int> _postResize;
	private readonly Func<HWND, uint, WPARAM, LPARAM, nint?> _processWndProc;

	public DalamudBackend(IDXGISwapChain* swapChain, Action buildUi)
	{
		ProvideServices();

		Type type = GetType("Dalamud.Interface.ImGuiBackend.Dx11Win32Backend");
		ConstructorInfo constructor = type.GetConstructor(AnyMember, [typeof(IDXGISwapChain*)]) ?? throw new MissingMethodException(type.Name, ".ctor");
		_backend = constructor.Invoke([Pointer.Box(swapChain, typeof(IDXGISwapChain*))]);
		_render = CreateDelegate<Action>("Render");
		_rebuildFonts = CreateDelegate<Action>("InvalidateFonts");
		_preResize = CreateDelegate<Action>("OnPreResize");
		_postResize = CreateDelegate<Action<int, int>>("OnPostResize");
		_processWndProc = CreateDelegate<Func<HWND, uint, WPARAM, LPARAM, nint?>>("ProcessWndProcW");

		EventInfo buildUiEvent = type.GetEvent("BuildUi", AnyMember)!;
		buildUiEvent.AddEventHandler(_backend, Delegate.CreateDelegate(buildUiEvent.EventHandlerType!, buildUi.Target, buildUi.Method));
	}

	/// <summary>File for window positions.</summary>
	public string IniPath
	{
		init => SetProperty(_backend, "IniPath", value);
	}

	public void Render() => _render();

	/// <summary>Has to be called after changes to the ImGui fonts.</summary>
	public void RebuildFonts() => _rebuildFonts();

	public void Resize(int width, int height, Action resizeSwapChain)
	{
		_preResize();
		resizeSwapChain();
		_postResize(width, height);
	}

	/// <returns>The result if the message must not be processed any further.</returns>
	public nint? ProcessWndProc(nint window, uint message, nint wParam, nint lParam) => _processWndProc((HWND)window, message, (WPARAM)wParam, (LPARAM)lParam);

	public void Dispose() => ((IDisposable)_backend).Dispose();

	/// <summary>
	/// Services the backend and the window system wait for. Without them they would hang.
	/// </summary>
	private static void ProvideServices()
	{
		// Has to be the first one, all others register themselves there
		Provide(Activator.CreateInstance(GetType("Dalamud.IoC.Internal.ServiceContainer"), true)!);
		Provide(Activator.CreateInstance(GetType("Dalamud.Console.ConsoleManager"), true)!);

		// Only asked if it is unloading before fonts are uploaded. A working one needs the game.
		object framework = RuntimeHelpers.GetUninitializedObject(GetType("Dalamud.Game.Framework"));
		FieldInfo unloading = framework.GetType().GetField("frameworkDestroy", AnyMember) ?? throw new MissingFieldException("Framework", "frameworkDestroy");
		unloading.SetValue(framework, new CancellationTokenSource());
		Provide(framework);

		// Fading, sounds and closing with ESC need parts of the real game
		object config = Activator.CreateInstance(GetType("Dalamud.Configuration.Internal.DalamudConfiguration"), true)!;
		SetProperty(config, "ReduceMotions", true);
		SetProperty(config, "EnablePluginUISoundEffects", false);
		SetProperty(config, "EnablePluginUiAdditionalOptions", false);
		SetProperty(config, "IsFocusManagementEnabled", false);
		Provide(config);
	}

	private static void Provide(object service)
	{
		GetType("Dalamud.Service`1").MakeGenericType(service.GetType()).GetMethod("Provide", AnyMember)!.Invoke(null, [service]);
	}

	private static void SetProperty(object target, string name, object value)
	{
		PropertyInfo property = target.GetType().GetProperty(name, AnyMember) ?? throw new MissingMemberException(target.GetType().Name, name);
		property.SetValue(target, value);
	}

	private static Type GetType(string name) => Dalamud.GetType(name, true)!;

	private T CreateDelegate<T>(string method) where T : Delegate
		=> _backend.GetType().GetMethod(method, AnyMember)?.CreateDelegate<T>(_backend) ?? throw new MissingMethodException(_backend.GetType().Name, method);
}
