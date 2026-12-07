using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.SystemTrayMenu;

public sealed class SystemTrayMenuEntry
{
    public string Label { get; set; } = string.Empty;
    public string EventName { get; set; } = string.Empty;
    public bool IsSeparator { get; set; }
}

public sealed class SystemTrayMenuModule : IPlugin
{
    private const string StartupConfigurationId = "SystemTrayMenu";
    private const string EntriesKey = "Entries";
    private const string LabelKey = "Label";
    private const string EventNameKey = "EventName";
    private const string SeparatorKey = "IsSeparator";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private IPluginHost? _host;

    public string Id => "SystemTrayMenu";
    public string Name => "System Tray Menu";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } = [];
    public bool HasStartupConfiguration => true;

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(StartupConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(Array.Empty<SystemTrayMenuEntry>(), JsonOptions), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        if (existing is null && host.GetPluginStartupConfigurations(Id).Count > 0)
        {
            host.UserInterface.ShowMessage("Une configuration System Tray Menu existe déjà.", Name);
            return null;
        }

        List<SystemTrayMenuEntry> entries;
        try
        {
            entries = existing is null ? [] : ReadEntries(existing.Value);
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage(
                $"La configuration du menu est invalide.\n{exception.Message}", Name);
            return null;
        }

        var configured = ShowConfigurationDialog(host, entries);
        if (configured is null)
            return null;

        return new PluginStartupData(
            StartupConfigurationId,
            existing?.InstanceId ?? Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(configured, JsonOptions),
            string.Empty);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            var itemCount = ReadEntries(configuration.Value).Count(entry => !entry.IsSeparator);
            return $"{Name} — {itemCount} élément(s)";
        }
        catch (JsonException)
        {
            return $"{Name} — configuration invalide";
        }
    }

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (configuration.ConfigurationId != StartupConfigurationId)
            throw new InvalidOperationException($"Configuration de démarrage inconnue : {configuration.ConfigurationId}");
        if (_host is not null)
            throw new InvalidOperationException("Le menu de la zone de notification est déjà démarré.");

        var entries = ReadEntries(configuration.Value);
        ValidateEntries(entries);
        host.SetTrayMenuItems(Id, entries
            .Select(entry => new PluginTrayMenuItem(entry.Label, entry.EventName, entry.IsSeparator))
            .ToArray());
        _host = host;
        host.Log($"{Name} démarré avec {entries.Count(entry => !entry.IsSeparator)} élément(s) personnalisés.");
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host) =>
        throw new InvalidOperationException($"{Name} ne fournit pas d'actions de macro.");

    public string DescribeAction(PluginActionData action) =>
        throw new InvalidOperationException($"{Name} ne fournit pas d'actions de macro.");

    public Task ExecuteActionAsync(PluginActionData action, IPluginHost host, CancellationToken cancellationToken) =>
        throw new InvalidOperationException($"{Name} ne fournit pas d'actions de macro.");

    public Task ResetAsync()
    {
        var host = _host;
        _host = null;
        host?.SetTrayMenuItems(Id, []);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await ResetAsync();

    private static List<SystemTrayMenuEntry> ReadEntries(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        var entries = JsonSerializer.Deserialize<List<SystemTrayMenuEntry>>(json, JsonOptions) ?? [];
        foreach (var entry in entries.Where(entry => entry is not null))
            entry.EventName = NormalizeEventName(entry.EventName);
        ValidateEntries(entries);
        return entries.Where(entry => !IsApplicationCommand(entry.EventName)).ToList();
    }

    private static string NormalizeEventName(string eventName) => eventName switch
    {
        "EGDN.SystemTray.Show" => "System.Show",
        "EGDN.SystemTray.Hide" => "System.Hide",
        "EGDN.SystemTray.Exit" => "System.Exit",
        _ => eventName
    };

    private static bool IsApplicationCommand(string eventName) =>
        string.Equals(eventName, "System.Show", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(eventName, "System.Hide", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(eventName, "System.Exit", StringComparison.OrdinalIgnoreCase);

    private static void ValidateEntries(IEnumerable<SystemTrayMenuEntry?> entries)
    {
        foreach (var entry in entries)
        {
            if (entry is null)
                throw new JsonException("Une entrée du menu est nulle.");
            if (!entry.IsSeparator &&
                (string.IsNullOrWhiteSpace(entry.Label) || string.IsNullOrWhiteSpace(entry.EventName)))
                throw new JsonException("Chaque élément de menu doit avoir un libellé et un nom d'événement.");
        }
    }

    private static List<SystemTrayMenuEntry>? ShowConfigurationDialog(
        IPluginHost host, IReadOnlyList<SystemTrayMenuEntry> entries)
    {
        var dialog = new UiDialog(
            "System Tray Menu",
            [
                new UiText("Configurez uniquement vos entrées personnalisées. Afficher, Masquer et Sortie " +
                           "sont gérés par l'application."),
                new UiCollection(
                    EntriesKey,
                    entries.Select(ToItem).ToArray(),
                    [
                        new UiCollectionAction("Élément de menu", UiCollectionActionKind.AddItem,
                            Defaults: new Dictionary<string, string>
                            {
                                [LabelKey] = "Nouvelle entrée",
                                [EventNameKey] = "Menu.Selected",
                                [SeparatorKey] = "false"
                            }),
                        new UiCollectionAction("Séparateur", UiCollectionActionKind.AddItem,
                            Defaults: new Dictionary<string, string>
                            {
                                [LabelKey] = string.Empty,
                                [EventNameKey] = string.Empty,
                                [SeparatorKey] = "true"
                            }),
                        new UiCollectionAction("Supprimer", UiCollectionActionKind.RemoveSelected),
                        new UiCollectionAction("Monter", UiCollectionActionKind.MoveUp),
                        new UiCollectionAction("Descendre", UiCollectionActionKind.MoveDown)
                    ],
                    ItemFields:
                    [
                        new UiField(LabelKey, "Libellé"),
                        new UiField(EventNameKey, "Événement")
                    ],
                    Display: values => values.TryGetValue(SeparatorKey, out var separator) &&
                                       string.Equals(separator, "true", StringComparison.OrdinalIgnoreCase)
                        ? "— Séparateur —"
                        : values.GetValueOrDefault(LabelKey) is { Length: > 0 } label
                            ? label
                            : "(sans libellé)")
            ],
            "OK",
            result =>
            {
                try
                {
                    ValidateEntries(ToEntries(result.GetItems(EntriesKey)));
                    return null;
                }
                catch (JsonException exception)
                {
                    return exception.Message;
                }
            })
        {
            InitialWidth = 720
        };

        var values = host.UserInterface.ShowDialog(dialog);
        return values is null ? null : ToEntries(values.GetItems(EntriesKey));
    }

    private static UiItem ToItem(SystemTrayMenuEntry entry) =>
        new(new Dictionary<string, string>
        {
            [LabelKey] = entry.Label,
            [EventNameKey] = entry.EventName,
            [SeparatorKey] = entry.IsSeparator ? "true" : "false"
        });

    private static List<SystemTrayMenuEntry> ToEntries(
        IReadOnlyList<IReadOnlyDictionary<string, string>> items) =>
        items.Select(item => new SystemTrayMenuEntry
        {
            Label = item.GetValueOrDefault(LabelKey) ?? string.Empty,
            EventName = NormalizeEventName(item.GetValueOrDefault(EventNameKey) ?? string.Empty),
            IsSeparator = item.TryGetValue(SeparatorKey, out var separator) &&
                          string.Equals(separator, "true", StringComparison.OrdinalIgnoreCase)
        }).ToList();
}
