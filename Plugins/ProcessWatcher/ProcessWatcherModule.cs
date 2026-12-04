using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.Shared;

namespace EventGhostDotNet.Plugins.ProcessWatcher;

public sealed class ProcessWatcherModule : IPlugin
{
    private const string LaunchProcessAction = "LaunchProcess";
    private const string IsProcessRunningAction = "IsProcessRunning";
    private const string StopProcessAction = "StopProcess";
    private const string RestartProcessAction = "RestartProcess";
    private const string WaitForProcessAction = "WaitForProcess";
    private const string GetProcessIdsAction = "GetProcessIds";
    private const string ConfigurationId = "Process";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly StartupTaskGroup _tasks = new();

    private sealed record ProcessSettings(string ProcessName, string EventPrefix);

    public string Id => "ProcessWatcher";
    public string Name => "Surveillance de processus";
    public IReadOnlyList<PluginActionDescriptor> Actions { get; } =
    [
        new(LaunchProcessAction, "Lancer un processus"),
        new(IsProcessRunningAction, "Vérifier si un processus est actif") { SupportsResultVariable = true },
        new(StopProcessAction, "Arrêter un processus"),
        new(RestartProcessAction, "Redémarrer un processus"),
        new(WaitForProcessAction, "Attendre la fin d'un processus"),
        new(GetProcessIdsAction, "Obtenir les PID d'un processus") { SupportsResultVariable = true }
    ];
    public bool HasStartupConfiguration => true;

    public PluginStartupData CreateDefaultStartupConfiguration() =>
        new(ConfigurationId, Guid.NewGuid().ToString(),
            JsonSerializer.Serialize(new ProcessSettings("notepad", "Process.Notepad")), string.Empty);

    public PluginStartupData? ConfigureStartup(PluginStartupData? existing, IPluginHost host)
    {
        ProcessSettings settings;
        try
        {
            settings = existing is null
                ? new ProcessSettings("notepad", "Process.Notepad")
                : ReadSettings(existing.Value);
        }
        catch (JsonException exception)
        {
            host.UserInterface.ShowMessage($"La configuration est invalide.\n{exception.Message}", Name);
            return null;
        }

        var dialog = new UiDialog(
            Name,
            [
                new UiField("ProcessName", "Nom du processus :", UiFieldKind.Text, settings.ProcessName),
                new UiField("EventPrefix", "Préfixe d'événement :", UiFieldKind.Text, settings.EventPrefix)
            ],
            "Enregistrer",
            result => ValidateSettings(
            [
                result.Get("ProcessName") ?? string.Empty,
                result.Get("EventPrefix") ?? string.Empty
            ]));

        var values = host.UserInterface.ShowDialog(dialog);
        return values is null
            ? null
            : new PluginStartupData(ConfigurationId, existing?.InstanceId ?? Guid.NewGuid().ToString(),
                JsonSerializer.Serialize(new ProcessSettings(
                    NormalizeProcessName(values.Get("ProcessName") ?? string.Empty),
                    values.Get("EventPrefix") ?? string.Empty)), string.Empty);
    }

    public string DescribeStartup(PluginStartupData configuration)
    {
        try
        {
            return $"{Name} — {ReadSettings(configuration.Value).ProcessName}";
        }
        catch (JsonException)
        {
            return $"{Name} — configuration invalide";
        }
    }

    public Task StartupAsync(
        PluginStartupData configuration, IPluginHost host, CancellationToken cancellationToken)
    {
        if (configuration.ConfigurationId != ConfigurationId)
            throw new InvalidOperationException($"Configuration de démarrage inconnue : {configuration.ConfigurationId}");
        var settings = ReadSettings(configuration.Value);
        var wasRunning = IsRunning(settings.ProcessName);

        _tasks.Start(token => WatchAsync(settings, wasRunning, host, token),
            cancellationToken, host, DescribeStartup(configuration));
        host.Log($"{Name} activée pour {settings.ProcessName}.");
        return Task.CompletedTask;
    }

    public PluginActionData? ConfigureAction(string actionId, PluginActionData? existing, IPluginHost host)
    {
        if (actionId is IsProcessRunningAction or StopProcessAction or RestartProcessAction
            or WaitForProcessAction or GetProcessIdsAction)
        {
            var title = ActionTitle(actionId);
            var canStop = actionId is StopProcessAction or RestartProcessAction;
            List<UiNode> fields =
            [
                new UiField("ProcessName", "Nom du processus (avec ou sans .exe) :", UiFieldKind.Text,
                    existing?.Target)
            ];
            if (canStop)
            {
                fields.Add(new UiField("GraceSeconds", "Délai avant arrêt forcé (secondes, 0 à 300) :",
                    UiFieldKind.Integer, existing?.Value ?? "10"));
                fields.Add(new UiText("Toutes les instances correspondantes seront arrêtées. " +
                    "Un arrêt forcé peut entraîner une perte de données."));
            }
            var checkDialog = new UiDialog(
                existing is null ? title : $"Modifier : {title}",
                fields,
                existing is null ? "Ajouter" : "Enregistrer",
                result => ValidateProcessName(result.Get("ProcessName")) ??
                    (canStop ? ValidateGraceSeconds(result.Get("GraceSeconds")) : null));
            var checkValues = host.UserInterface.ShowDialog(checkDialog);
            return checkValues is null
                ? null
                : new PluginActionData(actionId, canStop ? checkValues.Get("GraceSeconds") ?? string.Empty : string.Empty,
                    NormalizeProcessName(checkValues.Get("ProcessName") ?? string.Empty));
        }

        if (actionId != LaunchProcessAction)
            throw new InvalidOperationException($"Action de processus inconnue : {actionId}");

        var dialog = new UiDialog(
            existing is null ? "Lancer un processus" : "Modifier le lancement du processus",
            [
                new UiField("Executable", "Programme à lancer :", UiFieldKind.Path,
                    existing?.Target, Filter: "Programmes|*.exe;*.com;*.bat;*.cmd|Tous les fichiers|*.*"),
                new UiField("Arguments", "Paramètres (facultatifs) :", UiFieldKind.Text,
                    existing?.Value)
            ],
            existing is null ? "Ajouter" : "Enregistrer",
            result => string.IsNullOrWhiteSpace(result.Get("Executable"))
                ? "Indiquez le programme ou la commande à lancer."
                : null);

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        var executable = values.Get("Executable")?.Trim() ?? string.Empty;
        return new PluginActionData(
            actionId,
            values.Get("Arguments")?.Trim() ?? string.Empty,
            executable);
    }

    public string DescribeAction(PluginActionData action)
    {
        if (action.ActionId == IsProcessRunningAction)
            return $"Vérifier si {action.Target} est actif";
        if (action.ActionId is StopProcessAction or RestartProcessAction or WaitForProcessAction or GetProcessIdsAction)
            return $"{ActionTitle(action.ActionId)} : {action.Target}";

        if (action.ActionId != LaunchProcessAction)
            throw new InvalidOperationException($"Action de processus inconnue : {action.ActionId}");

        return string.IsNullOrWhiteSpace(action.Value)
            ? $"Lancer {action.Target}"
            : $"Lancer {action.Target} {action.Value}";
    }

    public async Task ExecuteActionAsync(
        PluginActionData action, IPluginHost host, CancellationToken cancellationToken)
    {
        if (action.ActionId is not (LaunchProcessAction or IsProcessRunningAction or StopProcessAction
            or RestartProcessAction or WaitForProcessAction or GetProcessIdsAction))
            throw new InvalidOperationException($"Action de processus inconnue : {action.ActionId}");
        cancellationToken.ThrowIfCancellationRequested();

        if (action.ActionId != LaunchProcessAction)
        {
            var error = ValidateProcessName(action.Target);
            if (error is not null)
                throw new InvalidOperationException(error);
            var processName = NormalizeProcessName(action.Target);
            if (action.ActionId == IsProcessRunningAction)
            {
                var isRunning = IsRunning(processName);
                host.Result = isRunning;
                host.Log(isRunning
                    ? $"Processus actif : {processName}."
                    : $"Processus non actif : {processName}.");
                return;
            }

            var graceError = action.ActionId is StopProcessAction or RestartProcessAction
                ? ValidateGraceSeconds(action.Value) : null;
            if (graceError is not null)
                throw new InvalidOperationException(graceError);

            var processes = Process.GetProcessesByName(processName);
            try
            {
                if (action.ActionId == GetProcessIdsAction)
                {
                    var ids = processes.Select(process => process.Id).Order().ToArray();
                    host.Result = JsonSerializer.Serialize(ids);
                    host.Log($"PID de {processName} : {host.Result}.");
                }
                else if (action.ActionId == WaitForProcessAction)
                {
                    await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(cancellationToken)));
                    host.Log($"Fin des instances de {processName} détectées au début de l'attente.");
                }
                else
                {
                    if (processes.Any(process => process.Id == Environment.ProcessId))
                        throw new InvalidOperationException("Impossible d'arrêter le processus de l'application elle-même.");

                    var startInfos = action.ActionId == RestartProcessAction
                        ? processes.Select(ProcessRestartInfo.Capture).ToArray()
                        : [];
                    await StopProcessesAsync(processes, TimeSpan.FromSeconds(
                        int.Parse(action.Value, CultureInfo.InvariantCulture)), cancellationToken);
                    host.Log($"{processes.Length} instance(s) de {processName} arrêtée(s).");
                    foreach (var startInfo in startInfos)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using var restarted = Process.Start(startInfo)
                            ?? throw new InvalidOperationException($"Impossible de redémarrer : {startInfo.FileName}");
                        host.Log($"Processus redémarré : {startInfo.FileName} (PID {restarted.Id}).");
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
            return;
        }

        using var launchedProcess = Process.Start(CreateStartInfo(action.Target, action.Value))
            ?? throw new InvalidOperationException($"Impossible de lancer le processus : {action.Target}");
        host.Log(string.IsNullOrWhiteSpace(action.Value)
            ? $"Processus lancé : {action.Target}."
            : $"Processus lancé : {action.Target} {action.Value}.");
    }

    private static async Task StopProcessesAsync(Process[] processes, TimeSpan grace, CancellationToken cancellationToken)
    {
        foreach (var process in processes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!process.HasExited)
                    process.CloseMainWindow();
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(grace);
        try
        {
            await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(timeout.Token)));
            return;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        foreach (var process in processes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(cancellationToken)));
    }

    public Task ResetAsync() => _tasks.StopAsync();

    public ValueTask DisposeAsync() => new(ResetAsync());

    private static async Task WatchAsync(
        ProcessSettings settings,
        bool wasRunning,
        IPluginHost host,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            var isRunning = IsRunning(settings.ProcessName);
            if (wasRunning == isRunning)
                continue;

            wasRunning = isRunning;
            var state = isRunning ? "Started" : "Stopped";
            host.RaiseEvent($"{settings.EventPrefix}.{state}", settings.ProcessName);
        }
    }

    private static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string? arguments)
    {
        var fileName = executable?.Trim() ?? string.Empty;
        if (fileName.Length == 0)
            throw new InvalidOperationException("Indiquez le programme ou la commande à lancer.");

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments?.Trim() ?? string.Empty,
            UseShellExecute = false
        };
        if (Path.IsPathFullyQualified(fileName))
        {
            var directory = Path.GetDirectoryName(fileName);
            if (!string.IsNullOrWhiteSpace(directory))
                startInfo.WorkingDirectory = directory;
        }
        return startInfo;
    }

    private static ProcessSettings ReadSettings(string? value)
    {
        var settings = JsonSerializer.Deserialize<ProcessSettings>(value ?? string.Empty, JsonOptions)
            ?? throw new JsonException("La configuration de surveillance de processus est vide.");
        var error = ValidateSettings([settings.ProcessName, settings.EventPrefix]);
        if (error is not null)
            throw new JsonException(error);
        return settings with { ProcessName = NormalizeProcessName(settings.ProcessName) };
    }

    private static string? ValidateSettings(string[] values)
    {
        if (values.Length != 2)
            return "La configuration de surveillance de processus est invalide.";
        var processNameError = ValidateProcessName(values[0]);
        if (processNameError is not null)
            return processNameError;
        if (string.IsNullOrWhiteSpace(values[1]) || values[1].Any(char.IsWhiteSpace))
            return "Le préfixe d'événement ne doit pas être vide ni contenir d'espace.";
        return null;
    }

    private static string? ValidateProcessName(string? processName)
    {
        var name = processName?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') ||
            string.IsNullOrWhiteSpace(NormalizeProcessName(name))
            ? "Indiquez un nom de processus valide, sans chemin."
            : null;
    }

    private static string? ValidateGraceSeconds(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= 300
            ? null
            : "Indiquez un délai entier entre 0 et 300 secondes.";

    private static string ActionTitle(string actionId) => actionId switch
    {
        IsProcessRunningAction => "Vérifier si un processus est actif",
        StopProcessAction => "Arrêter un processus",
        RestartProcessAction => "Redémarrer un processus",
        WaitForProcessAction => "Attendre la fin d'un processus",
        GetProcessIdsAction => "Obtenir les PID d'un processus",
        _ => throw new InvalidOperationException($"Action de processus inconnue : {actionId}")
    };

    private static string NormalizeProcessName(string processName)
    {
        var name = processName.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
