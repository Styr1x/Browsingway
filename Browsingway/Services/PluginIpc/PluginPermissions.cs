namespace Browsingway.Services.PluginIpc;

internal enum PermissionState
{
	Undecided,
	Granted,
	Denied
}

/// <summary>
/// Another plugin that uses our IPC functions.
/// </summary>
internal sealed record CallingPlugin(string InternalName, string Name);

/// <summary>
/// Knows which plugins may show web content, and which ones wait for an answer of the user.
/// This informs the user, but is no real protection: plugins can do anything in the game anyway.
/// </summary>
internal sealed class PluginPermissions(Configuration config, Action saveConfig)
{
	private readonly Lock _lock = new();
	private readonly List<CallingPlugin> _questions = [];
	private readonly HashSet<string> _dismissed = [];

	/// <summary>A plugin got its (new) answer, or the answer was removed.</summary>
	public event Action<string>? Changed;

	/// <summary>There is a new question for the user.</summary>
	public event Action? QuestionAdded;

	/// <summary>The question the user has to answer next.</summary>
	public CallingPlugin? NextQuestion => _questions.FirstOrDefault();

	/// <summary>
	/// Can be called from any thread.
	/// </summary>
	public PermissionState Get(string internalName)
	{
		lock (_lock)
		{
			return Find(internalName)?.IsAllowed switch
			{
				true => PermissionState.Granted,
				false => PermissionState.Denied,
				null => PermissionState.Undecided
			};
		}
	}

	/// <summary>
	/// Asks the user, if there is no answer yet.
	/// </summary>
	/// <param name="isExplicit">Asks again, even if the user has closed the question before without an answer.</param>
	public void Ask(CallingPlugin plugin, bool isExplicit)
	{
		if (Get(plugin.InternalName) != PermissionState.Undecided || _questions.Any(q => q.InternalName == plugin.InternalName)
			|| (!isExplicit && _dismissed.Contains(plugin.InternalName)))
		{
			return;
		}

		_questions.Add(plugin);
		QuestionAdded?.Invoke();
	}

	/// <summary>
	/// The user doesn't want to answer now.
	/// </summary>
	public void Dismiss(CallingPlugin plugin)
	{
		_questions.Remove(plugin);
		_dismissed.Add(plugin.InternalName);
	}

	/// <summary>
	/// The plugin is gone, its question doesn't matter anymore.
	/// </summary>
	public void Withdraw(string internalName) => _questions.RemoveAll(q => q.InternalName == internalName);

	public void Set(CallingPlugin plugin, bool isAllowed)
	{
		lock (_lock)
		{
			PluginPermission? permission = Find(plugin.InternalName);
			if (permission?.IsAllowed == isAllowed) return;

			if (permission == null)
			{
				permission = new PluginPermission { InternalName = plugin.InternalName };
				config.PluginPermissions.Add(permission);
			}

			permission.Name = plugin.Name;
			permission.IsAllowed = isAllowed;
		}

		Withdraw(plugin.InternalName);
		saveConfig();
		Changed?.Invoke(plugin.InternalName);
	}

	/// <summary>
	/// Forgets the answer, the plugin has to ask again.
	/// </summary>
	public void Remove(string internalName)
	{
		lock (_lock)
		{
			if (config.PluginPermissions.RemoveAll(p => p.InternalName == internalName) == 0) return;
		}

		saveConfig();
		Changed?.Invoke(internalName);
	}

	private PluginPermission? Find(string internalName) => config.PluginPermissions.Find(p => p.InternalName == internalName);
}