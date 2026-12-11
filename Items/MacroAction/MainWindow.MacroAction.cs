using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.Core.PowerShell;
using EventGhostDotNet.PluginContracts;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace EventGhostDotNet;

public partial class MainWindow
{
    private const string TemplateVariableHint =
        "Variables : {{$eg.result}} (action précédente), {{$eg.event.name}}, " +
        "{{$eg.event.payload}}, {{$eg.event.sourceId}}, {{$eg.variable.Nom}}.";

    private async void AddAction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMacro is not MacroDefinition macro)
        {
            MessageBox.Show(this, "Créez ou sélectionnez d'abord une macro.", "Aucune macro sélectionnée",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var choice = PromptForActionKind();
        if (choice is null)
            return;

        var action = choice.Kind == MacroActionKind.Plugin
            ? ConfigurePluginAction(choice.PluginId!, choice.ActionId!, null, choice.InstanceId)
            : PromptForAction(choice.Kind, sourceMacro: macro);
        if (action is null)
            return;

        macro.Actions.Add(action);
        var startupCount = PluginStartups.Count;
        if (action.Kind == MacroActionKind.Plugin)
            EnsurePluginStartupConfiguration(action.PluginId);
        RefreshPluginDescriptions(Macros);
        RefreshSystemActionDescriptions(Macros.Append(_startupMacro));
        SelectTreeItem(macro, action);
        WriteLog($"Action ajoutée à « {macro.Name} » : {action.DisplayName}.");
        if (PluginStartups.Count != startupCount && IsLoaded)
            await RestartConfiguredPluginsAsync();
    }

    private async void EditAction_Click(object sender, RoutedEventArgs e)
    {
        if (ConfigurationTree.SelectedItem is not MacroAction action)
            return;

        var macro = Macros.FirstOrDefault(item => item.Actions.Contains(action)) ??
                    (StartupActions.Contains(action) ? _startupMacro : null);
        if (macro is null)
            return;

        var updatedAction = action.Kind == MacroActionKind.Plugin
            ? ConfigurePluginAction(action.PluginId, action.ActionId, action)
            : PromptForAction(action.Kind, action, macro);
        if (updatedAction is null)
            return;

        var actionIndex = macro.Actions.IndexOf(action);
        if (actionIndex < 0)
            return;

        if (action.Kind == MacroActionKind.Plugin)
        {
            var plugin = _pluginRuntime.Find(action.PluginId);
            if (plugin is null)
            {
                MessageBox.Show(this, $"Plugin introuvable : {action.PluginId}", "Plugin indisponible",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            try
            {
                await plugin.ActionChangedAsync(ResolvePluginAction(plugin, action),
                    ResolvePluginAction(plugin, updatedAction));
            }
            catch (Exception exception)
            {
                WriteLog($"Erreur de modification du plugin {action.PluginId} : {exception.Message}", LogLevel.Error);
                MessageBox.Show(this, exception.Message, "Erreur de plugin", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }

        updatedAction.Id = action.Id;
        updatedAction.IsEnabled = action.IsEnabled;
        var startupCount = PluginStartups.Count;
        if (updatedAction.Kind == MacroActionKind.Plugin)
            EnsurePluginStartupConfiguration(updatedAction.PluginId);
        macro.Actions[actionIndex] = updatedAction;
        RefreshPluginDescriptions(Macros);
        RefreshSystemActionDescriptions(Macros.Append(_startupMacro));
        if (ReferenceEquals(macro, _startupMacro))
            SelectStartupActionItem(updatedAction);
        else
            SelectTreeItem(macro, updatedAction);
        WriteLog($"Action modifiée dans « {macro.Name} » : {updatedAction.DisplayName}.");
        if (PluginStartups.Count != startupCount && IsLoaded)
            await RestartConfiguredPluginsAsync();
    }

    private MacroAction? PromptForAction(
        MacroActionKind kind, MacroAction? existing = null, MacroDefinition? sourceMacro = null)
    {
        if (kind == MacroActionKind.RaiseEvent)
            return PromptForRaiseEventAction(existing);
        if (kind == MacroActionKind.CopyVariable)
            return PromptForCopyVariableAction(existing);
        if (kind == MacroActionKind.Log)
            return PromptForLogAction(existing);
        if (kind == MacroActionKind.PowerShell)
            return PromptForScript(existing);
        if (kind == MacroActionKind.IfJump)
            return PromptForIfJumpAction(existing, sourceMacro);
        if (kind is MacroActionKind.Jump or MacroActionKind.If)
            return PromptForFlowAction(kind, existing, sourceMacro);
        if (kind is MacroActionKind.Delay or MacroActionKind.OpenUrl or MacroActionKind.Beep or MacroActionKind.Stop)
            return PromptForBasicAction(kind, existing);
        if (kind == MacroActionKind.SetApplicationBadge)
            return PromptForApplicationBadgeAction(existing);
        if (SystemActionExecutor.IsTargetedSystemAction(kind))
            return PromptForSystemAction(kind, existing);
        if (kind == MacroActionKind.AskYesNo)
            return PromptForYesNoAction(existing);
        if (kind == MacroActionKind.Notify)
            return PromptForNotificationAction(existing);
        if (kind == MacroActionKind.ShowMessage)
            return PromptForMessageAction(existing);

        return null;
    }

    private MacroAction? PromptForBasicAction(MacroActionKind kind, MacroAction? existing)
    {
        var title = kind switch
        {
            MacroActionKind.Delay => existing is null ? "Action d'attente" : "Modifier l'action d'attente",
            MacroActionKind.OpenUrl => existing is null ? "Action d'ouverture d'URL" : "Modifier l'action d'ouverture d'URL",
            MacroActionKind.Beep => existing is null ? "Émettre un signal sonore" : "Modifier le signal sonore",
            MacroActionKind.Stop => existing is null ? "Arrêter la macro" : "Modifier l'arrêt de macro",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var name = AddActionNameField(panel, existing);
        TextBox? value = null;
        if (kind is MacroActionKind.Delay or MacroActionKind.OpenUrl)
        {
            panel.Children.Add(new TextBlock
            {
                Text = kind == MacroActionKind.Delay
                    ? "Durée en millisecondes (0 à 600000) :"
                    : "URL HTTP ou HTTPS :",
                Margin = new Thickness(0, 0, 0, 5)
            });
            value = new TextBox
            {
                Text = existing?.Value ?? (kind == MacroActionKind.Delay ? "1000" : "https://"),
                Margin = new Thickness(0, 0, 0, 12)
            };
            panel.Children.Add(value);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (kind == MacroActionKind.Delay &&
                (!int.TryParse(value?.Text, out var milliseconds) || milliseconds is < 0 or > 600000))
            {
                MessageBox.Show(dialog, "La durée doit être un nombre entier compris entre 0 et 600000.",
                    "Durée invalide", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (kind == MacroActionKind.OpenUrl &&
                (!Uri.TryCreate(MacroTemplate.Expand(value?.Text ?? string.Empty, _ => "x"), UriKind.Absolute, out var uri) ||
                 uri.Scheme is not ("http" or "https")))
            {
                MessageBox.Show(dialog, "Saisissez une URL absolue commençant par http:// ou https://.",
                    "URL invalide", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = kind,
                Name = ReadActionName(name.Text),
                Value = value?.Text ?? string.Empty,
                Target = existing?.Target ?? string.Empty
            }
            : null;
    }

    private sealed record ApplicationBadgeModeChoice(ApplicationBadgeMode Mode, string Label);
    private sealed record ApplicationBadgeColorChoice(ApplicationBadgeColor Color, string Label);

    private MacroAction? PromptForApplicationBadgeAction(MacroAction? existing)
    {
        var dialog = CreateApplicationBadgeActionDialog(
            this, existing, out var mode, out var count, out var color, out var name);
        if (dialog.ShowDialog() != true ||
            mode.SelectedItem is not ApplicationBadgeModeChoice selectedMode ||
            color.SelectedItem is not ApplicationBadgeColorChoice selectedColor)
            return null;

        return new MacroAction
        {
            Kind = MacroActionKind.SetApplicationBadge,
            ApplicationBadgeMode = selectedMode.Mode,
            ApplicationBadgeColor = selectedColor.Color,
            Name = ReadActionName(name.Text),
            Value = selectedMode.Mode == ApplicationBadgeMode.Count ? count.Text.Trim() : string.Empty
        };
    }

    internal static Window CreateApplicationBadgeActionDialog(
        Window? owner, MacroAction? existing,
        out ComboBox mode, out TextBox count, out ComboBox color, out TextBox name)
    {
        var choices = new[]
        {
            new ApplicationBadgeModeChoice(ApplicationBadgeMode.Dot, "Pastille simple"),
            new ApplicationBadgeModeChoice(ApplicationBadgeMode.Count, "Compteur"),
            new ApplicationBadgeModeChoice(ApplicationBadgeMode.Clear, "Masquer la pastille")
        };
        var dialog = new Window
        {
            Title = existing is null ? "Pastille de l'application" : "Modifier la pastille de l'application",
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var nameField = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Affichage sur les icônes :", Margin = new Thickness(0, 0, 0, 5) });
        var modeSelector = new ComboBox
        {
            ItemsSource = choices,
            DisplayMemberPath = nameof(ApplicationBadgeModeChoice.Label),
            SelectedItem = choices.First(choice =>
                choice.Mode == (existing?.ApplicationBadgeMode ?? ApplicationBadgeMode.Dot)),
            Padding = new Thickness(6)
        };
        panel.Children.Add(modeSelector);
        panel.Children.Add(new TextBlock
        {
            Text = "Couleur :",
            Margin = new Thickness(0, 12, 0, 5)
        });
        var colorChoices = new[]
        {
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Red, "Rouge"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Orange, "Orange"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Yellow, "Jaune"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Green, "Vert"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Blue, "Bleu"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Purple, "Violet"),
            new ApplicationBadgeColorChoice(ApplicationBadgeColor.Gray, "Gris")
        };
        var colorSelector = new ComboBox
        {
            ItemsSource = colorChoices,
            DisplayMemberPath = nameof(ApplicationBadgeColorChoice.Label),
            SelectedItem = colorChoices.First(choice =>
                choice.Color == (existing?.ApplicationBadgeColor ?? ApplicationBadgeColor.Red)),
            Padding = new Thickness(6)
        };
        panel.Children.Add(colorSelector);
        var countLabel = new TextBlock
        {
            Text = "Compteur (0 masque la pastille) :",
            Margin = new Thickness(0, 12, 0, 5)
        };
        var countField = new TextBox
        {
            Text = existing?.Value ?? "1",
            Padding = new Thickness(6),
            MinWidth = 200
        };
        var countHint = new TextBlock
        {
            Text = TemplateVariableHint,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0)
        };
        var countPanel = new StackPanel { Children = { countLabel, countField, countHint } };
        panel.Children.Add(countPanel);
        void UpdateCountVisibility()
        {
            countPanel.Visibility = modeSelector.SelectedItem is ApplicationBadgeModeChoice
                { Mode: ApplicationBadgeMode.Count }
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        modeSelector.SelectionChanged += (_, _) => UpdateCountVisibility();
        UpdateCountVisibility();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (modeSelector.SelectedItem is ApplicationBadgeModeChoice { Mode: ApplicationBadgeMode.Count } &&
                (string.IsNullOrWhiteSpace(countField.Text) ||
                 (!countField.Text.Contains("{{", StringComparison.Ordinal) &&
                  (!int.TryParse(countField.Text, out var value) || value < 0))))
            {
                MessageBox.Show(dialog, "Le compteur doit être un nombre entier positif ou nul.",
                    "Compteur invalide", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);
        mode = modeSelector;
        count = countField;
        color = colorSelector;
        name = nameField;
        return dialog;
    }

    private static TextBox AddActionNameField(System.Windows.Controls.Panel panel, MacroAction? existing)
    {
        var field = new TextBox
        {
            Text = existing?.Name ?? string.Empty,
            Padding = new Thickness(6),
            MinWidth = 200
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 12)
        };
        if (panel is DockPanel)
            DockPanel.SetDock(row, Dock.Top);
        row.Children.Add(new TextBlock
        {
            Text = "Nom de l'action (facultatif) :",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        row.Children.Add(field);
        panel.Children.Add(row);
        return field;
    }

    private static string? ReadActionName(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void SetActionDialogContent(Window dialog, FrameworkElement fields, StackPanel buttons)
    {
        buttons.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var layout = new DockPanel { Margin = new Thickness(16) };
        layout.Children.Add(buttons);
        layout.Children.Add(fields);
        dialog.Content = layout;
    }

    private static TextBox AddResultVariableField(StackPanel panel, MacroAction? existing)
    {
        panel.Children.Add(new TextBlock
        {
            Text = "Enregistrer le résultat dans une variable (facultatif) :",
            Margin = new Thickness(0, 8, 0, 5)
        });
        var field = new TextBox
        {
            Text = existing?.ResultVariable ?? string.Empty,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(field);
        return field;
    }

    private static string? ReadResultVariable(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private MacroAction? PromptForYesNoAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Question Oui/Non" : "Modifier la question Oui/Non",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Question :", Margin = new Thickness(0, 0, 0, 5) });
        var question = new TextBox
        {
            Text = existing?.Value ?? "Souhaitez-vous continuer ?",
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(question);
        panel.Children.Add(new TextBlock { Text = "Titre de la fenêtre (facultatif) :", Margin = new Thickness(0, 0, 0, 5) });
        var title = new TextBox
        {
            Text = existing?.Target ?? string.Empty,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(title);
        var resultVariable = AddResultVariableField(panel, existing);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(question.Text))
            {
                MessageBox.Show(dialog, "Saisissez une question.", "Question requise",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = MacroActionKind.AskYesNo, Name = ReadActionName(name.Text),
                Value = question.Text, Target = title.Text,
                ResultVariable = ReadResultVariable(resultVariable.Text)
            }
            : null;
    }

    private MacroAction? PromptForNotificationAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Afficher une notification" : "Modifier la notification",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 460 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Titre (facultatif) :", Margin = new Thickness(0, 0, 0, 5) });
        var title = new TextBox
        {
            Text = existing?.Target ?? string.Empty,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock { Text = "Message :", Margin = new Thickness(0, 0, 0, 5) });
        var message = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            Padding = new Thickness(6),
            Height = 90,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(message);
        panel.Children.Add(new TextBlock
        {
            Text = TemplateVariableHint,
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(new TextBlock { Text = "Clé de remplacement (facultatif) :", Margin = new Thickness(0, 0, 0, 5) });
        var notificationKey = new TextBox
        {
            Text = existing?.NotificationKey ?? string.Empty,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 4)
        };
        panel.Children.Add(notificationKey);
        panel.Children.Add(new TextBlock
        {
            Text = "Une notification de même clé remplace la précédente au lieu de s'empiler.",
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(message.Text))
            {
                MessageBox.Show(dialog, "Saisissez le texte de la notification.", "Message requis",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = MacroActionKind.Notify,
                Name = ReadActionName(name.Text),
                Value = message.Text,
                Target = title.Text.Trim(),
                NotificationKey = string.IsNullOrWhiteSpace(notificationKey.Text)
                    ? null
                    : notificationKey.Text.Trim()
            }
            : null;
    }

    private MacroAction? PromptForMessageAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Action de message" : "Modifier l'action de message",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 520,
            Height = 440,
            MinWidth = 440,
            MinHeight = 360,
            ResizeMode = ResizeMode.CanResize
        };
        var panel = new DockPanel();
        var name = AddActionNameField(panel, existing);
        var messageLabel = new TextBlock
        {
            Text = "Message à afficher :",
            Margin = new Thickness(0, 0, 0, 5)
        };
        DockPanel.SetDock(messageLabel, Dock.Top);
        panel.Children.Add(messageLabel);
        var message = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            Padding = new Thickness(6),
            MinHeight = 110,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 6)
        };
        var hint = new TextBlock
        {
            Text = TemplateVariableHint,
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var formatJson = new CheckBox
        {
            Content = "Formater le message en JSON",
            IsChecked = existing?.FormatJson ?? false,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(formatJson, Dock.Bottom);
        panel.Children.Add(formatJson);
        DockPanel.SetDock(hint, Dock.Bottom);
        panel.Children.Add(hint);
        panel.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(message.Text))
            {
                MessageBox.Show(dialog, "Saisissez le message à afficher.", "Message requis",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = MacroActionKind.ShowMessage,
                Name = ReadActionName(name.Text),
                Value = message.Text,
                Target = existing?.Target ?? string.Empty,
                FormatJson = formatJson.IsChecked == true
            }
            : null;
    }

    private sealed record LogLevelChoice(LogLevel Level, string Label);

    private MacroAction? PromptForLogAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Action de journal" : "Modifier l'action de journal",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Texte à ajouter au journal :", Margin = new Thickness(0, 0, 0, 5) });
        var message = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(message);
        panel.Children.Add(new TextBlock { Text = "Niveau :", Margin = new Thickness(0, 0, 0, 5) });
        var levels = new[]
        {
            new LogLevelChoice(LogLevel.Debug, "Debug"),
            new LogLevelChoice(LogLevel.Information, "Information"),
            new LogLevelChoice(LogLevel.Warning, "Avertissement"),
            new LogLevelChoice(LogLevel.Error, "Erreur")
        };
        var selector = new ComboBox
        {
            ItemsSource = levels,
            DisplayMemberPath = nameof(LogLevelChoice.Label),
            SelectedItem = levels.FirstOrDefault(choice => choice.Level == (existing?.LogLevel ?? LogLevel.Information)),
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(selector);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(message.Text) || selector.SelectedItem is not LogLevelChoice)
            {
                MessageBox.Show(dialog, "Saisissez un message et sélectionnez un niveau.",
                    "Journal incomplet", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        if (dialog.ShowDialog() != true || selector.SelectedItem is not LogLevelChoice selected)
            return null;
        return new MacroAction
        {
            Kind = MacroActionKind.Log,
            Name = ReadActionName(name.Text),
            Value = message.Text,
            Target = existing?.Target ?? string.Empty,
            LogLevel = selected.Level == LogLevel.Information ? null : selected.Level
        };
    }

    private MacroAction? PromptForCopyVariableAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Copier vers une variable" : "Modifier la copie de variable",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Valeur source :", Margin = new Thickness(0, 0, 0, 5) });
        var sourceKind = new ComboBox
        {
            ItemsSource = new[] { "Résultat de l'action précédente", "Variable de session" },
            SelectedIndex = string.IsNullOrEmpty(existing?.Value) ? 0 : 1,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(sourceKind);
        panel.Children.Add(new TextBlock { Text = "Nom de la variable source :", Margin = new Thickness(0, 0, 0, 5) });
        var source = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            IsEnabled = sourceKind.SelectedIndex == 1,
            Margin = new Thickness(0, 0, 0, 12)
        };
        sourceKind.SelectionChanged += (_, _) => source.IsEnabled = sourceKind.SelectedIndex == 1;
        panel.Children.Add(source);
        panel.Children.Add(new TextBlock { Text = "Nom de la variable de destination :", Margin = new Thickness(0, 0, 0, 5) });
        var destination = new TextBox
        {
            Text = existing?.Target ?? string.Empty,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(destination);
        panel.Children.Add(new TextBlock
        {
            Text = "Les noms distinguent les majuscules. La destination est remplacée si elle existe.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(destination.Text) ||
                (sourceKind.SelectedIndex == 1 && string.IsNullOrWhiteSpace(source.Text)))
            {
                MessageBox.Show(dialog, "Saisissez les noms de variables requis.", "Nom requis",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);
        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = MacroActionKind.CopyVariable,
                Name = ReadActionName(name.Text),
                Value = sourceKind.SelectedIndex == 0 ? string.Empty : source.Text,
                Target = destination.Text
            }
            : null;
    }

    private MacroAction? PromptForRaiseEventAction(MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = existing is null ? "Déclencher un événement" : "Modifier l'événement déclenché",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 440 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Nom de l'événement :", Margin = new Thickness(0, 0, 0, 5) });
        var eventName = new TextBox
        {
            Text = existing?.Target ?? string.Empty,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(eventName);
        panel.Children.Add(new TextBlock { Text = "Payload (facultatif) :", Margin = new Thickness(0, 0, 0, 5) });
        var payload = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(payload);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(eventName.Text))
            {
                MessageBox.Show(dialog, "Saisissez un nom d'événement.", "Nom requis",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);
        if (dialog.ShowDialog() != true)
            return null;

        return new MacroAction
        {
            Kind = MacroActionKind.RaiseEvent,
            Name = ReadActionName(name.Text),
            Target = eventName.Text.Trim(),
            Value = payload.Text
        };
    }

    private MacroAction? PromptForSystemAction(MacroActionKind kind, MacroAction? existing)
    {
        var dialog = new Window
        {
            Title = SystemActionExecutor.SystemActionName(kind),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 560 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock { Text = "Élément cible :", Margin = new Thickness(0, 0, 0, 5) });
        var choices = GetActivationTargetChoices();
        ActivationTargetKind? existingKind = existing?.Kind is MacroActionKind.ActivateItem or MacroActionKind.DeactivateItem
            ? existing.ActivationTarget
            : existing is null ? null : SystemActionExecutor.GetActivationTargetKind(existing);
        var selector = new ComboBox
        {
            ItemsSource = choices,
            DisplayMemberPath = nameof(ActivationTargetChoice.Label),
            Margin = new Thickness(0, 0, 0, 12),
            SelectedItem = existing is null ? choices.FirstOrDefault() :
                choices.FirstOrDefault(choice => choice.Kind == existingKind && MatchesActivationChoice(choice, existing))
        };
        panel.Children.Add(selector);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            if (selector.SelectedItem is not ActivationTargetChoice)
            {
                MessageBox.Show(dialog, "Sélectionnez un élément cible.",
                    "Cible requise", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);
        if (dialog.ShowDialog() != true || selector.SelectedItem is not ActivationTargetChoice selected)
            return null;

        return new MacroAction
        {
            Kind = kind is MacroActionKind.EnableMacro or MacroActionKind.EnableAction or MacroActionKind.ActivateItem
                ? MacroActionKind.ActivateItem : MacroActionKind.DeactivateItem,
            Name = ReadActionName(name.Text),
            ActivationTarget = selected.Kind,
            Target = selected.Target,
            Value = selected.Value
        };
    }

    private static bool MatchesActivationChoice(ActivationTargetChoice choice, MacroAction action)
    {
        var targetMatches = choice.Kind == ActivationTargetKind.PluginStartup
            ? string.Equals(choice.Target, action.Target, StringComparison.Ordinal)
            : string.Equals(choice.Target, "Startup", StringComparison.OrdinalIgnoreCase)
                ? string.Equals(choice.Target, action.Target, StringComparison.OrdinalIgnoreCase)
                : Guid.TryParse(choice.Target, out var choiceId) &&
                  Guid.TryParse(action.Target, out var targetId) && choiceId == targetId;
        if (!targetMatches)
            return false;
        return choice.Kind switch
        {
            ActivationTargetKind.Event => string.Equals(choice.Value, action.Value, StringComparison.OrdinalIgnoreCase),
            ActivationTargetKind.Action => Guid.TryParse(choice.Value, out var choiceActionId) &&
                                           Guid.TryParse(action.Value, out var actionId) && choiceActionId == actionId,
            _ => true
        };
    }

    private List<ActivationTargetChoice> GetActivationTargetChoices()
    {
        var choices = new List<ActivationTargetChoice>();
        foreach (var group in MacroGroups)
            choices.Add(new(ActivationTargetKind.Group, group.Id.ToString(), string.Empty, $"Groupe : {group.Name}"));
        foreach (var macro in Macros)
        {
            var macroId = macro.Id.ToString();
            choices.Add(new(ActivationTargetKind.Macro, macroId, string.Empty, $"Macro : {macro.Name}"));
            foreach (var macroEvent in macro.EventItems)
                choices.Add(new(ActivationTargetKind.Event, macroId, macroEvent.Name,
                    $"Événement : {macro.Name} — {macroEvent.Name}"));
            foreach (var (action, index) in macro.Actions.Select((action, index) => (action, index)))
                choices.Add(new(ActivationTargetKind.Action, macroId, action.Id.ToString(),
                    $"Action : {macro.Name} — {index + 1}. {SystemActionExecutor.ActionTargetName(action)}"));
        }
        foreach (var (action, index) in StartupActions.Select((action, index) => (action, index)))
            choices.Add(new(ActivationTargetKind.Action, "Startup", action.Id.ToString(),
                $"Action : Démarrage — {index + 1}. {SystemActionExecutor.ActionTargetName(action)}"));
        foreach (var startup in PluginStartups)
            choices.Add(new(ActivationTargetKind.PluginStartup, startup.InstanceId, string.Empty,
                $"Démarrage de plugin : {startup.DisplayName}"));
        return choices;
    }

    private MacroAction? PromptForFlowAction(
        MacroActionKind kind, MacroAction? existing, MacroDefinition? sourceMacro)
    {
        var dialog = new Window
        {
            Title = SystemActionExecutor.SystemActionName(kind),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 480 };
        var name = AddActionNameField(panel, existing);
        ComboBox? modeSelector = null;
        ComboBox? macroSelector = null;
        ComboBox? actionSelector = null;
        ComboBox? comparisonSelector = null;
        TextBox? comparisonValue = null;
        TextBox? ifLeftValue = null;
        var targetLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 5) };

        if (kind == MacroActionKind.Jump)
        {
            panel.Children.Add(new TextBlock { Text = "Type de Jump :", Margin = new Thickness(0, 0, 0, 5) });
            var modeChoices = new[]
            {
                new JumpModeChoice(JumpMode.CallAndStop, "Lancer une macro puis arrêter celle-ci"),
                new JumpModeChoice(JumpMode.CallAndResume, "Lancer une macro puis reprendre celle-ci"),
                new JumpModeChoice(JumpMode.GotoAction, "Sauter à une action de cette macro")
            };
            modeSelector = new ComboBox
            {
                ItemsSource = modeChoices,
                DisplayMemberPath = nameof(JumpModeChoice.Label),
                SelectedItem = modeChoices.First(choice => choice.Mode == (existing?.JumpMode ?? JumpMode.CallAndStop)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            panel.Children.Add(modeSelector);

            var macroChoices = Macros.Select((macro, index) =>
                new SystemMacroChoice(macro, $"{index + 1}. {macro.Name}")).ToArray();
            macroSelector = new ComboBox
            {
                ItemsSource = macroChoices,
                DisplayMemberPath = nameof(SystemMacroChoice.Label),
                SelectedItem = existing is null ? macroChoices.FirstOrDefault() : macroChoices.FirstOrDefault(choice =>
                    Guid.TryParse(existing.Target, out var id) && choice.Macro.Id == id),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var actionChoices = sourceMacro?.Actions.Select((action, index) =>
                new SystemActionChoice(action, $"{index + 1}. {SystemActionExecutor.ActionTargetName(action)}")).ToArray() ?? [];
            actionSelector = new ComboBox
            {
                ItemsSource = actionChoices,
                DisplayMemberPath = nameof(SystemActionChoice.Label),
                SelectedItem = existing is null ? actionChoices.FirstOrDefault() : actionChoices.FirstOrDefault(choice =>
                    Guid.TryParse(existing.Value, out var id) && choice.Action.Id == id),
                Margin = new Thickness(0, 0, 0, 12)
            };
            panel.Children.Add(targetLabel);
            panel.Children.Add(macroSelector);
            panel.Children.Add(actionSelector);

            void UpdateJumpTargets()
            {
                var gotoAction = (modeSelector.SelectedItem as JumpModeChoice)?.Mode == JumpMode.GotoAction;
                targetLabel.Text = gotoAction ? "Action cible dans la macro actuelle :" : "Macro cible :";
                macroSelector.Visibility = gotoAction ? Visibility.Collapsed : Visibility.Visible;
                actionSelector.Visibility = gotoAction ? Visibility.Visible : Visibility.Collapsed;
            }

            modeSelector.SelectionChanged += (_, _) => UpdateJumpTargets();
            UpdateJumpTargets();
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Valeur à tester (vide = résultat de l'action précédente) :",
                Margin = new Thickness(0, 0, 0, 5)
            });
            ifLeftValue = new TextBox
            {
                Text = existing?.IfLeft ?? string.Empty,
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 0, 4)
            };
            panel.Children.Add(ifLeftValue);
            panel.Children.Add(new TextBlock
            {
                Text = "Vide utilise {{$eg.result}} ; les variables sont acceptées.",
                Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(new TextBlock { Text = "Comparaison :", Margin = new Thickness(0, 0, 0, 5) });
            var comparisonChoices = new[]
            {
                new IfComparisonChoice(IfComparison.Equals, "Est égale à"),
                new IfComparisonChoice(IfComparison.Contains, "Contient"),
                new IfComparisonChoice(IfComparison.NotEquals, "Est différente de")
            };
            comparisonSelector = new ComboBox
            {
                ItemsSource = comparisonChoices,
                DisplayMemberPath = nameof(IfComparisonChoice.Label),
                SelectedItem = comparisonChoices.First(choice =>
                    choice.Comparison == (existing?.IfComparison ?? IfComparison.Equals)),
                Margin = new Thickness(0, 0, 0, 8)
            };
            panel.Children.Add(comparisonSelector);
            panel.Children.Add(new TextBlock { Text = "Valeur attendue :", Margin = new Thickness(0, 0, 0, 5) });
            comparisonValue = new TextBox
            {
                Text = existing?.Value ?? string.Empty,
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 0, 6)
            };
            panel.Children.Add(comparisonValue);
            panel.Children.Add(new TextBlock
            {
                Text = TemplateVariableHint,
                Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var resultVariable = kind == MacroActionKind.If ? AddResultVariableField(panel, existing) : null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            var validJumpTarget = kind != MacroActionKind.Jump ||
                ((modeSelector?.SelectedItem as JumpModeChoice)?.Mode == JumpMode.GotoAction
                    ? actionSelector?.SelectedItem is SystemActionChoice
                    : macroSelector?.SelectedItem is SystemMacroChoice);
            if (!validJumpTarget)
            {
                MessageBox.Show(dialog, "Sélectionnez une cible valide pour l'action Jump.",
                    "Cible requise", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        if (dialog.ShowDialog() != true)
            return null;

        if (kind == MacroActionKind.If)
        {
            var comparison = (comparisonSelector?.SelectedItem as IfComparisonChoice)?.Comparison
                ?? throw new InvalidOperationException("La comparaison de l'action If n'est pas sélectionnée.");
            return new MacroAction
            {
                Kind = kind,
                Name = ReadActionName(name.Text),
                IfComparison = comparison,
                IfLeft = string.IsNullOrWhiteSpace(ifLeftValue?.Text) ? null : ifLeftValue.Text,
                Value = comparisonValue?.Text ?? string.Empty,
                ResultVariable = ReadResultVariable(resultVariable?.Text)
            };
        }

        var selectedMode = (modeSelector?.SelectedItem as JumpModeChoice)?.Mode
            ?? throw new InvalidOperationException("Le mode de l'action Jump n'est pas sélectionné.");
        var selectedMacro = macroSelector?.SelectedItem as SystemMacroChoice;
        var selectedAction = actionSelector?.SelectedItem as SystemActionChoice;
        return new MacroAction
        {
            Kind = kind,
            Name = ReadActionName(name.Text),
            JumpMode = selectedMode,
            Target = selectedMode == JumpMode.GotoAction ? string.Empty : selectedMacro!.Macro.Id.ToString(),
            Value = selectedMode == JumpMode.GotoAction ? selectedAction!.Action.Id.ToString() : string.Empty
        };
    }

    private MacroAction? PromptForIfJumpAction(MacroAction? existing, MacroDefinition? sourceMacro)
    {
        var dialog = new Window
        {
            Title = SystemActionExecutor.SystemActionName(MacroActionKind.IfJump),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        var panel = new StackPanel { Width = 540 };
        var name = AddActionNameField(panel, existing);
        panel.Children.Add(new TextBlock
        {
            Text = "Valeur à tester (vide = résultat de l'action précédente) :",
            Margin = new Thickness(0, 0, 0, 5)
        });
        var ifLeftValue = new TextBox
        {
            Text = existing?.IfLeft ?? string.Empty,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 4)
        };
        panel.Children.Add(ifLeftValue);
        panel.Children.Add(new TextBlock
        {
            Text = "Vide utilise {{$eg.result}} ; les variables sont acceptées.",
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        panel.Children.Add(new TextBlock { Text = "Comparaison :", Margin = new Thickness(0, 0, 0, 5) });
        var comparisonChoices = new[]
        {
            new IfComparisonChoice(IfComparison.Equals, "Est égale à"),
            new IfComparisonChoice(IfComparison.Contains, "Contient"),
            new IfComparisonChoice(IfComparison.NotEquals, "Est différente de")
        };
        var comparisonSelector = new ComboBox
        {
            ItemsSource = comparisonChoices,
            DisplayMemberPath = nameof(IfComparisonChoice.Label),
            SelectedItem = comparisonChoices.First(choice =>
                choice.Comparison == (existing?.IfComparison ?? IfComparison.Equals)),
            Margin = new Thickness(0, 0, 0, 8)
        };
        panel.Children.Add(comparisonSelector);
        panel.Children.Add(new TextBlock { Text = "Valeur attendue :", Margin = new Thickness(0, 0, 0, 5) });
        var comparisonValue = new TextBox
        {
            Text = existing?.Value ?? string.Empty,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(comparisonValue);
        panel.Children.Add(new TextBlock
        {
            Text = TemplateVariableHint,
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("MutedTextBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap
        });

        var modeChoices = new[]
        {
            new ConditionalJumpModeChoice(ConditionalJumpMode.GotoAction, "Sauter à une action"),
            new ConditionalJumpModeChoice(ConditionalJumpMode.GotoMacro, "Sauter à une macro"),
            new ConditionalJumpModeChoice(ConditionalJumpMode.Continue, "Continuer à l'action suivante"),
            new ConditionalJumpModeChoice(ConditionalJumpMode.Stop, "Arrêter la macro")
        };
        SystemActionChoice[] actionChoices = sourceMacro is null
            ? []
            : sourceMacro.Actions
                .Where(item => existing is null || item.Id != existing.Id)
                .Select(item => new SystemActionChoice(item,
                    $"{sourceMacro.Actions.IndexOf(item) + 1}. {SystemActionExecutor.ActionTargetName(item)}"))
                .ToArray();
        var macroChoices = Macros.Select((macro, index) =>
            new SystemMacroChoice(macro, $"{index + 1}. {macro.Name}")).ToArray();

        ComboBox CreateModeSelector(ConditionalJumpMode selectedMode) => new()
        {
            ItemsSource = modeChoices,
            DisplayMemberPath = nameof(ConditionalJumpModeChoice.Label),
            SelectedItem = modeChoices.First(choice => choice.Mode == selectedMode),
            Margin = new Thickness(0, 0, 0, 8)
        };
        ComboBox CreateActionSelector(string? target) => new()
        {
            ItemsSource = actionChoices,
            DisplayMemberPath = nameof(SystemActionChoice.Label),
            SelectedItem = actionChoices.FirstOrDefault(choice =>
                Guid.TryParse(target, out var id) && choice.Action.Id == id),
            Margin = new Thickness(0, 0, 0, 8)
        };
        ComboBox CreateMacroSelector(string? target) => new()
        {
            ItemsSource = macroChoices,
            DisplayMemberPath = nameof(SystemMacroChoice.Label),
            SelectedItem = macroChoices.FirstOrDefault(choice =>
                Guid.TryParse(target, out var id) && choice.Macro.Id == id),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var ifModeSelector = CreateModeSelector(existing?.IfBranchMode ?? ConditionalJumpMode.GotoAction);
        var ifTargetSelector = CreateActionSelector(existing?.Target);
        var ifMacroSelector = CreateMacroSelector(existing?.Target);
        var elseModeSelector = CreateModeSelector(existing?.ElseBranchMode ?? ConditionalJumpMode.GotoAction);
        var elseTargetSelector = CreateActionSelector(existing?.ElseTarget);
        var elseMacroSelector = CreateMacroSelector(existing?.ElseTarget);

        panel.Children.Add(new TextBlock
        {
            Text = "Si la condition est vraie :",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 5)
        });
        panel.Children.Add(ifModeSelector);
        panel.Children.Add(ifTargetSelector);
        panel.Children.Add(ifMacroSelector);
        panel.Children.Add(new TextBlock
        {
            Text = "Sinon :",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 5)
        });
        panel.Children.Add(elseModeSelector);
        panel.Children.Add(elseTargetSelector);
        panel.Children.Add(elseMacroSelector);

        void UpdateBranchTargets()
        {
            var ifMode = (ifModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
                ?? ConditionalJumpMode.GotoAction;
            var elseMode = (elseModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
                ?? ConditionalJumpMode.GotoAction;
            ifTargetSelector.Visibility = ifMode == ConditionalJumpMode.GotoAction
                ? Visibility.Visible : Visibility.Collapsed;
            ifMacroSelector.Visibility = ifMode == ConditionalJumpMode.GotoMacro
                ? Visibility.Visible : Visibility.Collapsed;
            elseTargetSelector.Visibility = elseMode == ConditionalJumpMode.GotoAction
                ? Visibility.Visible : Visibility.Collapsed;
            elseMacroSelector.Visibility = elseMode == ConditionalJumpMode.GotoMacro
                ? Visibility.Visible : Visibility.Collapsed;
        }

        ifModeSelector.SelectionChanged += (_, _) => UpdateBranchTargets();
        elseModeSelector.SelectionChanged += (_, _) => UpdateBranchTargets();
        UpdateBranchTargets();

        var resultVariable = AddResultVariableField(panel, existing);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var save = new Button { Content = "Enregistrer", IsDefault = true };
        save.Click += (_, _) =>
        {
            var ifMode = (ifModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
                ?? ConditionalJumpMode.GotoAction;
            var elseMode = (elseModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
                ?? ConditionalJumpMode.GotoAction;
            var invalidIf = ifMode == ConditionalJumpMode.GotoAction
                ? ifTargetSelector.SelectedItem is not SystemActionChoice
                : ifMode == ConditionalJumpMode.GotoMacro &&
                  ifMacroSelector.SelectedItem is not SystemMacroChoice;
            var invalidElse = elseMode == ConditionalJumpMode.GotoAction
                ? elseTargetSelector.SelectedItem is not SystemActionChoice
                : elseMode == ConditionalJumpMode.GotoMacro &&
                  elseMacroSelector.SelectedItem is not SystemMacroChoice;
            if (invalidIf || invalidElse)
            {
                MessageBox.Show(dialog, "Sélectionnez une action ou une macro cible pour chaque branche qui saute.",
                    "Cible requise", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(save);
        SetActionDialogContent(dialog, panel, buttons);

        if (dialog.ShowDialog() != true)
            return null;

        var comparison = (comparisonSelector.SelectedItem as IfComparisonChoice)?.Comparison
            ?? throw new InvalidOperationException("La comparaison de l'action If / Jump n'est pas sélectionnée.");
        var ifMode = (ifModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
            ?? throw new InvalidOperationException("Le mode de la branche If n'est pas sélectionné.");
        var elseMode = (elseModeSelector.SelectedItem as ConditionalJumpModeChoice)?.Mode
            ?? throw new InvalidOperationException("Le mode de la branche Else n'est pas sélectionné.");
        var ifTarget = ifTargetSelector.SelectedItem as SystemActionChoice;
        var elseTarget = elseTargetSelector.SelectedItem as SystemActionChoice;
        var ifMacro = ifMacroSelector.SelectedItem as SystemMacroChoice;
        var elseMacro = elseMacroSelector.SelectedItem as SystemMacroChoice;
        return new MacroAction
        {
            Kind = MacroActionKind.IfJump,
            Name = ReadActionName(name.Text),
            IfComparison = comparison,
            IfLeft = string.IsNullOrWhiteSpace(ifLeftValue.Text) ? null : ifLeftValue.Text,
            ResultVariable = ReadResultVariable(resultVariable.Text),
            Value = comparisonValue.Text,
            IfBranchMode = ifMode == ConditionalJumpMode.GotoAction ? null : ifMode,
            ElseBranchMode = elseMode == ConditionalJumpMode.GotoAction ? null : elseMode,
            Target = ifMode switch
            {
                ConditionalJumpMode.GotoAction => ifTarget?.Action.Id.ToString() ?? string.Empty,
                ConditionalJumpMode.GotoMacro => ifMacro?.Macro.Id.ToString() ?? string.Empty,
                _ => string.Empty
            },
            ElseTarget = elseMode switch
            {
                ConditionalJumpMode.GotoAction => elseTarget?.Action.Id.ToString(),
                ConditionalJumpMode.GotoMacro => elseMacro?.Macro.Id.ToString(),
                _ => null
            }
        };
    }

    private static string AcceptRuntimeStateChange(string cleanConfiguration, SystemActionResult result)
    {
        if (result.PreviousState == result.CurrentState)
            return cleanConfiguration;

        var configuration = JsonSerializer.Deserialize<ConfigurationDocument>(cleanConfiguration, JsonOptions)
            ?? throw new JsonException("La référence de configuration est invalide.");
        var target = SystemActionExecutor.FindActivationTarget(configuration.MacroGroups, configuration.Macros,
            configuration.StartupActions, configuration.PluginStartups, result.Kind, result.Target, result.Value);
        if (target is null || SystemActionExecutor.GetActivationState(target) != result.PreviousState)
            return cleanConfiguration;

        // Preserve a manually changed state in the dirty comparison.
        SystemActionExecutor.SetActivationState(target, result.CurrentState);
        return JsonSerializer.Serialize(configuration, JsonOptions);
    }

    private void RefreshSystemActionDescriptions(IEnumerable<MacroDefinition> macros) =>
        RefreshSystemActionDescriptions(macros, MacroGroups, StartupActions, PluginStartups);

    private static void RefreshSystemActionDescriptions(IEnumerable<MacroDefinition> macros,
        IEnumerable<MacroGroup> groups, IEnumerable<MacroAction> startupActions,
        IEnumerable<PluginStartupConfiguration> startups)
    {
        foreach (var (ownerMacro, action) in macros.SelectMany(macro =>
                     macro.Actions.Select(action => (Owner: macro, Action: action))))
        {
            if (!SystemActionExecutor.IsSystemAction(action.Kind))
                continue;
            try
            {
                if (action.Kind == MacroActionKind.IfJump)
                {
                    var comparison = action.IfComparison switch
                    {
                        IfComparison.Equals => "est égale à",
                        IfComparison.Contains => "contient",
                        IfComparison.NotEquals => "est différente de",
                        _ => "a une comparaison invalide"
                    };
                    string DescribeBranch(ConditionalJumpMode? mode, string? targetId, string branch)
                    {
                        switch (mode ?? ConditionalJumpMode.GotoAction)
                        {
                            case ConditionalJumpMode.Continue:
                                return "continuer";
                            case ConditionalJumpMode.Stop:
                                return "arrêter la macro";
                            case ConditionalJumpMode.GotoAction:
                                var targetAction = MacroNavigation.FindConditionalJumpTargetAction(ownerMacro, targetId, branch);
                                return $"action {ownerMacro.Actions.IndexOf(targetAction) + 1}";
                            case ConditionalJumpMode.GotoMacro:
                                var targetMacro = MacroNavigation.FindSystemTargetMacro(macros, targetId);
                                return $"macro « {targetMacro.Name} »";
                            default:
                                return "mode invalide";
                        }
                    }
                    var leftDescription = string.IsNullOrWhiteSpace(action.IfLeft)
                        ? "valeur précédente"
                        : action.IfLeft;
                    action.SystemDisplayName =
                        $"{SystemActionExecutor.SystemActionName(action.Kind)} — si {leftDescription} {comparison} « {action.Value} » : " +
                        $"{DescribeBranch(action.IfBranchMode, action.Target, "If")} ; sinon : " +
                        $"{DescribeBranch(action.ElseBranchMode, action.ElseTarget, "Else")}";
                    continue;
                }

                if (action.Kind == MacroActionKind.SetApplicationBadge)
                {
                    var colorDescription = action.ApplicationBadgeColor switch
                    {
                        ApplicationBadgeColor.Orange => "orange",
                        ApplicationBadgeColor.Yellow => "jaune",
                        ApplicationBadgeColor.Green => "verte",
                        ApplicationBadgeColor.Blue => "bleue",
                        ApplicationBadgeColor.Purple => "violette",
                        ApplicationBadgeColor.Gray => "grise",
                        _ => "rouge"
                    };
                    action.SystemDisplayName = action.ApplicationBadgeMode switch
                    {
                        ApplicationBadgeMode.Dot => $"{SystemActionExecutor.SystemActionName(action.Kind)} — pastille {colorDescription}",
                        ApplicationBadgeMode.Count => $"{SystemActionExecutor.SystemActionName(action.Kind)} — compteur {colorDescription} « {action.Value} »",
                        ApplicationBadgeMode.Clear => $"{SystemActionExecutor.SystemActionName(action.Kind)} — masquer",
                        _ => $"{SystemActionExecutor.SystemActionName(action.Kind)} — mode absent"
                    };
                    continue;
                }

                if (action.Kind == MacroActionKind.If)
                {
                    var comparison = action.IfComparison switch
                    {
                        IfComparison.Equals => "est égale à",
                        IfComparison.Contains => "contient",
                        IfComparison.NotEquals => "est différente de",
                        _ => "a une comparaison invalide"
                    };
                    var leftDescription = string.IsNullOrWhiteSpace(action.IfLeft)
                        ? "valeur précédente"
                        : action.IfLeft;
                    action.SystemDisplayName = $"{SystemActionExecutor.SystemActionName(action.Kind)} — {leftDescription} {comparison} « {action.Value} »";
                    continue;
                }

                if (action.Kind == MacroActionKind.Jump)
                {
                    if (action.JumpMode == JumpMode.GotoAction)
                    {
                        var targetAction = MacroNavigation.FindJumpTargetAction(ownerMacro, action);
                        action.SystemDisplayName =
                            $"{SystemActionExecutor.SystemActionName(action.Kind)} — action {ownerMacro.Actions.IndexOf(targetAction) + 1} de « {ownerMacro.Name} »";
                    }
                    else
                    {
                        var targetMacro = MacroNavigation.FindSystemTargetMacro(macros, action);
                        var behavior = action.JumpMode switch
                        {
                            JumpMode.CallAndStop => "appeler et arrêter",
                            JumpMode.CallAndResume => "appeler puis reprendre",
                            _ => "mode invalide"
                        };
                        action.SystemDisplayName = $"{SystemActionExecutor.SystemActionName(action.Kind)} — {behavior} « {targetMacro.Name} »";
                    }
                    continue;
                }

                var target = SystemActionExecutor.FindActivationTarget(groups, macros, startupActions, startups,
                    SystemActionExecutor.GetActivationTargetKind(action), action.Target, action.Value)
                    ?? throw new InvalidOperationException("L'élément cible est introuvable.");
                action.SystemDisplayName = $"{SystemActionExecutor.SystemActionName(action.Kind)} : {SystemActionExecutor.ActivationTargetName(target)}";
            }
            catch (InvalidOperationException)
            {
                action.SystemDisplayName = $"{SystemActionExecutor.SystemActionName(action.Kind)} : cible introuvable";
            }
        }
    }

    private void RemoveAction_Click(object sender, RoutedEventArgs e)
    {
        if (ConfigurationTree.SelectedItem is not MacroAction action)
            return;

        var macro = Macros.FirstOrDefault(item => item.Actions.Contains(action)) ??
                    (StartupActions.Contains(action) ? _startupMacro : null);
        if (macro is null)
            return;

        if (MessageBox.Show(this, $"Supprimer l'action « {action.DisplayName} » de « {macro.Name} » ?",
                "Confirmation", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        macro.Actions.Remove(action);
        RefreshPluginDescriptions(Macros);
        RefreshSystemActionDescriptions(Macros.Append(_startupMacro));
        if (ReferenceEquals(macro, _startupMacro))
            SelectStartupSection();
        else
            SelectTreeItem(macro);
        WriteLog($"Action supprimée de « {macro.Name} ».");
    }

    private MacroAction? ConfigurePluginAction(
        string pluginId, string actionId, MacroAction? existing, string? instanceId = null)
    {
        var plugin = _pluginRuntime.Find(pluginId);
        if (plugin is null)
        {
            MessageBox.Show(this, $"Plugin introuvable : {pluginId}", "Plugin indisponible",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }

        try
        {
            var supportsResultVariable = plugin.Actions.Any(descriptor =>
                string.Equals(descriptor.Id, actionId, StringComparison.Ordinal) && descriptor.SupportsResultVariable);
            var variableUi = supportsResultVariable
                ? new ResultVariablePluginUserInterface(new PluginUserInterface(this), existing?.ResultVariable)
                : null;
            IPluginUserInterface pluginUi = variableUi is not null
                ? variableUi
                : new PluginUserInterface(this);
            var actionNameUi = new ActionNamePluginUserInterface(pluginUi, existing?.Name);
            var host = new PluginHost(this, CreateActionContext(_sessionCancellation.Token), userInterface: actionNameUi);
            var provider = plugin as IPluginInstanceProvider;
            instanceId = existing?.InstanceId ?? instanceId;
            PluginActionData? data;
            if (provider is not null && provider.RequiresInstance(actionId))
            {
                if (string.IsNullOrEmpty(instanceId))
                    throw new InvalidOperationException("Ajoutez d'abord une configuration de démarrage pour ce plugin.");
                var configuration = FindInstanceConfiguration(plugin, provider, instanceId);
                data = provider.ConfigureInstanceAction(actionId,
                    existing is null ? null : ToPluginData(existing), ToPluginData(configuration), host);
            }
            else
            {
                data = plugin.ConfigureAction(actionId, existing is null ? null : ToPluginData(existing), host);
            }
            if (data is null)
                return null;
            if (!string.Equals(data.ActionId, actionId, StringComparison.Ordinal))
                throw new InvalidOperationException("Le plugin a retourné un type d'action inattendu.");
            if (!actionNameUi.EnsureDialogShown())
                return null;
            return new MacroAction
            {
                Kind = MacroActionKind.Plugin,
                PluginId = plugin.Id,
                ActionId = data.ActionId,
                Value = data.Value,
                Target = data.Target,
                InstanceId = instanceId,
                Name = actionNameUi.Name,
                ResultVariable = variableUi?.ResultVariable ?? (supportsResultVariable ? null : existing?.ResultVariable),
                PluginDisplayName = plugin.DescribeAction(data)
            };
        }
        catch (Exception exception)
        {
            WriteLog($"Erreur de configuration du plugin {pluginId} : {exception.Message}", LogLevel.Error);
            MessageBox.Show(this, exception.Message, "Erreur de plugin", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    private PluginActionData ResolvePluginAction(IPlugin plugin, MacroAction action)
    {
        var data = ToPluginData(action);
        if (plugin is IPluginInstanceProvider provider && provider.RequiresInstance(action.ActionId) &&
            !string.IsNullOrEmpty(action.InstanceId))
        {
            var configuration = FindInstanceConfiguration(plugin, provider, action.InstanceId);
            return provider.BindInstance(data, ToPluginData(configuration));
        }
        return data;
    }

    private void EnsurePluginActionEnabled(IPlugin plugin, MacroAction action)
    {
        if (plugin is IPluginInstanceProvider provider && provider.RequiresInstance(action.ActionId) &&
            !string.IsNullOrEmpty(action.InstanceId))
        {
            if (!FindInstanceConfiguration(plugin, provider, action.InstanceId).IsEnabled)
                throw new InvalidOperationException($"Le démarrage associé au plugin {plugin.Name} est désactivé.");
            return;
        }

        var configurations = PluginStartups.Where(configuration =>
            string.Equals(configuration.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (configurations.Length > 0 && configurations.All(configuration => !configuration.IsEnabled))
            throw new InvalidOperationException($"Le plugin {plugin.Name} est désactivé.");
    }


    /// <summary>
    /// Vérifie qu'une action de plugin peut s'exécuter hors d'une macro. Les actions liées a un
    /// démarrage exigent l'instance choisie dans la ligne de macro : elles sont refusées ici.
    /// </summary>
    private void EnsurePluginActionEnabled(IPlugin plugin, string actionId)
    {
        if (plugin is IPluginInstanceProvider provider && provider.RequiresInstance(actionId))
            throw new InvalidOperationException(
                $"L'action {plugin.Name}/{actionId} dépend d'un démarrage : ajoutez-la à une macro " +
                "pour choisir l'instance.");
        var configurations = PluginStartups.Where(configuration =>
            string.Equals(configuration.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (configurations.Length > 0 && configurations.All(configuration => !configuration.IsEnabled))
            throw new InvalidOperationException($"Le plugin {plugin.Name} est désactivé.");
    }

    private void RefreshPluginDescriptions(IEnumerable<MacroDefinition> macros)
    {
        foreach (var action in macros.SelectMany(macro => macro.Actions).Concat(StartupActions)
                     .Where(action => action.Kind == MacroActionKind.Plugin))
        {
            var plugin = _pluginRuntime.Find(action.PluginId);
            if (plugin is null)
                continue;
            try
            {
                action.PluginDisplayName = plugin.DescribeAction(ResolvePluginAction(plugin, action));
                if (plugin is IPluginInstanceProvider provider && provider.RequiresInstance(action.ActionId) &&
                    !string.IsNullOrEmpty(action.InstanceId))
                {
                    var configuration = FindInstanceConfiguration(plugin, provider, action.InstanceId);
                    action.PluginDisplayName += $" ({provider.GetInstanceName(ToPluginData(configuration))})";
                }
            }
            catch (Exception exception)
            {
                action.PluginDisplayName = $"{action.PluginId} — {action.ActionId} : configuration indisponible";
                WriteLog($"Impossible d'afficher l'action {action.PluginId}/{action.ActionId} : {exception.Message}", LogLevel.Error);
            }
        }
    }

    internal void EditActionItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MacroAction action })
        {
            var macro = Macros.FirstOrDefault(item => item.Actions.Contains(action));
            if (macro is not null)
                SelectTreeItem(macro, action);
            else if (StartupActions.Contains(action))
                SelectStartupActionItem(action);
            EditAction_Click(sender, e);
        }
    }

    internal void RemoveActionItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MacroAction action })
        {
            var macro = Macros.FirstOrDefault(item => item.Actions.Contains(action));
            if (macro is not null)
                SelectTreeItem(macro, action);
            else if (StartupActions.Contains(action))
                SelectStartupActionItem(action);
            RemoveAction_Click(sender, e);
        }
    }
    private static string? FormatActionResult(object? result) => MacroValueFormatter.Format(result);

    private MacroAction? PromptForScript(MacroAction? existing)
    {
        var editor = new PowerShellScriptEditor
        {
            Text = existing?.Value ??
                   "# Exemple : écrire dans le journal\nWrite-Output 'Bonjour depuis PowerShell'",
            MinHeight = 140
        };

        var dialog = new Window
        {
            Title = "Script PowerShell",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 760,
            Height = 650,
            MinWidth = 680,
            MinHeight = 450
        };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var warning = new TextBlock
        {
            Text = "Le script et son test s'exécutent avec les droits de l'application et peuvent modifier la session. N'utilisez que du code de confiance.",
            Foreground = EventGhostDotNet.Theme.AppTheme.GetBrush("ErrorTextBrush", Brushes.DarkRed),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(warning, Dock.Top);
        panel.Children.Add(warning);
        var nameLabel = new TextBlock
        {
            Text = "Nom de l'action (facultatif) :",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var name = new TextBox
        {
            Text = existing?.Name ?? string.Empty,
            Padding = new Thickness(6),
            MinWidth = 320
        };
        var namePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 12)
        };
        namePanel.Children.Add(nameLabel);
        namePanel.Children.Add(name);
        DockPanel.SetDock(namePanel, Dock.Top);
        panel.Children.Add(namePanel);
        var resultVariablePanel = new StackPanel();
        var resultVariable = AddResultVariableField(resultVariablePanel, existing);
        DockPanel.SetDock(resultVariablePanel, Dock.Top);
        panel.Children.Add(resultVariablePanel);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var cancel = new Button { Content = "Annuler", IsCancel = true };
        var test = new Button { Content = "Tester", Margin = new Thickness(0, 0, 8, 0) };
        var add = new Button
        {
            Content = existing is null ? "Ajouter le script" : "Enregistrer le script",
            IsDefault = true
        };
        add.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(editor.Text))
            {
                MessageBox.Show(dialog, "Le script ne peut pas être vide.", "Script vide",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            dialog.DialogResult = true;
        };
        buttons.Children.Add(test);
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        panel.Children.Add(buttons);
        var unlimitedExecution = new CheckBox
        {
            Content = "Autoriser une exécution sans limite de temps (sinon 30 secondes)",
            IsChecked = existing?.UnlimitedExecution ?? false,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(unlimitedExecution, Dock.Bottom);
        panel.Children.Add(unlimitedExecution);
        var useWindowsPowerShell = new CheckBox
        {
            Content = "Utiliser Windows PowerShell 5.1 (compatibilité, au lieu de PowerShell 7)",
            IsChecked = existing?.UseWindowsPowerShell ?? false,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(useWindowsPowerShell, Dock.Bottom);
        panel.Children.Add(useWindowsPowerShell);
        var testOutput = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 110,
            Margin = new Thickness(0, 5, 0, 0)
        };
        var testOutputExpander = new Expander
        {
            Header = "Journal du test",
            Content = testOutput,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(testOutputExpander, Dock.Bottom);
        panel.Children.Add(testOutputExpander);
        void AppendTestLog(string message, LogLevel level)
        {
            if (!dialog.IsVisible)
                return;
            const int maximumCharacters = 200_000;
            var line = $"[{level}] {message}{Environment.NewLine}";
            if (testOutput.Text.Length + line.Length > maximumCharacters)
            {
                testOutput.Text = "[Journal du test tronqué ; le journal principal conserve les entrées.]"
                    + Environment.NewLine;
                if (line.Length > maximumCharacters)
                    line = line[..maximumCharacters];
            }
            testOutput.AppendText(line);
            testOutput.ScrollToEnd();
        }

        CancellationTokenSource? activeTest = null;
        dialog.Closed += (_, _) => activeTest?.Cancel();
        test.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(editor.Text))
            {
                MessageBox.Show(dialog, "Le script ne peut pas être vide.", "Script vide",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var script = editor.Text;
            var unlimited = unlimitedExecution.IsChecked == true;
            var useWindows = useWindowsPowerShell.IsChecked == true;
            var destination = ReadResultVariable(resultVariable.Text);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionCancellation.Token);
            activeTest = cancellation;
            var token = cancellation.Token;
            var context = CreateActionContext(token, logIndentLevel: 1, logObserver: AppendTestLog);
            test.IsEnabled = false;
            testOutput.Clear();
            testOutputExpander.IsExpanded = true;
            AppendTestLog("Test en attente dans la file d'exécution.", LogLevel.Information);
            PostLog("Test PowerShell demandé depuis l'éditeur.");
            var started = false;
            try
            {
                await _macroExecutionQueue.EnqueueAsync(async () =>
                {
                    started = true;
                    context.Log("Début du test PowerShell.");
                    try
                    {
                        var execution = RunPowerShellAsync(script, unlimited, useWindows, context, token);
                        _activeMacroExecutions.Add(execution);
                        try
                        {
                            await execution;
                            if (destination is not null)
                            {
                                token.ThrowIfCancellationRequested();
                                ((IMacroExecutionHost)this).CopySessionVariable(string.Empty, destination, context.Result);
                            }
                        }
                        finally
                        {
                            _activeMacroExecutions.Remove(execution);
                        }
                        context.Log("Test PowerShell terminé.");
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        context.Log("Test PowerShell annulé.", LogLevel.Warning);
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or IOException or
                                                       JsonException or TimeoutException or UnauthorizedAccessException or
                                                       System.ComponentModel.Win32Exception or System.Security.SecurityException)
                    {
                        context.Log($"Erreur du test PowerShell : {exception.Message}", LogLevel.Error);
                    }
                }, token);
                if (!started && token.IsCancellationRequested)
                {
                    PostLog("Test PowerShell annulé avant son exécution.");
                    AppendTestLog("Test annulé avant son exécution.", LogLevel.Warning);
                }
            }
            finally
            {
                activeTest = null;
                if (dialog.IsVisible)
                    test.IsEnabled = true;
            }
        };
        panel.Children.Add(editor);
        dialog.Content = panel;
        dialog.Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
                name.Focus();
            else
                editor.FocusEditor();
        };

        return dialog.ShowDialog() == true
            ? new MacroAction
            {
                Kind = MacroActionKind.PowerShell,
                Name = ReadActionName(name.Text),
                Value = editor.Text,
                Target = existing?.Target ?? string.Empty,
                ResultVariable = ReadResultVariable(resultVariable.Text),
                UnlimitedExecution = unlimitedExecution.IsChecked == true,
                UseWindowsPowerShell = useWindowsPowerShell.IsChecked == true
            }
            : null;
    }

    private string ResolvePowerShellExecutable(bool useWindowsPowerShell, MacroExecutionContext context)
    {
        var windowsPowerShellPath = PowerShellExecutables.WindowsPowerShellPath;
        if (useWindowsPowerShell)
        {
            if (!File.Exists(windowsPowerShellPath))
                throw new InvalidOperationException(
                    $"Windows PowerShell 5.1 est introuvable : {windowsPowerShellPath}");
            return windowsPowerShellPath;
        }

        var detected = PowerShellExecutables.FindPowerShell7(_powerShellPath);
        if (detected is not null)
        {
            context.Log($"PowerShell : {detected}", LogLevel.Debug);
            return detected;
        }

        if (!File.Exists(windowsPowerShellPath))
            throw new InvalidOperationException(
                "PowerShell 7 est introuvable et Windows PowerShell 5.1 n'est pas disponible. " +
                "Installez PowerShell 7 ou configurez son chemin dans Fichier > Préférences PowerShell.");

        if (!_powerShellFallbackWarned)
        {
            _powerShellFallbackWarned = true;
            var reason = string.IsNullOrWhiteSpace(_powerShellPath)
                ? "PowerShell 7 est introuvable"
                : $"Le chemin PowerShell 7 configuré est introuvable ({_powerShellPath})";
            context.Log(
                $"{reason} ; repli sur Windows PowerShell 5.1. Installez PowerShell 7 ou configurez " +
                "son chemin dans Fichier > Préférences PowerShell.", LogLevel.Warning);
        }
        return windowsPowerShellPath;
    }

    private async Task RunPowerShellAsync(
        string script, bool unlimitedExecution, bool useWindowsPowerShell,
        MacroExecutionContext context, CancellationToken cancellationToken)
    {
        var executable = ResolvePowerShellExecutable(useWindowsPowerShell, context);
        var markerPrefix = $"__EGDN_{Guid.NewGuid():N}_";
        var logMarker = $"{markerPrefix}LOG:";
        var eventMarker = $"{markerPrefix}EVENT:";
        var resultMarker = $"{markerPrefix}RESULT:";
        var requestMarker = $"{markerPrefix}REQUEST:";
        var triggerEvent = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(context.Event)));
        var result = context.Result;
        string initialResult;
        if (result is string initialValue)
        {
            initialResult =
                $"[System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{EncodeBase64(initialValue)}'))";
        }
        else if (result is null)
        {
            initialResult = "$null";
        }
        else
        {
            string resultJson;
            try
            {
                resultJson = JsonSerializer.Serialize(result);
            }
            catch (NotSupportedException exception)
            {
                throw new InvalidOperationException("Le résultat précédent ne peut pas être transmis à PowerShell.", exception);
            }
            var encodedResult = EncodeBase64(resultJson);
            initialResult =
                "$(" +
                $"$__egInitialResultJson = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedResult}')); " +
                "if ($PSVersionTable.PSVersion.Major -ge 7) { ConvertFrom-Json -InputObject $__egInitialResultJson -NoEnumerate -ErrorAction Stop } " +
                "else { $__egInitialResult = ConvertFrom-Json -InputObject $__egInitialResultJson -ErrorAction Stop; " +
                "if ($__egInitialResult -is [array]) { ,@($__egInitialResult) } else { $__egInitialResult } })";
        }
        var wrappedScript = $$"""
            $__egEventJson = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{triggerEvent}}'))
            $eg = [pscustomobject]@{ Result = {{initialResult}}; Event = (ConvertFrom-Json -InputObject $__egEventJson) }
            $eg | Add-Member -MemberType ScriptMethod -Name Log -Value {
                param([object]$Message, [ValidateSet('Debug', 'Information', 'Warning', 'Error')][string]$Level = 'Information')
                $json = ConvertTo-Json -InputObject @{ Message = [string]$Message; Level = $Level } -Compress
                $payload = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json))
                [Console]::Out.WriteLine('{{logMarker}}' + $payload)
            }
            $eg | Add-Member -MemberType ScriptMethod -Name SetResult -Value {
                param([object]$Value)
                $this.Result = $Value
            }
            $eg | Add-Member -MemberType ScriptMethod -Name RaiseEvent -Value {
                param([string]$Name, [AllowNull()][string]$Payload)
                $json = ConvertTo-Json -InputObject @{ Name = $Name; Payload = $Payload } -Compress
                $encoded = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json))
                [Console]::Out.WriteLine('{{eventMarker}}' + $encoded)
            }
            $eg | Add-Member -MemberType ScriptMethod -Name InvokeHost -Value {
                param([string]$Operation, [string]$Name, [AllowNull()][object]$Value, [AllowNull()][object]$Key = $null)
                $json = ConvertTo-Json -InputObject @{ Operation = $Operation; Name = $Name; Value = $Value; Key = $Key } -Compress -Depth 100 -ErrorAction Stop
                $encoded = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json))
                [Console]::Out.WriteLine('{{requestMarker}}' + $encoded)
                $reply = [Console]::In.ReadLine()
                if ($null -eq $reply) { throw "La connexion au contexte EventGhost est fermée." }
                $responseJson = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($reply))
                $response = ConvertFrom-Json -InputObject $responseJson -ErrorAction Stop
                if (-not $response.Ok) { throw $response.Error }
                return ,$response.Value
            }
            $eg | Add-Member -MemberType ScriptMethod -Name GetVariable -Value {
                param([string]$Name)
                return ,($this.InvokeHost('Get', $Name, $null))
            }
            $eg | Add-Member -MemberType ScriptMethod -Name HasVariable -Value {
                param([string]$Name)
                return $this.InvokeHost('Has', $Name, $null)
            }
            $eg | Add-Member -MemberType ScriptMethod -Name SetVariable -Value {
                param([string]$Name, [AllowNull()][object]$Value)
                $null = $this.InvokeHost('Set', $Name, $Value)
            }
            $eg | Add-Member -MemberType ScriptMethod -Name ExchangeVariable -Value {
                param([string]$Name, [AllowNull()][object]$Value)
                return ,($this.InvokeHost('Exchange', $Name, $Value))
            }
            $eg | Add-Member -MemberType ScriptMethod -Name RemoveVariable -Value {
                param([string]$Name)
                return $this.InvokeHost('Remove', $Name, $null)
            }
            Add-Type -ErrorAction Stop -TypeDefinition @'
            using System;
            using System.Dynamic;

            public sealed class EventGhostSessionVariables : DynamicObject
            {
                private readonly Func<string, object> get;
                private readonly Action<string, object> set;
                private readonly Func<string> dump;

                public EventGhostSessionVariables(Func<string, object> get, Action<string, object> set, Func<string> dump)
                {
                    this.get = get;
                    this.set = set;
                    this.dump = dump;
                }

                public override string ToString() { return dump(); }

                public override bool TryGetMember(GetMemberBinder binder, out object result)
                {
                    result = get(binder.Name);
                    return true;
                }

                public override bool TrySetMember(SetMemberBinder binder, object value)
                {
                    set(binder.Name, value);
                    return true;
                }

                public override bool TryGetIndex(GetIndexBinder binder, object[] indexes, out object result)
                {
                    if (indexes.Length == 1 && indexes[0] is string)
                    {
                        result = get((string)indexes[0]);
                        return true;
                    }
                    result = null;
                    return false;
                }

                public override bool TrySetIndex(SetIndexBinder binder, object[] indexes, object value)
                {
                    if (indexes.Length == 1 && indexes[0] is string)
                    {
                        set((string)indexes[0], value);
                        return true;
                    }
                    return false;
                }
            }

            public sealed class EventGhostSecrets : DynamicObject
            {
                private readonly Func<string, object> get;

                public EventGhostSecrets(Func<string, object> get) { this.get = get; }
                public override string ToString() { return "[masqué]"; }
                public override bool TryGetMember(GetMemberBinder binder, out object result)
                {
                    result = get(binder.Name);
                    return true;
                }
                public override bool TryGetIndex(GetIndexBinder binder, object[] indexes, out object result)
                {
                    if (indexes.Length == 1 && indexes[0] is string)
                    {
                        result = get((string)indexes[0]);
                        return true;
                    }
                    result = null;
                    return false;
                }
            }
            '@
            $__egVariableGet = { param($Name) return ,($eg.GetVariable($Name)) }.GetNewClosure()
            $__egVariableSet = { param($Name, $Value) $eg.SetVariable($Name, $Value) }.GetNewClosure()
            $__egVariableDump = { return $eg.InvokeHost('Dump', 'Variables', $null) }.GetNewClosure()
            $eg | Add-Member -MemberType NoteProperty -Name Variable -Value (
                [EventGhostSessionVariables]::new(
                    [Func[string, object]]$__egVariableGet, [Action[string, object]]$__egVariableSet,
                    [Func[string]]$__egVariableDump))
            $__egSecretGet = { param($Name) return ,($eg.InvokeHost('GetSecret', $Name, $null)) }.GetNewClosure()
            $eg | Add-Member -MemberType NoteProperty -Name Secret -Value (
                [EventGhostSecrets]::new([Func[string, object]]$__egSecretGet))
            $eg | Add-Member -Force -MemberType ScriptMethod -Name ToString -Value {
                $resultJson = if ($null -eq $this.Result) { 'null' } else {
                    ConvertTo-Json -InputObject $this.Result -Compress -Depth 100 -ErrorAction Stop
                }
                $eventJson = if ($null -eq $this.Event) { 'null' } else {
                    ConvertTo-Json -InputObject $this.Event -Compress -Depth 100 -ErrorAction Stop
                }
                return '{"Result":' + $resultJson + ',"Event":' + $eventJson +
                    ',"Variable":' + $this.Variable.ToString() + ',"Secret":"[masqué]"}'
            }
            $eg | Add-Member -MemberType ScriptMethod -Name Notify -Value {
                param([string]$Title, [string]$Message, [AllowNull()][object]$Key = $null)
                if ($null -ne $Key -and $Key -isnot [string]) {
                    throw "La clé de notification doit être une chaîne."
                }
                $null = $this.InvokeHost('Notify', $Title, $Message, $Key)
            }
            $eg | Add-Member -MemberType ScriptMethod -Name RunAction -Value {
                param([string]$Plugin, [string]$ActionId, [AllowNull()][object]$Value = $null,
                      [AllowNull()][string]$Target = '')
                if ([string]::IsNullOrWhiteSpace($Plugin) -or [string]::IsNullOrWhiteSpace($ActionId)) {
                    throw "Le nom du plugin et l'identifiant de l'action sont obligatoires."
                }
                $payload = @{ ActionId = $ActionId; Value = $Value; Target = [string]$Target }
                return ,($this.InvokeHost('Action', $Plugin, $payload))
            }
            try {
            {{script}}
            } finally {
                if ($null -eq $eg.Result) {
                    $__egResultJson = 'null'
                } else {
                    $__egResultJson = ConvertTo-Json -InputObject $eg.Result -Compress -Depth 100
                }
                $__egResultPayload = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes([string]$__egResultJson))
                [Console]::Out.WriteLine('{{resultMarker}}' + $__egResultPayload)
            }
            """;
        var scriptPath = Path.Combine(Path.GetTempPath(), $"EventGhostDotNet-{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(scriptPath, wrappedScript, new System.Text.UTF8Encoding(true));
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            var escapedScriptPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
            startInfo.ArgumentList.Add(
                "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); " +
                $"try {{ & '{escapedScriptPath}'; " +
                "if (-not $?) { if ($null -eq $LASTEXITCODE -or $LASTEXITCODE -eq 0) { exit 1 }; exit $LASTEXITCODE } " +
                "} catch { Write-Error -ErrorRecord $_ -ErrorAction Continue; exit 1 }");

            Process? startedProcess;
            try
            {
                startedProcess = Process.Start(startInfo);
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode is 2 or 3)
            {
                throw new InvalidOperationException(
                    $"Impossible de démarrer PowerShell ({executable}) : {exception.Message}", exception);
            }
            using var process = startedProcess
                ?? throw new InvalidOperationException("Impossible de démarrer PowerShell.");
            var outputTask = ReadPowerShellOutputAsync(
                process.StandardOutput, process.StandardInput, context, logMarker, eventMarker, resultMarker, requestMarker);
            var errorTask = process.StandardError.ReadToEndAsync();

            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (!unlimitedExecution)
                linkedCancellation.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var exitTask = process.WaitForExitAsync(linkedCancellation.Token);
                if (await Task.WhenAny(exitTask, outputTask) == outputTask && outputTask.IsFaulted)
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                    await outputTask;
                }
                await exitTask;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                try
                {
                    await outputTask;
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    context.Log($"Communication PowerShell interrompue : {exception.Message}", LogLevel.Warning);
                }
                _ = await errorTask;
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new TimeoutException("Le script PowerShell a dépassé la limite de 30 secondes.");
            }

            await outputTask;
            var errors = await errorTask;
            var errorLines = string.IsNullOrWhiteSpace(errors)
                ? Array.Empty<string>()
                : errors.Split([Environment.NewLine], StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in errorLines)
                context.Log($"PowerShell stderr : {line}", LogLevel.Warning);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(errorLines.Length == 0
                    ? $"PowerShell s'est terminé avec le code {process.ExitCode}."
                    : $"PowerShell s'est terminé avec le code {process.ExitCode} : {errorLines[0]}");
        }
        finally
        {
            File.Delete(scriptPath);
        }
    }

    private async Task ReadPowerShellOutputAsync(
        StreamReader output, StreamWriter input, MacroExecutionContext context,
        string logMarker, string eventMarker, string resultMarker, string requestMarker)
    {
        while (await output.ReadLineAsync() is { } line)
        {
            if (line.StartsWith(logMarker, StringComparison.Ordinal))
            {
                using var logJson = JsonDocument.Parse(DecodePowerShellPayload(line[logMarker.Length..]));
                var message = logJson.RootElement.GetProperty("Message").GetString()
                    ?? throw new JsonException("Le message de journal PowerShell est invalide.");
                var levelName = logJson.RootElement.GetProperty("Level").GetString();
                if (!Enum.GetNames<LogLevel>().Contains(levelName, StringComparer.OrdinalIgnoreCase) ||
                    !Enum.TryParse<LogLevel>(levelName, true, out var level))
                    throw new JsonException("Le niveau de journal PowerShell est invalide.");
                context.Log(message, level);
            }

            else if (line.StartsWith(eventMarker, StringComparison.Ordinal))
            {
                using var eventJson = JsonDocument.Parse(DecodePowerShellPayload(line[eventMarker.Length..]));
                var name = eventJson.RootElement.GetProperty("Name").GetString();
                var payload = eventJson.RootElement.GetProperty("Payload");
                if (string.IsNullOrWhiteSpace(name))
                    throw new JsonException("Le script a tenté d'émettre un événement sans nom.");
                context.RaiseEvent(name, payload.ValueKind == JsonValueKind.Null ? null : payload.GetString());
            }
            else if (line.StartsWith(resultMarker, StringComparison.Ordinal))
            {
                using var resultJson = JsonDocument.Parse(DecodePowerShellPayload(line[resultMarker.Length..]));
                context.Result = resultJson.RootElement.ValueKind == JsonValueKind.Null
                    ? null
                    : resultJson.RootElement.Clone();
            }
            else if (line.StartsWith(requestMarker, StringComparison.Ordinal))
            {
                object response;
                try
                {
                    using var request = JsonDocument.Parse(DecodePowerShellPayload(line[requestMarker.Length..]));
                    var value = await ExecuteScriptRequestAsync(context, request.RootElement);
                    response = new { Ok = true, Value = value, Error = (string?)null };
                }
                catch (Exception exception) when (exception is JsonException or InvalidOperationException or
                                                   ArgumentException or KeyNotFoundException or IOException or
                                                   UnauthorizedAccessException)
                {
                    response = new { Ok = false, Value = (object?)null, Error = exception.Message };
                }
                var json = JsonSerializer.Serialize(response);
                var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
                await input.WriteLineAsync(encoded);
                await input.FlushAsync();
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                context.Log($"PowerShell : {line}");
            }
        }
    }

    private static string EncodeBase64(string value) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));

    private static string DecodePowerShellPayload(string payload)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("Le protocole de communication du script PowerShell est invalide.", exception);
        }
    }

    private ActionChoice? PromptForActionKind()
    {
        var choices = new List<ActionChoice>
        {
            new(MacroActionKind.Log, "Journaliser"),
            new(MacroActionKind.Delay, "Attendre"),
            new(MacroActionKind.Beep, "Signal sonore"),
            new(MacroActionKind.ShowMessage, "Afficher un message"),
            new(MacroActionKind.Notify, "Afficher une notification"),
            new(MacroActionKind.AskYesNo, "Question Oui/Non"),
            new(MacroActionKind.Stop, "Arrêter la macro"),
            new(MacroActionKind.OpenUrl, "Ouvrir une URL"),
            new(MacroActionKind.PowerShell, "Script PowerShell"),
            new(MacroActionKind.CopyVariable, "Copier vers une variable"),
            new(MacroActionKind.ActivateItem, "Activer un élément"),
            new(MacroActionKind.DeactivateItem, "Désactiver un élément"),
            new(MacroActionKind.Jump, "Jump"),
            new(MacroActionKind.If, "If"),
            new(MacroActionKind.IfJump, "If / Jump / Else Jump"),
            new(MacroActionKind.RaiseEvent, "Déclencher un événement"),
            new(MacroActionKind.SetApplicationBadge, "Définir la pastille de l'application")
        };
        choices.AddRange(CreatePluginActionChoices(_pluginRuntime.Plugins, PluginStartups));
        choices = choices
            .OrderBy(choice => choice.Source switch
            {
                "Système" => 0,
                "Logitech" => 1,
                "Display" => 2,
                _ => 3
            })
            .ThenBy(choice => choice.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var actionChoicesView = CollectionViewSource.GetDefaultView(choices);
        actionChoicesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ActionChoice.Source)));
        var selector = new ComboBox
        {
            ItemsSource = actionChoicesView,
            SelectedIndex = 0,
            Padding = new Thickness(6)
        };
        selector.DisplayMemberPath = nameof(ActionChoice.Name);
        selector.GroupStyle.Add(new GroupStyle
        {
            HeaderTemplate = (DataTemplate)FindResource("ActionChoiceGroupHeaderTemplate")
        });
        var dialog = CreateActionKindDialog(this, selector);

        return dialog.ShowDialog() == true && selector.SelectedItem is ActionChoice choice
            ? choice
            : null;
    }

    internal static Window CreateActionKindDialog(Window? owner, ComboBox selector)
    {
        var dialog = new Window
        {
            Title = "Ajouter une action",
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight
        };
        var panel = new StackPanel { Width = 300 };
        panel.Children.Add(new TextBlock { Text = "Type d'action :", Margin = new Thickness(0, 0, 0, 8) });
        selector.Margin = new Thickness(0);
        panel.Children.Add(selector);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button { Content = "Annuler", IsCancel = true };
        var add = new Button { Content = "Ajouter", IsDefault = true };
        add.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        SetActionDialogContent(dialog, panel, buttons);
        return dialog;
    }

    private static IEnumerable<ActionChoice> CreatePluginActionChoices(
        IEnumerable<IPlugin> plugins, IEnumerable<PluginStartupConfiguration> startupConfigurations)
    {
        var choices = new List<ActionChoice>();
        foreach (var plugin in plugins)
        {
            var provider = plugin as IPluginInstanceProvider;
            foreach (var action in plugin.Actions)
            {
                if (provider is null || !provider.RequiresInstance(action.Id))
                {
                    choices.Add(new ActionChoice(MacroActionKind.Plugin, action.Name, plugin.Id, action.Id));
                    continue;
                }

                var configurations = startupConfigurations
                    .Where(config => string.Equals(config.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase) &&
                        provider.IsInstanceConfiguration(config.ConfigurationId) &&
                        !string.IsNullOrEmpty(config.InstanceId))
                    .ToArray();
                foreach (var configuration in configurations)
                {
                    var name = provider.GetInstanceName(ToPluginData(configuration));
                    if (configurations.Count(other => provider.GetInstanceName(ToPluginData(other)) == name) > 1)
                        name += $" — {configuration.Target} [{configuration.InstanceId}]";
                    choices.Add(new ActionChoice(MacroActionKind.Plugin, $"{action.Name} ({name})",
                        plugin.Id, action.Id, configuration.InstanceId));
                }
            }
        }
        return choices;
    }
}
