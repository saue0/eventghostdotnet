using System.IO;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Windows.Threading;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.Core.Secrets;
using EventGhostDotNet.PluginContracts;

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

    /// <summary>
    /// Exécute l'action d'un plugin depuis un script PowerShell
    /// (<c>$eg.RunAction(plugin, action, valeur, cible)</c>) et retourne son résultat.
    /// </summary>
    private async Task<object?> RunPluginActionFromScriptAsync(
        MacroExecutionContext context, JsonElement request)
    {
        var call = ScriptActionCall.Parse(request);
        var plugin = _pluginRuntime.Find(call.PluginId)
            ?? throw new InvalidOperationException($"Plugin introuvable : {call.PluginId}");
        var descriptor = plugin.Actions.FirstOrDefault(action =>
                string.Equals(action.Id, call.ActionId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Action inconnue pour le plugin {plugin.Name} : {call.ActionId}.");
        var data = new PluginActionData(descriptor.Id, call.Value, call.Target);
        if (plugin is IPluginInstanceProvider provider && provider.RequiresInstance(descriptor.Id))
        {
            var configuration = ResolveScriptInstance(plugin, provider, call.Target);
            if (!configuration.IsEnabled)
                throw new InvalidOperationException(
                    $"Le démarrage associé au plugin {plugin.Name} est désactivé.");
            data = provider.BindInstance(data, ToPluginData(configuration));
        }
        else
        {
            EnsurePluginActionEnabled(plugin, descriptor.Id);
        }

        var scope = new PluginActionScope();
        try
        {
            await plugin.ExecuteActionAsync(data,
                new PluginHost(this, context, actionScope: scope), context.CancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Le protocole du script ne transporte que certaines exceptions : un échec de plugin
            // doit remonter comme erreur PowerShell, jamais interrompre la lecture de sa sortie.
            throw new InvalidOperationException(exception.Message, exception);
        }
        finally
        {
            await scope.EndAsync();
        }
        return context.Result;
    }

    /// <summary>
    /// Retrouve la configuration de démarrage visée par un appel <c>$eg.RunAction</c> : son nom
    /// (quatrième argument), ou l'unique démarrage du plugin quand il n'en existe qu'un.
    /// </summary>
    private PluginStartupConfiguration ResolveScriptInstance(
        IPlugin plugin, IPluginInstanceProvider provider, string target)
    {
        var candidates = PluginStartups
            .Where(configuration =>
                string.Equals(configuration.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase) &&
                provider.IsInstanceConfiguration(configuration.ConfigurationId) &&
                !string.IsNullOrEmpty(configuration.InstanceId))
            .ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"Aucun démarrage n'est configuré pour le plugin {plugin.Name} : " +
                "ajoutez-le dans la section « Démarrage ».");
        if (string.IsNullOrWhiteSpace(target))
        {
            return candidates.Length == 1
                ? candidates[0]
                : throw new InvalidOperationException(
                    $"Plusieurs démarrages sont configurés pour le plugin {plugin.Name} " +
                    $"({string.Join(", ", candidates.Select(NamedInstance(provider)))}) : " +
                    "précisez lequel en quatrième argument.");
        }

        return candidates.FirstOrDefault(configuration =>
                   string.Equals(provider.GetInstanceName(ToPluginData(configuration)), target,
                       StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(configuration.InstanceId, target, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"Démarrage « {target} » introuvable pour le plugin {plugin.Name}. Disponibles : " +
                   $"{string.Join(", ", candidates.Select(NamedInstance(provider)))}.");
    }

    private Func<PluginStartupConfiguration, string> NamedInstance(IPluginInstanceProvider provider) =>
        configuration => provider.GetInstanceName(ToPluginData(configuration));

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

        if (operation == "Action")
            return await RunPluginActionFromScriptAsync(context, request);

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
