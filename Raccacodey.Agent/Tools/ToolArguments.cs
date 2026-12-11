using System.Globalization;
using System.Text.Json;

namespace Raccacodey.Agent.Tools;

/// <summary>
/// Reads the arguments of a tool call. Every method returns false with an error for the model when
/// the value can't be used. An optional argument that is null counts as missing.
/// </summary>
internal static class ToolArguments
{
    /// <summary>Reads a required string.</summary>
    public static bool TryGetString(JsonElement args, string name, out string value, out string error)
    {
        value = string.Empty;
        if (!TryFind(args, name, out var property, out error)) return false;

        if (property is null)
        {
            error = $"Missing required argument '{name}'.";
            return false;
        }

        return TryReadString(property.Value, name, out value, out error);
    }

    /// <summary>Reads an optional string. A blank one counts as missing.</summary>
    public static bool TryGetString(
        JsonElement args, string name, string defaultValue, out string value, out string error)
    {
        value = defaultValue;
        if (!TryFind(args, name, out var property, out error)) return false;
        if (property is null) return true;

        if (!TryReadString(property.Value, name, out value, out error)) return false;
        if (string.IsNullOrWhiteSpace(value)) value = defaultValue;
        return true;
    }

    /// <summary>Reads an optional list of strings, which can also be a single string.</summary>
    public static bool TryGetStrings(JsonElement args, string name, out IReadOnlyList<string> value, out string error)
    {
        value = [];
        if (!TryFind(args, name, out var property, out error)) return false;
        if (property is null) return true;

        JsonElement[] items = property.Value.ValueKind == JsonValueKind.Array
            ? [.. property.Value.EnumerateArray()]
            : [property.Value];
        if (items.Any(item => item.ValueKind != JsonValueKind.String))
        {
            error = $"Argument '{name}' must be a list of strings.";
            return false;
        }

        value = [.. items.Select(item => item.GetString()!)];
        return true;
    }

    /// <summary>Reads an optional boolean, which can also be text.</summary>
    public static bool TryGetBool(JsonElement args, string name, bool defaultValue, out bool value, out string error)
    {
        value = defaultValue;
        if (!TryFind(args, name, out var property, out error)) return false;
        if (property is null) return true;

        switch (property.Value.ValueKind)
        {
            case JsonValueKind.True or JsonValueKind.False:
                value = property.Value.GetBoolean();
                return true;
            case JsonValueKind.String when bool.TryParse(property.Value.GetString(), out value):
                return true;
            default:
                error = $"Argument '{name}' must be true or false.";
                return false;
        }
    }

    /// <summary>Reads an optional whole number, which can also be text. One that is out of range is
    /// moved to <paramref name="min"/> or <paramref name="max"/>.</summary>
    public static bool TryGetInt(
        JsonElement args, string name, int defaultValue, int min, int max, out int value, out string error)
    {
        value = defaultValue;
        if (!TryFind(args, name, out var property, out error)) return false;
        if (property is null) return true;

        // Read as a double so that 200.0 works, and a number too large for an int isn't an error.
        double? number = property.Value.ValueKind switch
        {
            JsonValueKind.Number when property.Value.TryGetDouble(out var parsed) => parsed,
            JsonValueKind.String when double.TryParse(
                property.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };

        if (number is not { } whole || !double.IsInteger(whole))
        {
            error = $"Argument '{name}' must be a whole number.";
            return false;
        }

        value = (int)Math.Clamp(whole, min, max);
        return true;
    }

    /// <summary>Turns a path argument into an absolute path.</summary>
    public static bool TryResolvePath(ToolContext context, string requested, out string resolved, out string error)
    {
        resolved = string.Empty;
        error = string.Empty;
        try
        {
            resolved = ToolPaths.Resolve(context.WorkingFolder, requested);
            return true;
        }
        catch (PathTooLongException)
        {
            // The exception's message repeats the whole path.
            error = "The path is too long.";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            error = $"Invalid path '{requested}': {ex.Message}";
        }
        return false;
    }

    /// <summary>Only fails when the arguments aren't an object. <paramref name="property"/> is null
    /// when the argument is missing or null.</summary>
    private static bool TryFind(JsonElement args, string name, out JsonElement? property, out string error)
    {
        property = null;
        error = string.Empty;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Arguments must be a JSON object.";
            return false;
        }

        if (args.TryGetProperty(name, out var found) && found.ValueKind != JsonValueKind.Null) property = found;
        return true;
    }

    private static bool TryReadString(JsonElement property, string name, out string value, out string error)
    {
        value = string.Empty;
        error = string.Empty;
        if (property.ValueKind != JsonValueKind.String)
        {
            error = $"Argument '{name}' must be a string.";
            return false;
        }

        value = property.GetString()!;
        return true;
    }
}
