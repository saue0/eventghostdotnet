using System.Globalization;
using System.Text.Json;

namespace EventGhostDotNet.Core.Macros;

/// <summary>
/// Convertit le résultat d'une action en texte comparable par l'action <c>If</c>.
/// </summary>
public static class MacroValueFormatter
{
    public static string? Format(object? result) => result switch
    {
        null => null,
        string value => value,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement element => element.GetRawText(),
        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
        _ => result.ToString()
    };

    public static string? FormatPath(object? result, string path)
    {
        if (result is not JsonElement element)
            return null;

        var current = element;
        var position = 0;
        while (position < path.Length)
        {
            if (path[position] == '.')
            {
                position++;
                continue;
            }

            if (path[position] == '[')
            {
                var end = path.IndexOf(']', position + 1);
                if (end < 0 ||
                    !int.TryParse(path.AsSpan(position + 1, end - position - 1),
                        NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                    current.ValueKind != JsonValueKind.Array ||
                    index < 0 ||
                    index >= current.GetArrayLength())
                    return null;

                current = current[index];
                position = end + 1;
                continue;
            }

            var endOfProperty = path.IndexOfAny(['.', '['], position);
            if (endOfProperty < 0)
                endOfProperty = path.Length;
            if (endOfProperty == position || current.ValueKind != JsonValueKind.Object)
                return null;

            var propertyName = path[position..endOfProperty];
            if (!current.TryGetProperty(propertyName, out var property))
            {
                var match = current.EnumerateObject()
                    .FirstOrDefault(item => string.Equals(
                        item.Name, propertyName, StringComparison.OrdinalIgnoreCase));
                if (match.Value.ValueKind == JsonValueKind.Undefined)
                    return null;
                property = match.Value;
            }

            current = property;
            position = endOfProperty;
        }

        return Format(current);
    }

    public static string? FormatVariablePath(
        IReadOnlyDictionary<string, JsonElement> variables, string path)
    {
        if (variables.TryGetValue(path, out var value))
            return Format(value) ?? string.Empty;

        for (var separator = path.LastIndexOf('.');
             separator > 0;
             separator = path.LastIndexOf('.', separator - 1))
        {
            if (variables.TryGetValue(path[..separator], out value))
                return FormatPath(value, path[(separator + 1)..]) ?? string.Empty;
        }

        return null;
    }
}
