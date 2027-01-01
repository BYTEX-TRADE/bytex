using System.Text.Json;

namespace Bytex.Documents.Runtime;

/// <summary>Reads optional checkpoint fields without conflating absent fields with corrupt data.</summary>
internal readonly struct NodeCheckpoint
{
    private readonly JsonElement _state;

    public NodeCheckpoint(JsonElement state)
    {
        if (state.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("A node checkpoint must be an object.");
        }
        _state = state;
    }

    private static InvalidDataException Invalid(string name) =>
        new($"Invalid node checkpoint field '{name}'.");

    public bool Flag(string name) => _state.TryGetProperty(name, out var item) && item.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Invalid(name),
    };

    public bool? OptionalFlag(string name) =>
        !_state.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null ? null : Flag(name);

    public decimal? Number(string name, decimal? fallback = null)
    {
        if (!_state.TryGetProperty(name, out var item)) { return fallback; }
        if (item.ValueKind == JsonValueKind.Null) { return null; }
        return item.ValueKind == JsonValueKind.Number && item.TryGetDecimal(out var number) ? number : throw Invalid(name);
    }

    public long? Integer(string name)
    {
        if (!_state.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null) { return null; }
        return item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var number) ? number : throw Invalid(name);
    }

    public int RoundTrips()
    {
        if (!_state.TryGetProperty("roundTrips", out var item)) { return 0; }
        return item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int count) && count >= 0
            ? count : throw Invalid("roundTrips");
    }

    public string? Identifier(string name)
    {
        if (!_state.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null) { return null; }
        return item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())
            ? item.GetString() : throw Invalid(name);
    }
}
