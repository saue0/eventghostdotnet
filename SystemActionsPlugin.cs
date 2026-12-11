using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet;

internal sealed class SystemActionsPlugin : IPlugin
{
    public string Id => "System";
    public string Name => "Système";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new("SetApplicationBadge", "Système — définir la pastille"),
        new("Notify", "Système — afficher une notification"),
        new("Log", "Système — journaliser"),
        new("RaiseEvent", "Système — déclencher un événement"),
        new("ShowMessage", "Système — afficher un message"),
        new("Beep", "Système — émettre un signal sonore"),
        new("OpenUrl", "Système — ouvrir une URL"),
        new("AskYesNo", "Système — question Oui/Non")
    ];

    public PluginActionData? ConfigureAction(
        string actionId, PluginActionData? existing, IPluginHost host) =>
        throw new NotSupportedException(
            "L'action système est configurée depuis le type d'action « Définir la pastille de l'application ».");

    public string DescribeAction(PluginActionData action) => action.ActionId switch
    {
        "SetApplicationBadge" => $"Définir la pastille : {action.Value}",
        "Notify" => $"Afficher une notification : {action.Value}",
        "Log" => $"Journaliser : {action.Value}",
        "RaiseEvent" => $"Déclencher : {action.Target}",
        "ShowMessage" => $"Afficher un message : {action.Value}",
        "Beep" => "Émettre un signal sonore",
        "OpenUrl" => $"Ouvrir l'URL : {action.Value}",
        "AskYesNo" => $"Question Oui/Non : {action.Value}",
        _ => $"{Name} — {action.ActionId}"
    };

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action.ActionId)
        {
            case "SetApplicationBadge":
                ExecuteBadge(action, host);
                break;
            case "Notify":
                ExecuteNotification(action, host);
                break;
            case "Log":
                ExecuteLog(action, host);
                break;
            case "RaiseEvent":
                var detail = string.IsNullOrWhiteSpace(action.Value)
                    ? string.Empty : $" — {action.Value}";
                host.Log($"Événement déclenché : {action.Target}{detail}");
                host.RaiseEvent(action.Target, string.IsNullOrEmpty(action.Value) ? null : action.Value);
                host.Result = string.IsNullOrEmpty(action.Value) ? null : action.Value;
                break;
            case "ShowMessage":
                await ExecuteMessageAsync(action, host, cancellationToken);
                break;
            case "Beep":
                GetSystemService(host).Beep();
                break;
            case "OpenUrl":
                GetSystemService(host).OpenUrl(ParseUri(action.Value));
                host.Result = action.Value;
                break;
            case "AskYesNo":
                ExecuteQuestion(action, host);
                break;
            default:
                throw new InvalidOperationException($"Action système inconnue : {action.ActionId}.");
        }
    }

    private static void ExecuteBadge(PluginActionData action, IPluginHost host)
    {
        if (host.ApplicationBadges is null)
            throw new NotSupportedException("Les pastilles d'application ne sont pas disponibles sur cet hôte.");
        using var document = JsonDocument.Parse(action.Value);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(
                "L'action SetApplicationBadge attend un objet { Mode, Color, Count }.");

        var mode = ApplicationBadgeMode.Dot;
        if (root.TryGetProperty("Mode", out var modeElement) &&
            (modeElement.ValueKind != JsonValueKind.String ||
             !Enum.TryParse(modeElement.GetString(), true, out mode) ||
             !Enum.IsDefined(mode)))
            throw new InvalidOperationException("Le mode de pastille doit être Dot, Count ou Clear.");

        var color = ApplicationBadgeColor.Red;
        if (root.TryGetProperty("Color", out var colorElement) &&
            (colorElement.ValueKind != JsonValueKind.String ||
             !Enum.TryParse(colorElement.GetString(), true, out color) ||
             !Enum.IsDefined(color)))
            throw new InvalidOperationException(
                "La couleur de pastille doit être Red, Orange, Yellow, Green, Blue, Purple ou Gray.");

        int? count = null;
        if (root.TryGetProperty("Count", out var countElement) &&
            countElement.ValueKind != JsonValueKind.Null)
        {
            if (countElement.ValueKind != JsonValueKind.Number ||
                !countElement.TryGetInt32(out var parsedCount) || parsedCount < 0)
                throw new InvalidOperationException(
                    "Le compteur de la pastille doit être un entier positif ou nul.");
            count = parsedCount;
        }

        if (mode == ApplicationBadgeMode.Count && count is null)
            throw new InvalidOperationException("Le mode Count exige un compteur.");
        if (mode == ApplicationBadgeMode.Count && count == 0)
        {
            mode = ApplicationBadgeMode.Clear;
            count = null;
        }

        host.ApplicationBadges.Set(mode, count, color);
        host.Log(mode switch
        {
            ApplicationBadgeMode.Clear => "Pastille de l'application masquée.",
            ApplicationBadgeMode.Dot => "Pastille simple affichée sur l'icône de l'application.",
            ApplicationBadgeMode.Count => $"Compteur {count} affiché sur l'icône de l'application.",
            _ => throw new InvalidOperationException($"Mode de pastille invalide : {mode}.")
        });
        host.Result = mode switch
        {
            ApplicationBadgeMode.Clear => "Masquée",
            ApplicationBadgeMode.Dot => "Pastille",
            ApplicationBadgeMode.Count => count,
            _ => throw new InvalidOperationException($"Mode de pastille invalide : {mode}.")
        };
    }

    private static void ExecuteNotification(PluginActionData action, IPluginHost host)
    {
        using var document = JsonDocument.Parse(action.Value);
        var root = document.RootElement;
        var title = RequiredString(root, "Title");
        var message = RequiredString(root, "Message");
        var key = string.IsNullOrWhiteSpace(action.Target) ? null : action.Target;
        if (root.TryGetProperty("Key", out var keyElement) &&
            keyElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(keyElement.GetString()))
            key = keyElement.GetString();
        GetSystemService(host).ShowNotification(title, message, key);
        host.Result = message;
    }

    private static void ExecuteLog(PluginActionData action, IPluginHost host)
    {
        using var document = JsonDocument.Parse(action.Value);
        var root = document.RootElement;
        var message = RequiredString(root, "Message");
        var level = LogLevel.Information;
        if (root.TryGetProperty("Level", out var levelElement) &&
            levelElement.ValueKind == JsonValueKind.String &&
            Enum.TryParse(levelElement.GetString(), true, out LogLevel parsed) &&
            Enum.IsDefined(parsed))
            level = parsed;
        host.Log(message, level);
        host.Result = message;
    }

    private static async Task ExecuteMessageAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(action.Value);
        var message = RequiredString(document.RootElement, "Message");
        var title = RequiredString(document.RootElement, "Title");
        await GetSystemService(host).ShowMessageAsync(title, message, cancellationToken);
        host.Log($"Message affiché ({message.Length} caractère(s)).");
        host.Result = message;
    }

    private static void ExecuteQuestion(PluginActionData action, IPluginHost host)
    {
        using var document = JsonDocument.Parse(action.Value);
        var message = RequiredString(document.RootElement, "Message");
        var title = RequiredString(document.RootElement, "Title");
        host.Result = GetSystemService(host).AskYesNo(title, message) ? "Oui" : "Non";
    }

    private static Uri ParseUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https"
            ? uri
            : throw new InvalidOperationException($"URL non autorisée : {value}");

    private static string RequiredString(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var value) ||
            value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { } text)
            throw new InvalidOperationException($"La propriété {property} doit être une chaîne.");
        return text;
    }

    private static ISystemActionService GetSystemService(IPluginHost host) =>
        host.SystemActions ??
        throw new NotSupportedException("Les actions système ne sont pas disponibles sur cet hôte.");

    public Task ResetAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
