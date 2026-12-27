using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using System.Text.RegularExpressions;

namespace Browsingway.Services;

/// <summary>
/// Makes web addresses in chat messages clickable.
/// </summary>
internal sealed partial class ChatLinkHandler : IDisposable
{
	private const uint _linkCommandId = 1;
	private const ushort _linkColor = 500; // same as Dalamud's own links

	private readonly ServiceContainer _services;
	private readonly Configuration _config;
	private readonly Action<string> _openUrl;
	private DalamudLinkPayload? _link; // null while the option is off

	// Only ASCII: ends the address before Japanese text or symbols of the game, and lookalike characters are not linked
	[GeneratedRegex("""(?<![A-Za-z0-9@./_-])(?:https?://|www\.)[A-Za-z0-9][A-Za-z0-9._~:/?#\[\]@!$&'()*+,;=%-]*""", RegexOptions.IgnoreCase)]
	private static partial Regex UrlRegex();

	public ChatLinkHandler(ServiceContainer services, Configuration config, Action<string> openUrl)
	{
		_services = services;
		_config = config;
		_openUrl = openUrl;

		ApplyConfig();
	}

	/// <summary>
	/// Only listens to the chat if the option is on. Has to be called after the settings were changed.
	/// </summary>
	public void ApplyConfig()
	{
		if (!_config.OpenLinksFromChat)
		{
			Dispose();
			return;
		}

		if (_link != null) return;

		_link = _services.Chat.AddChatLinkHandler(_linkCommandId, OnLinkClicked);

		// Comes after ChatMessage, other plugins may still filter or translate the message there
		_services.Chat.CheckMessageHandled += OnMessage;
	}

	public void Dispose()
	{
		if (_link == null) return;

		_link = null;
		_services.Chat.CheckMessageHandled -= OnMessage;
		_services.Chat.RemoveChatLinkHandler(_linkCommandId);
	}

	private void OnMessage(IHandleableChatMessage message)
	{
		if (_link != null && AddLinks(message.Message, _link) is { } linked)
		{
			message.Message = linked;
		}
	}

	private void OnLinkClicked(uint commandId, SeString text)
	{
		// Contains the clicked text, so nothing has to be remembered and old messages work after a reload, too
		(int Start, int Length, string Url)? url = FindUrls(text.TextValue).FirstOrDefault();
		if (url?.Url != null)
		{
			_openUrl(url.Value.Url);
		}
	}

	/// <summary>
	/// Turns all addresses into links. Returns null if there are none.
	/// </summary>
	internal static SeString? AddLinks(SeString message, DalamudLinkPayload link)
	{
		// Most messages, especially in the battle log, don't contain any
		if (!message.Payloads.Any(p => p is TextPayload { Text: { } text } && MayContainUrl(text)))
		{
			return null;
		}

		List<Payload> result = [];
		bool changed = false;
		bool isInsideLink = false;

		foreach (Payload payload in message.Payloads)
		{
			if (payload is not TextPayload { Text: { } text })
			{
				isInsideLink = IsLink(payload) ?? isInsideLink;
				result.Add(payload);
				continue;
			}

			// Links can't be nested, keep items, players, map markers and links of other plugins
			List<(int Start, int Length, string Url)> urls = isInsideLink ? [] : FindUrls(text);
			if (urls.Count == 0)
			{
				result.Add(payload);
				continue;
			}

			changed = true;
			int position = 0;
			foreach ((int start, int length, string _) in urls)
			{
				AddText(text[position..start]);
				result.Add(new UIForegroundPayload(_linkColor));
				result.Add(link);
				AddText(text.Substring(start, length));
				result.Add(RawPayload.LinkTerminator);
				result.Add(UIForegroundPayload.UIForegroundOff);
				position = start + length;
			}

			AddText(text[position..]);
		}

		return changed ? new SeString(result) : null;

		void AddText(string part)
		{
			if (part.Length > 0) result.Add(new TextPayload(part));
		}
	}

	/// <summary>
	/// Checks if a link starts (true) or ends (false) with this payload.
	/// </summary>
	private static bool? IsLink(Payload payload)
	{
		const byte StartByte = 0x02;
		const byte LinkMacro = 0x27;

		byte[] data = payload.Encode();
		if (data.Length < 2 || data[0] != StartByte || data[1] != LinkMacro)
		{
			return null;
		}

		return !RawPayload.LinkTerminator.Equals(payload);
	}

	private static bool MayContainUrl(string text) => text.Contains("://") || text.Contains("www.", StringComparison.OrdinalIgnoreCase);

	internal static List<(int Start, int Length, string Url)> FindUrls(string text)
	{
		List<(int, int, string)> result = [];

		foreach (Match match in UrlRegex().Matches(text))
		{
			string address = TrimEnd(match.Value);
			string url = address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + address : address;

			// "https://google.com@example.com" opens example.com, don't help anyone to hide that
			if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
			{
				result.Add((match.Index, address.Length, url));
			}
		}

		return result;
	}

	/// <summary>
	/// Removes punctuation that belongs to the sentence, like in "(see https://example.com)."
	/// </summary>
	private static string TrimEnd(string address)
	{
		while (address.Length > 0)
		{
			char last = address[^1];
			bool isPunctuation = last is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '*'
				|| (last == ')' && address.Count(c => c == ')') > address.Count(c => c == '('))
				|| (last == ']' && address.Count(c => c == ']') > address.Count(c => c == '['));
			if (!isPunctuation)
			{
				break;
			}

			address = address[..^1];
		}

		return address;
	}
}