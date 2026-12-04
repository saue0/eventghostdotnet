using System.IO;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Windows.Threading;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.Core.Secrets;

namespace EventGhostDotNet;

public partial class MainWindow
{
    private readonly Dictionary<string, JsonElement> _scriptVariables = new(StringComparer.Ordinal);
    private readonly object _scriptVariablesLock = new();
    private readonly SecretVault _secretVault = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EventGhostDotNet", "secrets", "vault"));
    private static readonly JsonSerializerOptions ScriptVariableDumpOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Développe les jetons <c>{{$eg.…}}</c> d'un texte d'action.</summary>
    private string ExpandActionTemplate(string template, object? previousResult, TriggerEvent? triggerEvent,
        bool allowSecrets = false) =>
        MacroTemplate.Expand(template, path => ResolveActionTemplateValue(path, previousResult, triggerEvent, allowSecrets));

    private string? ResolveActionTemplateValue(
        string path, object? previousResult, TriggerEvent? triggerEvent, bool allowSecrets = false)
    {
        var separator = path.IndexOf('.');
        var root = separator < 0 ? path : path[..separator];
        var remainder = separator < 0 ? string.Empty : path[(separator + 1)..];

        if (string.Equals(root, "secret", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowSecrets)
                throw new InvalidOperationException("Les secrets ne peuvent être utilisés que dans les en-têtes de requêtes Web.");
            return _secretVault.Get(remainder);
        }

        if (string.Equals(root, "result", StringComparison.OrdinalIgnoreCase))
            return remainder.Length == 0
                ? MacroValueFormatter.Format(previousResult) ?? string.Empty
                : MacroValueFormatter.FormatPath(previousResult, remainder) ?? string.Empty;

        if (string.Equals(root, "event", StringComparison.OrdinalIgnoreCase))
        {
            if (remainder.Length == 0)
                return triggerEvent is null ? string.Empty : JsonSerializer.Serialize(triggerEvent);
            if (string.Equals(remainder, "name", StringComparison.OrdinalIgnoreCase))
                return triggerEvent?.Name ?? string.Empty;
            if (string.Equals(remainder, "payload", StringComparison.OrdinalIgnoreCase))
                return triggerEvent?.Payload ?? string.Empty;
            if (string.Equals(remainder, "sourceid", StringComparison.OrdinalIgnoreCase))
                return triggerEvent?.SourceId ?? string.Empty;
            return null;
        }

        if (string.Equals(root, "variable", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(root, "variables", StringComparison.OrdinalIgnoreCase))
        {
            if (remainder.Length == 0)
                return null;
            lock (_scriptVariablesLock)
                return MacroValueFormatter.FormatVariablePath(_scriptVariables, remainder) ?? string.Empty;
        }

        return null;
    }

    private async Task<object?> ExecuteScriptRequestAsync(MacroExecutionContext context, JsonElement request)
    {
        var operation = request.GetProperty("Operation").GetString();
        var name = request.GetProperty("Name").GetString();
        if (string.IsNullOrWhiteSpace(operation) || string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Le nom de l'opération et celui de la variable ou notification sont obligatoires.");

        if (operation == "Notify")
        {
            var message = request.GetProperty("Value").GetString();
            if (string.IsNullOrWhiteSpace(message))
                throw new InvalidOperationException("Le texte de la notification est obligatoire.");

            string? key = null;
            if (request.TryGetProperty("Key", out var keyElement) && keyElement.ValueKind != JsonValueKind.Null)
            {
                if (keyElement.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(key = keyElement.GetString()))
                    throw new InvalidOperationException("La clé de notification doit être une chaîne non vide.");
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (System.Windows.Application.Current is not App app)
                    throw new InvalidOperationException("L'application de notification n'est pas disponible.");
                app.ShowNotification(name, message, key);
            }, DispatcherPriority.Normal, context.CancellationToken);
            return null;
        }

        if (operation == "GetSecret")
            return _secretVault.Get(name);

        lock (_scriptVariablesLock)
        {
            switch (operation)
            {
                case "Dump":
                    return JsonSerializer.Serialize(_scriptVariables, ScriptVariableDumpOptions);
                case "Get":
                    return _scriptVariables.TryGetValue(name, out var value) ? value : null;
                case "Has":
                    return _scriptVariables.ContainsKey(name);
                case "Set":
                    _scriptVariables[name] = request.GetProperty("Value").Clone();
                    return null;
                case "Exchange":
                    var previous = _scriptVariables.TryGetValue(name, out var existing) ? existing : (JsonElement?)null;
                    _scriptVariables[name] = request.GetProperty("Value").Clone();
                    return previous;
                case "Remove":
                    return _scriptVariables.Remove(name);
                default:
                    throw new InvalidOperationException($"Opération de variable inconnue : {operation}");
            }
        }
    }
}
