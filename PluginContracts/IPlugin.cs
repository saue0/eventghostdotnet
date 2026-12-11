namespace EventGhostDotNet.PluginContracts;

public sealed record PluginActionData(string ActionId, string Value, string Target);

public sealed record PluginActionDescriptor(string Id, string Name)
{
    public bool SupportsResultVariable { get; init; }
}

public sealed record PluginStartupData(string ConfigurationId, string InstanceId, string Value, string Target);

public sealed record PluginTrayMenuItem(string Label, string EventName, bool IsSeparator = false);

public sealed record PluginMacroDescriptor(Guid Id, string Name);

public enum LogLevel
{
    Debug,
    Information,
    Warning,
    Error
}

/// <summary>Signale une action non exécutée dont l'échec doit être journalisé en avertissement.</summary>
public sealed class PluginActionWarningException(string message) : Exception(message);

public interface IActionContext
{
    object? Result
    {
        get => null;
        set => throw new NotSupportedException("Ce contexte ne prend pas en charge les résultats d'action.");
    }

    void Log(string message);
    void Log(string message, LogLevel level)
    {
        if (level != LogLevel.Information)
            throw new NotSupportedException("Ce contexte ne prend pas en charge les niveaux de journal.");
        Log(message);
    }
    void RaiseEvent(string name, string? payload);
}

/// <summary>
/// Services d'interface fournis aux plugins. Le contrat ne référence aucune API de toolkit :
/// l'application dessine les dialogues décrits par les plugins et un hôte de test peut fournir
/// une implémentation inerte.
/// </summary>
public interface IPluginUserInterface
{
    /// <summary>
    /// Affiche une boîte de dialogue décrite par le plugin et retourne ses valeurs,
    /// ou <c>null</c> si elle a été annulée.
    /// </summary>
    UiResult? ShowDialog(UiDialog dialog) =>
        throw new NotSupportedException(
            "Cet hôte ne prend pas en charge les boîtes de dialogue déclaratives.");

    void ShowMessage(string message, string title);

    bool Confirm(string message, string title);
}

public interface IPluginHost : IActionContext
{
    IPluginUserInterface UserInterface { get; }
    IApplicationBadgeService? ApplicationBadges => null;
    ISystemActionService? SystemActions => null;
    string ExpandTemplate(string template) => template;
    string ExpandSecretHeaderTemplate(string template) =>
        System.Text.RegularExpressions.Regex.IsMatch(template, @"\{\{\s*\$eg\.secret(?:\.|\s*\}\})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            ? throw new NotSupportedException("Cet hôte ne prend pas en charge les secrets dans les en-têtes.")
            : ExpandTemplate(template);
    void SetSecret(string name, string value) =>
        throw new NotSupportedException("Cet hôte ne prend pas en charge les secrets.");

    /// <summary>Inactivité système, ou <c>null</c> si la plateforme ne l'expose pas.</summary>
    IIdleTimeProvider? IdleTime => null;

    /// <summary>Moniteurs DDC/CI, ou <c>null</c> si la plateforme ne les expose pas.</summary>
    IMonitorService? Monitors => null;

    /// <summary>Interfaces HID, ou <c>null</c> si la plateforme ne les expose pas.</summary>
    IHidDeviceService? HidDevices => null;

    /// <summary>État de session (verrouillage, veille), ou <c>null</c> si la plateforme ne l'expose pas.</summary>
    ISessionState? Session => null;
    IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId);
    IReadOnlyList<PluginStartupData> GetPluginStartupConfigurations(string pluginId) => [];
    void SetTrayMenuItems(string pluginId, IReadOnlyList<PluginTrayMenuItem> items) { }
    IReadOnlyList<PluginMacroDescriptor> GetMacros() =>
        throw new NotSupportedException("Cet hôte ne permet pas de sélectionner une macro.");
    Task RunMacroAsync(Guid macroId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Cet hôte ne permet pas d'exécuter une macro.");
}

public interface IApplicationBadgeService
{
    void Set(ApplicationBadgeMode mode, int? count, ApplicationBadgeColor color);
}

public interface ISystemActionService
{
    Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken);
    void ShowNotification(string title, string message, string? key);
    void Beep();
    void OpenUrl(Uri uri);
    bool AskYesNo(string title, string message);
}

public interface IPlugin : IAsyncDisposable
{
    string Id { get; }
    string Name { get; }
    IReadOnlyList<PluginActionDescriptor> Actions { get; }
    bool HasStartupConfiguration => false;
    PluginStartupData CreateDefaultStartupConfiguration() =>
        new("Startup", Guid.NewGuid().ToString(), string.Empty, string.Empty);
    PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host) =>
        existing ?? CreateDefaultStartupConfiguration();
    string DescribeStartup(PluginStartupData configuration) => $"{Name} — démarrage";
    Task StartupAsync(PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken) =>
        Task.CompletedTask;
    PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host);
    string DescribeAction(PluginActionData action);
    Task ExecuteActionAsync(PluginActionData action, IPluginHost host, CancellationToken cancellationToken);
    Task ActionChangedAsync(PluginActionData previous, PluginActionData updated) => Task.CompletedTask;
    Task ResetAsync();
}

public interface IPluginInstanceProvider
{
    bool IsInstanceConfiguration(string actionId);
    bool RequiresInstance(string actionId);
    string GetInstanceName(PluginActionData configuration);
    bool MatchesInstance(PluginActionData action, PluginActionData configuration);
    PluginActionData BindInstance(PluginActionData action, PluginActionData configuration);
    PluginActionData? ConfigureInstanceAction(
        string actionId, PluginActionData? existing, PluginActionData configuration, IPluginHost host);
}
