using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Ui;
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

    Task IMacroExecutionHost.ShowMessageAsync(string title, string message, CancellationToken cancellationToken) =>
        ShowActionMessageAsync(this, title, message, cancellationToken);

    internal static async Task ShowActionMessageAsync(
        Window owner, string title, string message, CancellationToken cancellationToken)
    {
        if (!owner.Dispatcher.CheckAccess())
        {
            await owner.Dispatcher.InvokeAsync(
                () => ShowActionMessageAsync(owner, title, message, cancellationToken)).Task.Unwrap();
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dialog = CreateActionMessageWindow(owner, title, message);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, EventArgs args) => closed.TrySetResult();
        dialog.Closed += OnClosed;
        owner.Closed += OnClosed;
        try
        {
            dialog.Show();
            using var registration = cancellationToken.Register(() =>
                owner.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!closed.Task.IsCompleted)
                        dialog.Close();
                })));
            await closed.Task;
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            dialog.Closed -= OnClosed;
            owner.Closed -= OnClosed;
        }
    }

    internal static Window CreateActionMessageWindow(Window? owner, string title, string message)
    {
        var content = new System.Windows.Controls.TextBox
        {
            Text = message,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = System.Windows.TextWrapping.NoWrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            Margin = new Thickness(0),
            Padding = new Thickness(6)
        };
        var jsonTree = JsonMessageView.TryCreate(message);
        var close = new System.Windows.Controls.Button
        {
            Content = "Fermer",
            IsDefault = true,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        Border? jsonFrame = null;
        if (jsonTree is not null)
        {
            jsonFrame = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6),
                Child = jsonTree
            };
            jsonFrame.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
            jsonFrame.SetResourceReference(Border.BorderBrushProperty, "ControlBorderBrush");
        }
        var viewer = new ContentControl { Content = jsonFrame ?? (object)content };
        if (jsonFrame is not null)
        {
            var toggle = new System.Windows.Controls.Button { Content = "Afficher le texte" };
            toggle.Click += (_, _) =>
            {
                var showText = ReferenceEquals(viewer.Content, jsonFrame);
                viewer.Content = showText ? content : jsonFrame;
                toggle.Content = showText ? "Afficher l'arborescence JSON" : "Afficher le texte";
            };
            buttons.Children.Add(toggle);
        }
        buttons.Children.Add(close);
        var dialog = new Window
        {
            Title = title,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 720,
            Height = 500,
            MinWidth = 440,
            MinHeight = 360,
            ResizeMode = ResizeMode.CanResize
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
        var label = new TextBlock { Text = "Message :", Margin = new Thickness(0, 0, 0, 5) };
        DockPanel.SetDock(label, Dock.Top);
        var fields = new DockPanel
        {
            Children =
            {
                label,
                viewer
            }
        };
        SetActionDialogContent(dialog, fields, buttons);
        return dialog;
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

    void IMacroExecutionHost.SetApplicationBadge(
        ApplicationBadgeMode mode, int? count, ApplicationBadgeColor color)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => ((IMacroExecutionHost)this).SetApplicationBadge(mode, count, color));
            return;
        }

        var badge = mode switch
        {
            ApplicationBadgeMode.Dot => new ApplicationBadge(Color: color),
            ApplicationBadgeMode.Count => new ApplicationBadge(
                count ?? throw new InvalidOperationException("Le compteur de la pastille est absent."),
                color),
            ApplicationBadgeMode.Clear => null,
            _ => throw new InvalidOperationException("Le mode de pastille est invalide.")
        };
        TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
        TaskbarItemInfo.Overlay = badge is null
            ? null
            : ApplicationBadgeRenderer.CreateOverlay(badge);
        TaskbarItemInfo.Description = badge switch
        {
            null => "EventGhost .NET",
            { Count: null } => "EventGhost .NET — notification active",
            { Count: var value } => $"EventGhost .NET — {value} notification(s)"
        };
        EnsureApplicationTrayIcon();
        _applicationTrayIcon?.SetBadge(badge);
    }

    void IMacroExecutionHost.ApplySystemActionResult(SystemActionResult result) =>
        _cleanConfiguration = AcceptRuntimeStateChange(_cleanConfiguration, result);

    void IMacroExecutionHost.OnPluginStartupStateChanged()
    {
        _sessionCancellation.Cancel();
        _ = Dispatcher.BeginInvoke(new Action(() => _ = RestartConfiguredPluginsAsync()));
    }
}
