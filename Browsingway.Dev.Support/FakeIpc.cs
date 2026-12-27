using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using System.Collections.Concurrent;
using System.Reflection;

namespace Browsingway.Dev.Support;

/// <summary>
/// Stand-in for the IPC functions of Dalamud. Connects all plugin interfaces that use the same object.
/// </summary>
internal sealed class FakeIpc
{
	private sealed class Channel
	{
		public Delegate? Func;
		public Delegate? Subscriptions;
		public readonly List<string> Subscribers = [];
		public readonly ThreadLocal<IpcContext?> Context = new();
	}

	private readonly ConcurrentDictionary<string, Channel> _channels = new();

	/// <summary>
	/// Adds the IPC functions to the plugin interface of a plugin.
	/// </summary>
	public void Attach(IDalamudPluginInterface pluginInterface, string internalName, string name)
	{
		IExposedPlugin plugin = Fake.Create<IExposedPlugin>(("get_InternalName", _ => internalName), ("get_Name", _ => name));
		Fake.SetHandler(pluginInterface, "GetIpcProvider", (method, args) => CreateGate(method, (string)args[0]!, plugin));
		Fake.SetHandler(pluginInterface, "GetIpcSubscriber", (method, args) => CreateGate(method, (string)args[0]!, plugin));
	}

	public bool HasFunction(string name) => _channels.TryGetValue(name, out Channel? channel) && channel.Func != null;

	/// <summary>
	/// Channels a plugin still listens to.
	/// </summary>
	public string[] GetSubscribedChannels(string internalName) =>
		_channels.Where(c => c.Value.Subscribers.Contains(internalName)).Select(c => c.Key).ToArray();

	private object CreateGate(MethodInfo method, string name, IExposedPlugin plugin)
	{
		Channel channel = _channels.GetOrAdd(name, _ => new Channel());
		return Fake.Create(method.ReturnType,
			("RegisterFunc", a => channel.Func = (Delegate)a[0]!),
			("UnregisterFunc", _ => channel.Func = null),
			("GetContext", _ => channel.Context.Value),
			("SendMessage", a => channel.Subscriptions?.DynamicInvoke(a)),
			("Subscribe", a =>
			{
				channel.Subscribers.Add(plugin.InternalName);
				return channel.Subscriptions = Delegate.Combine(channel.Subscriptions, (Delegate)a[0]!);
			}),
			("Unsubscribe", a =>
			{
				channel.Subscribers.Remove(plugin.InternalName);
				return channel.Subscriptions = Delegate.Remove(channel.Subscriptions, (Delegate)a[0]!);
			}),
			("InvokeFunc", a =>
			{
				if (channel.Func == null) throw new IpcNotReadyError(name);

				channel.Context.Value = new IpcContext { SourcePlugin = plugin };
				try
				{
					return channel.Func.DynamicInvoke(a);
				}
				finally
				{
					channel.Context.Value = null;
				}
			}));
	}
}