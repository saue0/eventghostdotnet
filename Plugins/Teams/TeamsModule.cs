using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Teams;

public sealed class TeamsModule : IPlugin
{
    private const string ConfigurationId = "TeamsMonitor";
    private const string GetStateAction = "GetState";
    private const string GetStatusAction = "GetStatus";
    private const string GetIncomingAction = "GetIncomingCall";
    private const string GetOutgoingAction = "GetOutgoingCall";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly TeamsStateScanner _scanner = new();
    private readonly List<TeamsMonitor> _monitors = [];
    private bool _disposed;

    public string Id => "MicrosoftTeams";
    public string Name => "Microsoft Teams";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(GetStateAction, "Microsoft Teams — obtenir l'état") { SupportsResultVariable = true },
        new(GetStatusAction, "Microsoft Teams — obtenir la présence") { SupportsResultVariable = true },
        new(GetIncomingAction, "Microsoft Teams — obtenir l'appel entrant") { SupportsResultVariable = true },
        new(GetOutgoingAction, "Microsoft Teams — obtenir l'appel sortant") { SupportsResultVariable = true }
    ];

    public bool HasStartupConfiguration => true;

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(TeamsMonitorSettings.Default), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        TeamsMonitorSettings settings;
        try
        {
            settings = existing is null
                ? TeamsMonitorSettings.Default
                : ReadSettings(existing.Value);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            host.UserInterface.ShowMessage($"La configuration Teams est invalide.\n{exception.Message}", Name);
            return null;
        }

        var dialog = new UiDialog(
            Name,
            [
                new UiField("StatusInterval", "Actualiser la présence (ms) :", UiFieldKind.Integer,
                    settings.StatusRefreshMilliseconds.ToString()),
                new UiField("CallsInterval", "Rechercher les appels (ms) :", UiFieldKind.Integer,
                    settings.CallsRefreshMilliseconds.ToString()),
                new UiField("Incoming", "Détecter les appels entrants :", UiFieldKind.Boolean,
                    settings.DetectIncomingCalls.ToString()),
                new UiField("Outgoing", "Détecter les appels sortants :", UiFieldKind.Boolean,
                    settings.DetectOutgoingCalls.ToString()),
                new UiField("Prefix", "Préfixe des événements :", UiFieldKind.Text, settings.EventPrefix)
            ],
            "Enregistrer",
            result =>
            {
                if (result.GetInteger("StatusInterval") is < 5000 or > 300000)
                    return "Le délai de présence doit être compris entre 5 000 et 300 000 ms.";
                if (result.GetInteger("CallsInterval") is < 30000 or > 900000)
                    return "Le délai des appels doit être compris entre 30 000 et 900 000 ms.";
                return string.IsNullOrWhiteSpace(result.Get("Prefix"))
                    ? "Le préfixe des événements est obligatoire."
                    : null;
            });

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var updated = new TeamsMonitorSettings(
            values.GetInteger("StatusInterval")!.Value,
            values.GetInteger("CallsInterval")!.Value,
            values.GetBoolean("Incoming"),
            values.GetBoolean("Outgoing"),
            values.Get("Prefix")!.Trim(),
            2);
        return new PluginStartupData(ConfigurationId, existing?.InstanceId ?? Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(updated), string.Empty);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            var settings = ReadSettings(configuration.Value);
            return $"{Name} — événements « {settings.EventPrefix} »";
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return $"{Name} — configuration invalide";
        }
    }

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (configuration.ConfigurationId != ConfigurationId)
            throw new InvalidOperationException($"Configuration de démarrage Teams inconnue : {configuration.ConfigurationId}");

        var monitor = new TeamsMonitor(_scanner, ReadSettings(configuration.Value), host);
        lock (_monitors)
            _monitors.Add(monitor);
        monitor.Start(cancellationToken);
        host.Log($"{Name} démarré — événements préfixés par « {monitor.EventPrefix} ».");
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host)
    {
        if (actionId is not (GetStateAction or GetStatusAction or GetIncomingAction or GetOutgoingAction))
            throw new InvalidOperationException($"Action Microsoft Teams inconnue : {actionId}");

        var dialog = new UiDialog(
            ActionTitle(actionId),
            [new UiText("L'action lit immédiatement l'interface Microsoft Teams. Aucun démarrage n'est requis.")],
            existing is null ? "Ajouter" : "Enregistrer");
        return host.UserInterface.ShowDialog(dialog) is null
            ? null
            : new PluginActionData(actionId, string.Empty, string.Empty);
    }

    public string DescribeAction(PluginActionData action)
    {
        var title = ActionTitle(action.ActionId);
        return title;
    }

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = await _scanner.ScanAsync(
            includeCalls: action.ActionId is GetStateAction or GetIncomingAction or GetOutgoingAction,
            detectIncoming: action.ActionId is GetStateAction or GetIncomingAction,
            detectOutgoing: action.ActionId is GetStateAction or GetOutgoingAction,
            cancellationToken);

        host.Result = action.ActionId switch
        {
            GetStateAction => JsonSerializer.Serialize(state),
            GetStatusAction => state.Status,
            GetIncomingAction => state.IncomingCaller,
            GetOutgoingAction => state.OutgoingCallee,
            _ => throw new InvalidOperationException($"Action Microsoft Teams inconnue : {action.ActionId}")
        };
        host.Log(action.ActionId == GetStatusAction
            ? $"{ActionTitle(action.ActionId)} : {host.Result ?? "indisponible"}."
            : $"{ActionTitle(action.ActionId)} terminée.");
    }

    public async Task ResetAsync()
    {
        TeamsMonitor[] monitors;
        lock (_monitors)
        {
            monitors = _monitors.ToArray();
            _monitors.Clear();
        }
        await Task.WhenAll(monitors.Select(monitor => monitor.StopAsync()));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        await ResetAsync();
        _scanner.Dispose();
    }

    internal static TeamsMonitorSettings ReadSettings(string value)
    {
        var settings = JsonSerializer.Deserialize<TeamsMonitorSettings>(value, JsonOptions)
            ?? throw new JsonException("Configuration Teams vide.");
        if ((settings.Version is null &&
             settings.StatusRefreshMilliseconds == 1000 &&
             settings.CallsRefreshMilliseconds == 3000) ||
            (settings.Version == 1 &&
             settings.StatusRefreshMilliseconds == 3000 &&
             settings.CallsRefreshMilliseconds == 30000))
            settings = settings with
            {
                StatusRefreshMilliseconds = TeamsMonitorSettings.Default.StatusRefreshMilliseconds,
                CallsRefreshMilliseconds = TeamsMonitorSettings.Default.CallsRefreshMilliseconds,
                Version = 2
            };
        if (settings.StatusRefreshMilliseconds is < 250 or > 300000)
            throw new InvalidOperationException("Le délai de présence est hors limites.");
        if (settings.CallsRefreshMilliseconds is < 500 or > 900000)
            throw new InvalidOperationException("Le délai des appels est hors limites.");
        if (string.IsNullOrWhiteSpace(settings.EventPrefix))
            throw new InvalidOperationException("Le préfixe des événements est vide.");
        return settings;
    }

    private static string ActionTitle(string actionId) => actionId switch
    {
        GetStateAction => "Microsoft Teams — obtenir l'état",
        GetStatusAction => "Microsoft Teams — obtenir la présence",
        GetIncomingAction => "Microsoft Teams — obtenir l'appel entrant",
        GetOutgoingAction => "Microsoft Teams — obtenir l'appel sortant",
        _ => throw new InvalidOperationException($"Action Microsoft Teams inconnue : {actionId}")
    };
}
