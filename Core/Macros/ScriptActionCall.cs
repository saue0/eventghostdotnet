using System.Text.Json;

namespace EventGhostDotNet.Core.Macros;

/// <summary>
/// Appel d'une action de plugin demandé par un script PowerShell avec
/// <c>$eg.RunAction(plugin, action, valeur, cible)</c>.
/// </summary>
/// <remarks>
/// La valeur est transmise telle quelle pour une chaîne, sinon sérialisée en JSON : les actions
/// dont la configuration est du JSON (Requête Web, PostgreSQL) reçoivent directement ce texte.
/// </remarks>
public sealed record ScriptActionCall(string PluginId, string ActionId, string Value, string Target)
{
    public static ScriptActionCall Parse(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object ||
            !request.TryGetProperty("Name", out var pluginElement) ||
            pluginElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(pluginElement.GetString()))
            throw new InvalidOperationException(
                "Le nom du plugin est obligatoire pour appeler une action depuis PowerShell.");

        if (!request.TryGetProperty("Value", out var payload) ||
            payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(
                "L'appel d'action depuis PowerShell doit fournir un objet { ActionId, Value, Target }.");

        var actionId = payload.TryGetProperty("ActionId", out var idElement) &&
                       idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(actionId))
            throw new InvalidOperationException("L'identifiant de l'action est obligatoire.");

        var value = payload.TryGetProperty("Value", out var valueElement)
            ? ReadValue(valueElement)
            : string.Empty;
        var target = payload.TryGetProperty("Target", out var targetElement) &&
                     targetElement.ValueKind == JsonValueKind.String
            ? targetElement.GetString() ?? string.Empty
            : string.Empty;
        return new ScriptActionCall(pluginElement.GetString()!, actionId, value, target);
    }

    private static string ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.String => element.GetString() ?? string.Empty,
        _ => element.GetRawText()
    };
}
