using System.Reflection;

namespace Browsingway.Dev.Support;

/// <summary>
/// Stand-in for a Dalamud interface. Members without a handler do nothing and return a default value,
/// for interfaces that is another stand-in.
/// </summary>
public class Fake : DispatchProxy
{
	private readonly Dictionary<string, Func<MethodInfo, object?[], object?>> _handlers = [];
	private readonly Dictionary<Type, object> _defaults = [];
	private readonly Dictionary<string, Delegate?> _events = [];

	public static T Create<T>(params (string Member, Func<object?[], object?> Handler)[] handlers) where T : class
	{
		return (T)Create(typeof(T), handlers);
	}

	/// <summary>
	/// For interfaces that are only known at runtime.
	/// </summary>
	public static object Create(Type type, params (string Member, Func<object?[], object?> Handler)[] handlers)
	{
		object proxy = Create(type, typeof(Fake));
		foreach ((string member, Func<object?[], object?> handler) in handlers)
		{
			((Fake)proxy)._handlers[member] = (_, args) => handler(args);
		}

		return proxy;
	}

	/// <summary>
	/// Sets a handler that needs to know the called method, e.g. its type arguments.
	/// </summary>
	public static void SetHandler(object proxy, string member, Func<MethodInfo, object?[], object?> handler)
	{
		((Fake)proxy)._handlers[member] = handler;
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
		if (_handlers.TryGetValue(method!.Name, out Func<MethodInfo, object?[], object?>? handler))
		{
			return handler(method, args ?? []);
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
