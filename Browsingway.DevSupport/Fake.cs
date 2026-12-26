using System.Reflection;

namespace Browsingway.DevSupport;

/// <summary>
/// Stand-in for a Dalamud interface. Members without a handler do nothing and return a default value,
/// for interfaces that is another stand-in.
/// </summary>
public class Fake : DispatchProxy
{
	private readonly Dictionary<string, Func<object?[], object?>> _handlers = [];
	private readonly Dictionary<Type, object> _defaults = [];
	private readonly Dictionary<string, Delegate?> _events = [];

	public static T Create<T>(params (string Member, Func<object?[], object?> Handler)[] handlers) where T : class
	{
		T proxy = Create<T, Fake>();
		foreach ((string member, Func<object?[], object?> handler) in handlers)
		{
			((Fake)(object)proxy)._handlers[member] = handler;
		}

		return proxy;
	}

	/// <summary>
	/// Raises an event of a stand-in.
	/// </summary>
	public static void Raise(object proxy, string eventName, params object?[] args)
	{
		((Fake)proxy)._events.GetValueOrDefault(eventName)?.DynamicInvoke(args);
	}

	protected override object? Invoke(MethodInfo? method, object?[]? args)
	{
		if (_handlers.TryGetValue(method!.Name, out Func<object?[], object?>? handler))
		{
			return handler(args ?? []);
		}

		if (method.IsSpecialName && args is [Delegate callback])
		{
			if (method.Name.StartsWith("add_"))
			{
				string name = method.Name["add_".Length..];
				_events[name] = Delegate.Combine(_events.GetValueOrDefault(name), callback);
				return null;
			}

			if (method.Name.StartsWith("remove_"))
			{
				string name = method.Name["remove_".Length..];
				_events[name] = Delegate.Remove(_events.GetValueOrDefault(name), callback);
				return null;
			}
		}

		Type type = method.ReturnType;
		if (type == typeof(void)) return null;
		if (type.IsValueType) return Activator.CreateInstance(type);
		if (!type.IsInterface) return null;

		if (!_defaults.TryGetValue(type, out object? value))
		{
			_defaults[type] = value = Create(type, typeof(Fake));
		}

		return value;
	}
}
