using System.Diagnostics;
using System.Windows;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;
using MessageBox = System.Windows.MessageBox;

namespace EventGhostDotNet;

public partial class MainWindow : IMacroExecutionHost
{
    private readonly MacroEngine _macroEngine;

    IReadOnlyList<MacroGroup> IMacroExecutionHost.Groups => MacroGroups;
    IReadOnlyList<MacroDefinition> IMacroExecutionHost.Macros => Macros;
    IReadOnlyList<MacroAction> IMacroExecutionHost.StartupActions => StartupActions;
    IReadOnlyList<PluginStartupConfiguration> IMacroExecutionHost.PluginStartups => PluginStartups;

    // Les lignes de macro passent par la même file que celles des actions et des plugins :
    // une écriture directe dépasserait les lignes déjà en file et « Macro terminée »
    // s'afficherait avant les messages de l'action qui vient de s'exécuter.
    void IMacroExecutionHost.Log(string message, LogLevel level, MacroLogCategory category, int indentLevel) =>
        Dispatcher.BeginInvoke(new Action(() =>
            WriteLog(message, null, level: level,
                category: category == MacroLogCategory.Macro ? LogCategory.Macro : LogCategory.Action,
                indentLevel: indentLevel)));

    string IMacroExecutionHost.ExpandTemplate(
        string template, object? previousResult, TriggerEvent? triggerEvent) =>
        ExpandActionTemplate(template, previousResult, triggerEvent);

    MacroExecutionContext IMacroExecutionHost.CreateContext(
        CancellationToken sessionToken, object? initialResult, TriggerEvent? triggerEvent, int? logIndentLevel) =>
        CreateActionContext(sessionToken, initialResult, triggerEvent, logIndentLevel);

    void IMacroExecutionHost.ShowMessage(string title, string message) =>
        ShowActionMessage(title, message);

    private void ShowActionMessage(string title, string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ShowActionMessage(title, message));
            return;
        }

        var content = new System.Windows.Controls.TextBox
        {
            Text = message,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(2)
        };
        var close = new System.Windows.Controls.Button
        {
            Content = "Fermer",
            IsDefault = true,
            MinWidth = 90,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 720,
            Height = 500,
            MinWidth = 420,
            MinHeight = 240,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            Padding = new Thickness(16)
        };
        close.Click += (_, _) => dialog.Close();
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                dialog.Close();
            }
        };
        dialog.Content = new System.Windows.Controls.DockPanel
        {
            Children =
            {
                close,
                content
            }
        };
        System.Windows.Controls.DockPanel.SetDock(close, System.Windows.Controls.Dock.Bottom);
        dialog.Show();
    }

    bool IMacroExecutionHost.AskYesNo(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    void IMacroExecutionHost.ShowNotification(string title, string message, string? key)
    {
        if (System.Windows.Application.Current is not App app)
            throw new InvalidOperationException("L'application de notification n'est pas disponible.");
        app.ShowNotification(title, message, key);
    }

    void IMacroExecutionHost.Beep() => System.Media.SystemSounds.Beep.Play();

    void IMacroExecutionHost.OpenUrl(Uri uri) =>
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });

    Task IMacroExecutionHost.RunPowerShellAsync(
        MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken) =>
        RunPowerShellAsync(action.Value, action.UnlimitedExecution, action.UseWindowsPowerShell,
            context, cancellationToken);

    async Task IMacroExecutionHost.RunPluginActionAsync(
        MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken)
    {
        var plugin = _pluginRuntime.Find(action.PluginId)
            ?? throw new InvalidOperationException($"Plugin introuvable : {action.PluginId}");
        EnsurePluginActionEnabled(plugin, action);
        var scope = new PluginActionScope();
        try
        {
            await plugin.ExecuteActionAsync(ResolvePluginAction(plugin, action),
                new PluginHost(this, context, actionScope: scope), cancellationToken);
        }
        finally
        {
            await scope.EndAsync();
        }
    }

    void IMacroExecutionHost.CopySessionVariable(string source, string destination, object? previousResult)
    {
        lock (_scriptVariablesLock)
            SessionVariableCopy.Copy(_scriptVariables, source, destination, previousResult);
    }

    void IMacroExecutionHost.ApplySystemActionResult(SystemActionResult result) =>
        _cleanConfiguration = AcceptRuntimeStateChange(_cleanConfiguration, result);

    void IMacroExecutionHost.OnPluginStartupStateChanged()
    {
        _sessionCancellation.Cancel();
        _ = Dispatcher.BeginInvoke(new Action(() => _ = RestartConfiguredPluginsAsync()));
    }
}
