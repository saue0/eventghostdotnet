using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Brushes = System.Windows.Media.Brushes;
using EventGhostDotNet.PluginContracts;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using OpenFolderDialog = Microsoft.Win32.OpenFolderDialog;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using TextBox = System.Windows.Controls.TextBox;

namespace EventGhostDotNet.Ui;

/// <summary>
/// Interprète une <see cref="UiDialog"/> avec WPF. Les plugins décrivent la boîte de dialogue ;
/// seule cette classe connaît les contrôles WPF.
/// </summary>
internal static class WpfUiDialogRenderer
{
    public static UiResult? Show(Window owner, UiDialog definition)
    {
        var window = new Window
        {
            Title = definition.Title,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            // La hauteur reste pilotée par le contenu pour que les lignes ajoutées et les champs
            // conditionnels ne soient jamais coupés ; la largeur est fixée au départ pour que les
            // longues listes ne dictent pas la taille, puis suit le redimensionnement utilisateur.
            SizeToContent = SizeToContent.Height,
            Width = definition.InitialWidth ?? 520,
            ResizeMode = ResizeMode.CanResize,
            MinWidth = 440,
            MinHeight = 360
        };

        var state = new DialogState();
        var body = CreateBody(definition, state, window);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        if (definition.Action is { } dialogAction)
        {
            // Bouton secondaire : il travaille sur les valeurs saisies et laisse la boîte ouverte,
            // pour que l'utilisateur puisse corriger ses champs après un échec.
            var actionButton = new Button
            {
                Content = dialogAction.Label
            };
            actionButton.Click += (_, _) =>
            {
                var feedback = RunDialogAction(dialogAction, window, state.ReadValues());
                MessageBox.Show(window, feedback.Message, definition.Title, MessageBoxButton.OK,
                    feedback.IsError ? MessageBoxImage.Warning : MessageBoxImage.Information);
            };
            footer.Children.Add(actionButton);
        }

        footer.Children.Add(new Button { Content = "Annuler", IsCancel = true });
        var submit = new Button
        {
            Content = definition.SubmitLabel,
            IsDefault = true
        };
        UiResult? result = null;
        submit.Click += (_, _) =>
        {
            var candidate = state.Build();
            var error = definition.Validate?.Invoke(candidate);
            if (error is not null)
            {
                MessageBox.Show(window, error, "Configuration invalide",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            result = candidate;
            window.DialogResult = true;
        };
        footer.Children.Add(submit);
        state.Refresh();

        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        window.Content = layout;
        return window.ShowDialog() == true ? result : null;
    }

    private static Grid CreateBody(UiDialog definition, DialogState state, Window window)
    {
        var body = new Grid();
        foreach (var node in definition.Body)
        {
            var element = Render(node, state, window);
            var multiline = node is UiField { Kind: UiFieldKind.Multiline, InlineLabel: false };
            var row = new RowDefinition
            {
                Height = multiline ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
            };
            body.RowDefinitions.Add(row);
            Grid.SetRow(element, body.RowDefinitions.Count - 1);
            body.Children.Add(element);
            if (multiline)
                state.AddRefresher(() =>
                    row.Height = element.Visibility == Visibility.Collapsed
                        ? GridLength.Auto : new GridLength(1, GridUnitType.Star));
        }
        return body;
    }

    /// <summary>
    /// Exécute le bouton secondaire en affichant le curseur d'attente : l'appel est synchrone, une
    /// exception éventuelle devient un message d'erreur au lieu de faire tomber la configuration.
    /// </summary>
    private static UiActionFeedback RunDialogAction(
        UiDialogAction action, Window window, IReadOnlyDictionary<string, string> values)
    {
        window.Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            return action.Run(values);
        }
        catch (Exception exception)
        {
            return new UiActionFeedback(exception.Message, IsError: true);
        }
        finally
        {
            window.Cursor = null;
        }
    }

    private static FrameworkElement Render(UiNode node, DialogState state, Window window) => node switch
    {
        UiText text => new TextBlock
        {
            Text = text.Text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        },
        UiField field => RenderField(field, state, window),
        UiCollection collection => RenderCollection(collection, state, window),
        _ => throw new NotSupportedException($"Nœud d'interface inconnu : {node.GetType().Name}.")
    };

    private static FrameworkElement RenderField(UiField field, DialogState state, Window window)
    {
        var (element, read, _) = CreateFieldControl(field, window, state.Refresh);
        state.AddValue(field.Key, read);
        var panel = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        FrameworkElement content = element;
        if (field.Kind != UiFieldKind.Boolean)
        {
            var label = new TextBlock { Text = field.Label, Margin = new Thickness(0, 0, 0, 5) };
            if (field.InlineLabel)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 8, 0);
                if (element is TextBox textBox)
                {
                    textBox.MinWidth = 200;
                    textBox.Padding = new Thickness(6);
                }
                row.Children.Add(label);
                row.Children.Add(element);
                content = row;
            }
            else
            {
                if (element is TextBox textBox)
                    textBox.Margin = new Thickness(0);
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                panel.Children.Add(label);
            }
        }
        var contentRow = panel.RowDefinitions.Count;
        panel.RowDefinitions.Add(new RowDefinition
        {
            Height = field.Kind == UiFieldKind.Multiline && !field.InlineLabel
                ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
        });
        Grid.SetRow(content, contentRow);
        panel.Children.Add(content);
        if (field.Hint is not null)
        {
            var hint = new TextBlock
            {
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            Grid.SetRow(hint, panel.RowDefinitions.Count);
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.Children.Add(hint);
            state.AddRefresher(() => hint.Text = field.Hint(state.ReadValues()) ?? string.Empty);
        }

        if (field.VisibleWhen is not null)
            state.AddRefresher(() => panel.Visibility =
                field.VisibleWhen(state.ReadValues()) ? Visibility.Visible : Visibility.Collapsed);
        return panel;
    }

    private static FrameworkElement RenderCollection(UiCollection collection, DialogState state, Window window)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (collection.Title is not null)
            panel.Children.Add(new TextBlock { Text = collection.Title, Margin = new Thickness(0, 0, 0, 5) });

        var rows = new ObservableCollection<CollectionRow>(
            collection.Items.Select(item => new CollectionRow(item.Values)));
        var list = new ListBox
        {
            MinHeight = collection.MinHeight,
            ItemsSource = rows,
            DisplayMemberPath = nameof(CollectionRow.Display),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            SelectionMode = collection.AllowMultipleSelection ? SelectionMode.Extended : SelectionMode.Single
        };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        panel.Children.Add(list);

        var editorControls = new List<(UiField Field, Func<string> Read, Action<string> Write)>();
        var suppressEditor = false;
        StackPanel? editor = null;

        var actionButtons = new List<(UiCollectionAction Action, Button Button)>();
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0)
        };
        foreach (var action in collection.Actions)
        {
            var button = new Button
            {
                Content = action.Label,
                MinWidth = 90,
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) =>
            {
                Execute(action);
                UpdateActions();
            };
            actions.Children.Add(button);
            actionButtons.Add((action, button));
        }


        string Describe(CollectionRow row) =>
            collection.Display?.Invoke(row.Values)
            ?? row.Values.Values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? "(élément vide)";

        void Refresh()
        {
            foreach (var row in rows)
                row.Display = Describe(row);
        }

        void SaveEditor()
        {
            if (suppressEditor || list.SelectedItem is not CollectionRow row)
                return;
            foreach (var (field, read, _) in editorControls)
                row.Values[field.Key] = read();
            Refresh();
        }

        void UpdateItemEditor()
        {
            if (editor is null)
                return;
            if (list.SelectedItem is not CollectionRow row)
            {
                editor.Visibility = Visibility.Collapsed;
                return;
            }

            editor.Visibility = Visibility.Visible;
            suppressEditor = true;
            foreach (var (field, _, write) in editorControls)
                write(row.Values.TryGetValue(field.Key, out var value) ? value : string.Empty);
            suppressEditor = false;
        }

        void UpdateActions()
        {
            var selected = list.SelectedItems.Cast<CollectionRow>().ToArray();
            var index = selected.Length == 0 ? -1 : rows.IndexOf(selected[0]);
            foreach (var (action, button) in actionButtons)
            {
                button.IsEnabled = action.Kind switch
                {
                    UiCollectionActionKind.RemoveSelected or UiCollectionActionKind.EditSelected
                        => selected.Length > 0,
                    UiCollectionActionKind.MoveUp => index > 0,
                    UiCollectionActionKind.MoveDown => index >= 0 && index < rows.Count - 1,
                    _ => true
                };
            }
        }

        void MoveSelected(int offset)
        {
            var selected = list.SelectedItems.Cast<CollectionRow>().ToHashSet();
            if (selected.Count == 0)
                return;

            if (offset < 0)
            {
                for (var index = 1; index < rows.Count; index++)
                {
                    if (!selected.Contains(rows[index]) || selected.Contains(rows[index - 1]))
                        continue;
                    rows.Move(index, index - 1);
                }
            }
            else
            {
                for (var index = rows.Count - 2; index >= 0; index--)
                {
                    if (!selected.Contains(rows[index]) || selected.Contains(rows[index + 1]))
                        continue;
                    rows.Move(index, index + 1);
                }
            }

            if (collection.AllowMultipleSelection)
            {
                list.SelectedItems.Clear();
                foreach (var row in rows.Where(selected.Contains))
                    list.SelectedItems.Add(row);
            }
            else
            {
                list.SelectedItem = rows.FirstOrDefault(selected.Contains);
            }

            var first = rows.FirstOrDefault(selected.Contains);
            if (first is not null)
                list.ScrollIntoView(first);
        }

        void Execute(UiCollectionAction action)
        {
            switch (action.Kind)
            {
                case UiCollectionActionKind.AddFromPicker:
                {
                    var paths = PickPaths(action, window);
                    if (paths.Count == 0)
                        return;

                    var filtered = action.FilterPaths?.Invoke(paths) ?? new UiPickerFilterResult(paths);
                    var key = action.ValueKey ?? "Path";
                    foreach (var path in filtered.Accepted)
                    {
                        if (rows.Any(row =>
                                row.Values.TryGetValue(key, out var existing) &&
                                string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        rows.Add(new CollectionRow(new Dictionary<string, string> { [key] = path }));
                    }

                    if (filtered.Message is not null)
                        MessageBox.Show(window, filtered.Message, "Sélection",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                }
                case UiCollectionActionKind.AddItem:
                {
                    var values = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (action.Defaults is not null)
                    {
                        foreach (var pair in action.Defaults)
                            values[pair.Key] = pair.Value;
                    }

                    if (action.FollowUp is not null)
                    {
                        var followUp = action.FollowUp(values);
                        if (followUp is null)
                            return;
                        var subResult = Show(window, followUp);
                        if (subResult is null)
                            return;
                        foreach (var pair in subResult.Values)
                            values[pair.Key] = pair.Value;
                    }
                    else
                    {
                        foreach (var field in collection.ItemFields ?? [])
                            values.TryAdd(field.Key, field.Value ?? string.Empty);
                    }

                    var row = new CollectionRow(values);
                    rows.Add(row);
                    list.SelectedItem = row;
                    list.ScrollIntoView(row);
                    break;
                }
                case UiCollectionActionKind.RemoveSelected:
                    foreach (var row in list.SelectedItems.Cast<CollectionRow>().ToArray())
                        rows.Remove(row);
                    break;
                case UiCollectionActionKind.MoveUp:
                    MoveSelected(-1);
                    break;
                case UiCollectionActionKind.MoveDown:
                    MoveSelected(1);
                    break;
                case UiCollectionActionKind.EditSelected:
                {
                    if (list.SelectedItem is not CollectionRow row || action.FollowUp is null)
                        return;

                    var followUp = action.FollowUp(row.Values);
                    if (followUp is null)
                        return;
                    var subResult = Show(window, followUp);
                    if (subResult is null)
                        return;
                    foreach (var pair in subResult.Values)
                        row.Values[pair.Key] = pair.Value;
                    break;
                }
                default:
                    throw new NotSupportedException($"Action de collection inconnue : {action.Kind}.");
            }

            Refresh();
            UpdateItemEditor();
        }

        editor = BuildItemEditor(collection, window, panel, editorControls, SaveEditor);
        panel.Children.Add(actions);

        list.SelectionChanged += (_, _) =>
        {
            UpdateActions();
            UpdateItemEditor();
        };

        Refresh();
        UpdateActions();
        state.AddCollection(collection.Key, () => rows
            .Select(row => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(
                row.Values, StringComparer.Ordinal))
            .ToArray());
        return panel;
    }

    private static StackPanel? BuildItemEditor(
        UiCollection collection,
        Window window,
        StackPanel panel,
        List<(UiField Field, Func<string> Read, Action<string> Write)> controls,
        Action onChanged)
    {
        if (collection.ItemFields is not { Count: > 0 } itemFields)
            return null;

        var editor = new StackPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };
        foreach (var field in itemFields)
        {
            var (element, read, write) = CreateFieldControl(field, window, onChanged);
            var fieldPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (field.Kind != UiFieldKind.Boolean)
                fieldPanel.Children.Add(new TextBlock { Text = field.Label, Margin = new Thickness(0, 0, 0, 4) });
            fieldPanel.Children.Add(element);
            editor.Children.Add(fieldPanel);
            controls.Add((field, read, write));
        }

        panel.Children.Add(editor);
        return editor;
    }

    private static (
        FrameworkElement Element,
        Func<string> Read,
        Action<string> Write) CreateFieldControl(UiField field, Window? owner = null, Action? onChanged = null)
    {
        switch (field.Kind)
        {
            case UiFieldKind.Boolean:
            {
                var checkBox = new CheckBox
                {
                    Content = field.Label,
                    IsChecked = bool.TryParse(field.Value, out var isChecked) && isChecked
                };
                if (onChanged is not null)
                {
                    checkBox.Checked += (_, _) => onChanged();
                    checkBox.Unchecked += (_, _) => onChanged();
                }

                return (checkBox,
                    () => checkBox.IsChecked == true ? "true" : "false",
                    value => checkBox.IsChecked = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
            }
            case UiFieldKind.Choice:
            {
                var choices = field.Choices ?? [];
                var comboBox = new ComboBox
                {
                    ItemsSource = choices,
                    DisplayMemberPath = nameof(UiChoice.Label),
                    SelectedValuePath = nameof(UiChoice.Value),
                    SelectedValue = field.Value ?? (choices.Count > 0 ? choices[0].Value : null)
                };
                if (onChanged is not null)
                    comboBox.SelectionChanged += (_, _) => onChanged();
                return (comboBox,
                    () => comboBox.SelectedValue as string ?? string.Empty,
                    value => comboBox.SelectedValue = value);
            }
            case UiFieldKind.Password:
            {
                var input = new PasswordInput { HasStoredValue = field.HasStoredValue };
                var passwordBox = input.Input;
                passwordBox.Password = field.Value ?? string.Empty;
                if (onChanged is not null)
                    passwordBox.PasswordChanged += (_, _) => onChanged();
                return (input, () => passwordBox.Password, value => passwordBox.Password = value);
            }
            case UiFieldKind.Path:
            {
                var textBox = new TextBox { Text = field.Value ?? string.Empty };
                var browse = new Button
                {
                    Content = "Parcourir...",
                    MinWidth = 90,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                browse.Click += (_, _) =>
                {
                    var selected = PickPath(field, owner, textBox.Text);
                    if (selected is not null)
                        textBox.Text = selected;
                };
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                var row = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse);
                row.Children.Add(textBox);
                return (row, () => textBox.Text.Trim(), value => textBox.Text = value);
            }
            case UiFieldKind.Multiline:
            {
                var textBox = new TextBox
                {
                    Text = field.Value ?? string.Empty,
                    Padding = new Thickness(6),
                    MinHeight = 110,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                return (textBox, () => textBox.Text, value => textBox.Text = value);
            }
            default:
            {
                var textBox = new TextBox { Text = field.Value ?? string.Empty };
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                return (textBox, () => textBox.Text.Trim(), value => textBox.Text = value);
            }
        }
    }

    private static string? PickPath(UiField field, Window? owner, string? current)
    {
        var directory = string.IsNullOrWhiteSpace(current)
            ? null
            : Directory.Exists(current) ? current : Path.GetDirectoryName(current);

        if (field.Picker == UiPickerKind.Folders)
        {
            var picker = new OpenFolderDialog { Title = field.Label, Multiselect = false };
            if (!string.IsNullOrWhiteSpace(directory))
                picker.InitialDirectory = directory;
            var result = owner is null ? picker.ShowDialog() : picker.ShowDialog(owner);
            return result == true ? picker.FolderName : null;
        }

        var filePicker = new OpenFileDialog
        {
            Title = field.Label,
            Filter = field.Filter ?? "Tous les fichiers|*.*",
            CheckFileExists = true
        };
        if (!string.IsNullOrWhiteSpace(directory))
            filePicker.InitialDirectory = directory;
        var fileResult = owner is null ? filePicker.ShowDialog() : filePicker.ShowDialog(owner);
        return fileResult == true ? filePicker.FileName : null;
    }

    private static IReadOnlyList<string> PickPaths(UiCollectionAction action, Window owner)
    {
        if (action.Picker == UiPickerKind.Folders)
        {
            var picker = new OpenFolderDialog
            {
                Title = action.Label,
                Multiselect = action.Multiselect
            };
            return picker.ShowDialog(owner) == true ? picker.FolderNames : [];
        }

        var dialog = new OpenFileDialog
        {
            Title = action.Label,
            Filter = action.Filter ?? "Tous les fichiers|*.*",
            Multiselect = action.Multiselect,
            CheckFileExists = true
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileNames : [];
    }

    private sealed class CollectionRow : INotifyPropertyChanged
    {
        private string _display = string.Empty;

        public CollectionRow(IReadOnlyDictionary<string, string> values) =>
            Values = new Dictionary<string, string>(values, StringComparer.Ordinal);

        public Dictionary<string, string> Values { get; }

        public string Display
        {
            get => _display;
            set
            {
                if (_display == value)
                    return;
                _display = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class DialogState
    {
        private readonly Dictionary<string, Func<string>> _values = new(StringComparer.Ordinal);
        private readonly List<(string Key, Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> Snapshot)> _collections = [];
        private readonly List<Action> _refreshers = [];

        public void AddValue(string key, Func<string> read) => _values[key] = read;

        public void AddRefresher(Action refresh) => _refreshers.Add(refresh);

        public IReadOnlyDictionary<string, string> ReadValues() =>
            _values.ToDictionary(pair => pair.Key, pair => pair.Value(), StringComparer.Ordinal);

        public void Refresh()
        {
            foreach (var refresh in _refreshers)
                refresh();
        }

        public void AddCollection(
            string key,
            Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> snapshot) =>
            _collections.Add((key, snapshot));

        public UiResult Build()
        {
            var values = _values.ToDictionary(pair => pair.Key, pair => pair.Value(), StringComparer.Ordinal);
            var collections = _collections.ToDictionary(
                entry => entry.Key, entry => entry.Snapshot(), StringComparer.Ordinal);
            return new UiResult(values, collections);
        }
    }
}
