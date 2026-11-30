using System.ComponentModel;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Logitech;

public sealed class LogitechModule : IPlugin, IPluginInstanceProvider
{
    private sealed record Instance(LogitechUnifyClient Client, string Prefix);
    private sealed record Target(string Path, string Prefix)
    {
        public string Label => $"{Prefix} — {Path}";
    }

    private readonly Dictionary<string, Instance> _clients = new(StringComparer.OrdinalIgnoreCase);
    public string Id => "Logitech";
    public string Name => "Logitech";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new("LogitechChangeHost", "Logitech — changer d'hôte"),
        new("LogitechSendRaw", "Logitech — envoyer un rapport brut")
    ];

    public bool HasStartupConfiguration => true;

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new("LogitechStart", Guid.NewGuid().ToString(), string.Empty, string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        var existingAction = existing is null
            ? null
            : new PluginActionData(existing.ConfigurationId, existing.Value, existing.Target);
        var configured = ConfigureStart(existingAction, host);
        return configured is null
            ? null
            : new PluginStartupData("LogitechStart", existing?.InstanceId ?? Guid.NewGuid().ToString(),
                configured.Value, configured.Target);
    }

    public string DescribeStartup(PluginStartupData configuration) =>
        string.IsNullOrWhiteSpace(configuration.Value)
            ? "Logitech — démarrage"
            : $"Logitech — {configuration.Value}";

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (configuration.ConfigurationId != "LogitechStart")
            throw new InvalidOperationException($"Configuration de démarrage Logitech inconnue : {configuration.ConfigurationId}");
        StartListening(configuration.Value, configuration.Target, host);
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host)
    {
        if (actionId is not ("LogitechChangeHost" or "LogitechSendRaw"))
            throw new InvalidOperationException($"Action Logitech inconnue : {actionId}");

        var target = SelectTarget(existing, host);
        if (target is null)
            return null;
        return ConfigureCommand(actionId, existing, target, host);
    }

    public bool IsInstanceConfiguration(string actionId) => actionId == "LogitechStart";

    public bool RequiresInstance(string actionId) => actionId is "LogitechChangeHost" or "LogitechSendRaw";

    public string GetInstanceName(PluginActionData configuration) => configuration.Value;

    public bool MatchesInstance(PluginActionData action, PluginActionData configuration) =>
        string.IsNullOrWhiteSpace(action.Target) ||
        string.Equals(action.Target, configuration.Target, StringComparison.OrdinalIgnoreCase);

    public PluginActionData BindInstance(PluginActionData action, PluginActionData configuration) =>
        action with { Target = configuration.Target };

    public PluginActionData? ConfigureInstanceAction(
        string actionId, PluginActionData? existing, PluginActionData configuration, IPluginHost host)
    {
        if (!RequiresInstance(actionId))
            throw new InvalidOperationException($"Action Logitech inconnue : {actionId}");
        return ConfigureCommand(actionId, existing, configuration.Target, host);
    }

    private static PluginActionData? ConfigureCommand(
        string actionId, PluginActionData? existing, string target, IPluginHost host)
    {
        var hostAction = actionId == "LogitechChangeHost";
        var dialog = new UiDialog(
            hostAction ? "Logitech — changer d'hôte" : "Logitech — commande HID",
            [
                new UiField("Value",
                    hostAction
                        ? "Octets de l'hôte en hexadécimal :"
                        : "Rapport HID en hexadécimal (max. 20 octets) :",
                    UiFieldKind.Text, existing?.Value ?? (hostAction ? "01" : "11 01 00 0D"))
            ],
            "Continuer",
            result =>
            {
                var compact = new string((result.Get("Value") ?? string.Empty)
                    .Where(character => !char.IsWhiteSpace(character)).ToArray());
                var maxLength = hostAction ? 32 : 40;
                if (compact.Length == 0 || compact.Length > maxLength || compact.Length % 2 != 0 ||
                    compact.Any(character => !Uri.IsHexDigit(character)))
                    return hostAction
                        ? "L'hôte doit contenir de 1 à 16 octets hexadécimaux."
                        : "Le rapport doit contenir de 1 à 20 octets hexadécimaux.";
                return null;
            });

        var values = host.UserInterface.ShowDialog(dialog);
        return values is null ? null : new PluginActionData(actionId, values.Get("Value") ?? string.Empty, target);
    }

    public string DescribeAction(PluginActionData action) => action.ActionId switch
    {
        "LogitechChangeHost" => $"Logitech — changer d'hôte : {action.Value}",
        "LogitechSendRaw" => $"Logitech — envoyer HID : {action.Value}",
        _ => throw new InvalidOperationException($"Action Logitech inconnue : {action.ActionId}")
    };

    public async Task ExecuteActionAsync(PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action.ActionId)
        {
            case "LogitechChangeHost":
                await GetClient(action.Target).ChangeHostAsync(action.Value);
                break;
            case "LogitechSendRaw":
                await GetClient(action.Target).SendRawAsync(action.Value);
                break;
            default:
                throw new InvalidOperationException($"Action Logitech inconnue : {action.ActionId}");
        }
    }

    public async Task ResetAsync()
    {
        var clients = _clients.Values.ToArray();
        _clients.Clear();
        await Task.WhenAll(clients.Select(instance => instance.Client.DisposeAsync().AsTask()));
    }

    private void StartListening(string prefix, string target, IPluginHost host)
    {
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(prefix))
            throw new InvalidOperationException("Le récepteur et le préfixe d'événement Logitech sont obligatoires.");
        if (_clients.TryGetValue(target, out var current))
        {
            if (current.Prefix == prefix)
            {
                host.Log($"L'écoute Logitech « {prefix} » est déjà démarrée.");
                return;
            }
            throw new InvalidOperationException($"Le récepteur Logitech est déjà utilisé avec le préfixe « {current.Prefix} ».");
        }
        var client = new LogitechUnifyClient(
            new LogitechReceiver(target, target), prefix, host.RaiseEvent, host.Log,
            host.HidDevices ?? throw new NotSupportedException(
                "Les périphériques HID ne sont pas disponibles sur cette plateforme."),
            host.Session);
        client.Start();
        _clients.Add(target, new Instance(client, prefix));
        host.Log($"Écoute Logitech démarrée — événements préfixés par « {prefix} ».");
    }

    public async ValueTask DisposeAsync() => await ResetAsync();

    private LogitechUnifyClient GetClient(string target)
    {
        if (!string.IsNullOrWhiteSpace(target) && _clients.TryGetValue(target, out var instance))
            return instance.Client;
        if (string.IsNullOrWhiteSpace(target) && _clients.Count == 1)
            return _clients.Values.Single().Client;
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(target)
            ? "Sélectionnez un récepteur Logitech pour cette action."
            : "L'écoute Logitech du récepteur configuré n'est pas démarrée.");
    }

    private static PluginActionData? ConfigureStart(PluginActionData? existing, IPluginHost host)
    {
        IReadOnlyList<LogitechReceiver> receivers;
        if (host.HidDevices is null)
        {
            host.UserInterface.ShowMessage(
                "La recherche HID n'est pas disponible sur cette plateforme.", "HID non pris en charge");
            return null;
        }
        try
        {
            receivers = LogitechUnifyClient.FindReceivers(host.HidDevices);
        }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            host.UserInterface.ShowMessage(
                $"Impossible de rechercher les récepteurs Logitech.\n{exception.Message}", "Erreur HID");
            return null;
        }
        if (receivers.Count == 0)
        {
            host.UserInterface.ShowMessage(
                "Aucun récepteur Logitech Unifying ou Bolt compatible n'a été détecté.", "Récepteur introuvable");
            return null;
        }

        var dialog = new UiDialog(
            "Configurer le récepteur Logitech",
            [
                new UiField("Receiver", "Récepteur HID :", UiFieldKind.Choice,
                    existing?.Target ?? receivers[0].Path,
                    receivers.Select(receiver => new UiChoice(receiver.Path, receiver.Label)).ToArray()),
                new UiField("Prefix", "Préfixe des événements :", UiFieldKind.Text, existing?.Value ?? "Logitech")
            ],
            "Continuer",
            result => string.IsNullOrWhiteSpace(result.Get("Prefix"))
                ? "Sélectionnez un récepteur et saisissez un préfixe d'événement."
                : null);

        var values = host.UserInterface.ShowDialog(dialog);
        var prefix = values?.Get("Prefix");
        var receiverPath = values?.Get("Receiver");
        return values is null || string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(receiverPath)
            ? null
            : new PluginActionData("LogitechStart", prefix.Trim(), receiverPath);
    }

    private static string? SelectTarget(PluginActionData? existing, IPluginHost host)
    {
        var targets = host.GetPluginStartupConfigurations("Logitech")
            .Where(configuration => configuration.ConfigurationId == "LogitechStart" &&
                             !string.IsNullOrWhiteSpace(configuration.Target) &&
                             !string.IsNullOrWhiteSpace(configuration.Value))
            .GroupBy(configuration => configuration.Target, StringComparer.OrdinalIgnoreCase)
            .Select(group => new Target(group.Key, group.First().Value))
            .ToList();
        if (targets.Count == 0)
        {
            host.UserInterface.ShowMessage(
                "Ajoutez d'abord un démarrage Logitech dans la section « Démarrage ».",
                "Aucun récepteur configuré");
            return null;
        }

        var dialog = new UiDialog(
            "Choisir le récepteur Logitech",
            [
                new UiField("Target", "Récepteur associé à cette action :", UiFieldKind.Choice,
                    existing?.Target ?? targets[0].Path,
                    targets.Select(target => new UiChoice(target.Path, target.Label)).ToArray())
            ],
            "Continuer");
        return host.UserInterface.ShowDialog(dialog)?.Get("Target");
    }
}
