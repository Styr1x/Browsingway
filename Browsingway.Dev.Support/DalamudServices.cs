using Dalamud.Interface.Windowing;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Browsingway.Dev.Support;

/// <summary>
/// Services that Dalamud's ImGui backend and its window system wait for. Without them they would hang.
/// They are internal and therefore created through reflection, a Dalamud update can break this.
/// </summary>
internal static class DalamudServices
{
	private const BindingFlags _anyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

	private static readonly Assembly _dalamud = typeof(WindowSystem).Assembly;
	private static bool _isProvided;

	/// <summary>
	/// Has to be called before the window system is used, more than once does nothing.
	/// </summary>
	public static void Provide()
	{
		if (_isProvided) return;
		_isProvided = true;

		// Has to be the first one, all others register themselves there
		Provide(Activator.CreateInstance(GetType("Dalamud.IoC.Internal.ServiceContainer"), true)!);
		Provide(Activator.CreateInstance(GetType("Dalamud.Console.ConsoleManager"), true)!);

		// Only asked if it is unloading before fonts are uploaded. A working one needs the game.
		object framework = RuntimeHelpers.GetUninitializedObject(GetType("Dalamud.Game.Framework"));
		FieldInfo unloading = framework.GetType().GetField("frameworkDestroy", _anyMember) ?? throw new MissingFieldException("Framework", "frameworkDestroy");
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
		GetType("Dalamud.Service`1").MakeGenericType(service.GetType()).GetMethod("Provide", _anyMember)!.Invoke(null, [service]);
	}

	private static void SetProperty(object target, string name, object value)
	{
		PropertyInfo property = target.GetType().GetProperty(name, _anyMember) ?? throw new MissingMemberException(target.GetType().Name, name);
		property.SetValue(target, value);
	}

	private static Type GetType(string name) => _dalamud.GetType(name, true)!;
}