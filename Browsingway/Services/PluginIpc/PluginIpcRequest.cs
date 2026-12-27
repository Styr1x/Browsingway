using System.Text.Json;
using System.Text.Json.Nodes;

namespace Browsingway.Services.PluginIpc;

/// <summary>
/// A request can't be fulfilled. The codes are part of the API, see IPC_API.md.
/// </summary>
internal sealed class PluginIpcException(string code, string message, string? fieldName = null) : Exception(message)
{
	public string Code => code;
	public string? FieldName => fieldName;

	public static PluginIpcException Missing(string field) => new("missing_field", $"{field} is required", field);
	public static PluginIpcException Invalid(string field, string expected) => new("invalid_value", $"{field} has to be {expected}", field);
}

/// <summary>
/// Reads the fields of a request. Fields that nobody has read are unknown and get reported to the caller.
/// Null is the same as a missing field.
/// </summary>
internal sealed class PluginIpcRequest
{
	private static readonly JsonDocumentOptions _options = new() { AllowDuplicateProperties = false };

	private readonly JsonObject _json;
	private readonly string _path;
	private readonly HashSet<string> _readFields = [];
	private readonly List<PluginIpcRequest> _children = [];

	private PluginIpcRequest(JsonObject json, string path)
	{
		_json = json;
		_path = path;
	}

	public static PluginIpcRequest Parse(string? json)
	{
		try
		{
			if (JsonNode.Parse(json ?? "", documentOptions: _options) is JsonObject value) return new PluginIpcRequest(value, "");
		}
		catch (JsonException)
		{
		}

		throw new PluginIpcException("invalid_json", "The request has to be a JSON object");
	}

	public IEnumerable<string> IgnoredFields =>
		_json.Select(p => p.Key).Where(k => !_readFields.Contains(k)).Select(GetPath).Concat(_children.SelectMany(c => c.IgnoredFields));

	public string GetPath(string field) => _path + field;

	/// <summary>
	/// Reports fields as ignored, although they are known.
	/// </summary>
	public void Ignore(params string[] fields) => _readFields.ExceptWith(fields);

	/// <summary>
	/// Checks if the field exists, even if it is null.
	/// </summary>
	public bool Contains(string field)
	{
		_readFields.Add(field);
		return _json.ContainsKey(field);
	}

	public JsonNode? GetNode(string field)
	{
		_readFields.Add(field);
		return _json[field];
	}

	public string? GetString(string field, int maxLength = 1000)
	{
		if (GetNode(field) is not { } node) return null;

		if (node is not JsonValue value || !value.TryGetValue(out string? text)) throw PluginIpcException.Invalid(GetPath(field), "a string");
		return text.Length <= maxLength ? text : throw PluginIpcException.Invalid(GetPath(field), $"at most {maxLength} characters long");
	}

	public bool? GetBool(string field)
	{
		if (GetNode(field) is not { } node) return null;

		return node is JsonValue value && value.TryGetValue(out bool result) ? result : throw PluginIpcException.Invalid(GetPath(field), "true or false");
	}

	public float? GetFloat(string field, float min, float max)
	{
		if (GetNode(field) is not { } node) return null;

		return node is JsonValue value && value.TryGetValue(out double result) && result >= min && result <= max
			? (float)result
			: throw PluginIpcException.Invalid(GetPath(field), $"a number between {min} and {max}");
	}

	public int? GetInt(string field, int min, int max)
	{
		// Some languages and serializers write 800 as 800.0
		return GetFloat(field, min, max) is not { } value ? null
			: value == (int)value ? (int)value
			: throw PluginIpcException.Invalid(GetPath(field), "a whole number");
	}

	/// <summary>
	/// Reads one of the given values.
	/// </summary>
	public T? GetChoice<T>(string field, IReadOnlyDictionary<string, T> choices) where T : struct
	{
		if (GetString(field) is not { } text) return null;

		return choices.TryGetValue(text, out T result) ? result : throw PluginIpcException.Invalid(GetPath(field), $"one of {string.Join(", ", choices.Keys)}");
	}

	public PluginIpcRequest? GetObject(string field)
	{
		if (GetNode(field) is not { } node) return null;

		return AddChild(node, field);
	}

	public IEnumerable<PluginIpcRequest> GetObjects(string field)
	{
		if (GetNode(field) is not { } node) return [];

		return node is JsonArray array
			? array.Select((item, i) => AddChild(item, $"{field}[{i}]")).ToArray()
			: throw PluginIpcException.Invalid(GetPath(field), "a list");
	}

	private PluginIpcRequest AddChild(JsonNode? node, string field)
	{
		if (node is not JsonObject json) throw PluginIpcException.Invalid(GetPath(field), "an object");

		PluginIpcRequest child = new(json, $"{GetPath(field)}.");
		_children.Add(child);
		return child;
	}
}