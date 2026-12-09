using System.Text.Json;

namespace JiraAdoSync.Core;

/// <summary>Small, defensive accessors. Webhook payloads are external input, so nothing here throws on shape mismatches.</summary>
internal static class JsonHelpers
{
    public static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    public static string? GetString(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>Returns the text of a string or number property, e.g. work item ids that may arrive as numbers.</summary>
    public static string? GetScalarText(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && (value.ValueKind == JsonValueKind.Number || value.ValueKind == JsonValueKind.String))
        {
            return value.ToString();
        }

        return null;
    }

    /// <summary>Returns the value of a number property that fits an <see cref="int"/>. Any other value gives null.</summary>
    public static int? GetInt(JsonElement parent, string name)
    {
        // TryGetInt32 throws for a value that is not a number, so the kind is checked first.
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number))
        {
            return number;
        }

        return null;
    }

    /// <summary>Returns the value of a number property that fits a <see cref="long"/>. Any other value gives null.</summary>
    public static long? GetLong(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number))
        {
            return number;
        }

        return null;
    }

    /// <summary>Returns <paramref name="text"/>, or null when it is null, empty or only white space.</summary>
    public static string? NonBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
