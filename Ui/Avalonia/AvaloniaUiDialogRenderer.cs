using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Ui.Avalonia;

/// <summary>
/// Interprète une <see cref="UiDialog"/> avec Avalonia. C'est l'équivalent du renderer WPF :
/// le descripteur est le même, seule cette classe connaît les contrôles du toolkit.
/// </summary>
public static class AvaloniaUiDialogRenderer
{
    public static async Task<UiResult?> ShowAsync(Window owner, UiDialog definition)
    {
        var window = new Window
        {
            Title = definition.Title,
            // La hauteur reste pilotée par le contenu pour que les lignes ajoutées et les champs
            // conditionnels ne soient jamais coupés ; la largeur est fixée au départ pour que les
            // longues listes ne dictent pas la taille, puis suit le redimensionnement utilisateur.
            SizeToContent = SizeToContent.Height,
            Width = definition.InitialWidth ?? 520,
            CanResize = true,
            MinWidth = 440,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var state = new DialogState();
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
                    row.Height = element.IsVisible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto);
        }

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancel = new Button { Content = "Annuler", MinWidth = 90 };
        var submit = new Button
        {
            Content = definition.SubmitLabel,
            MinWidth = 90,
            Margin = new Thickness(8, 0, 0, 0)
        };

        UiResult? result = null;

        void CloseWith(UiResult? value)
        {
            result = value;
            window.Close();
        }

        void Save()
        {
            var candidate = state.Build();
            var error = definition.Validate?.Invoke(candidate);
            if (error is not null)
            {
                _ = ShowMessageAsync(window, error, "Configuration invalide");
                return;
            }

            CloseWith(candidate);
        }

        cancel.Click += (_, _) => CloseWith(null);
        submit.Click += (_, _) => Save();
        window.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CloseWith(null);
            }
            else if (args.Key == Key.Enter && args.Source is not TextBox { AcceptsReturn: true })
            {
                args.Handled = true;
                Save();
            }
        };

        if (definition.Action is { } dialogAction)
        {
            // Même rôle que dans le renderer WPF : agit sur les valeurs saisies sans fermer la boîte.
            var actionButton = new Button
            {
                Content = dialogAction.Label,
                MinWidth = 90,
                Margin = new Thickness(0, 0, 8, 0)
            };
            actionButton.Click += async (_, _) =>
            {
                UiActionFeedback feedback;
                try
                {
                    feedback = dialogAction.Run(state.ReadValues());
                }
                catch (Exception exception)
                {
                    feedback = new UiActionFeedback(exception.Message, IsError: true);
                }

                await ShowMessageAsync(window, feedback.Message, definition.Title);
            };
            footer.Children.Add(actionButton);
        }

        footer.Children.Add(cancel);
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

        await window.ShowDialog(owner);
        return result;
    }

    private static Control Render(UiNode node, DialogState state, Window window) => node switch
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

    private static Control RenderField(UiField field, DialogState state, Window window)
    {
        var (element, read, _) = CreateFieldControl(field, window, state.Refresh);
        state.AddValue(field.Key, read);
        var panel = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        Control content = element;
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
            state.AddRefresher(() => panel.IsVisible = field.VisibleWhen(state.ReadValues()));
        return panel;
    }

    private static Control RenderCollection(UiCollection collection, DialogState state, Window window)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (collection.Title is not null)
            panel.Children.Add(new TextBlock { Text = collection.Title, Margin = new Thickness(0, 0, 0, 5) });

        var rows = collection.Items.Select(item => new CollectionRow(item.Values)).ToList();
        var list = new ListBox
        {
            MinHeight = collection.MinHeight,
            SelectionMode = collection.AllowMultipleSelection ? SelectionMode.Multiple : SelectionMode.Single,
            ItemsSource = rows
        };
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
            button.Click += async (_, _) =>
            {
                await ExecuteAsync(action);
                UpdateActions();
            };
            actions.Children.Add(button);
            actionButtons.Add((action, button));
        }

        string Describe(CollectionRow row) =>
            collection.Display?.Invoke(row.Values)
            ?? row.Values.Values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? "(élément vide)";

        CollectionRow[] SelectedRows() =>
            list.SelectedItems?.OfType<CollectionRow>().ToArray() ?? [];

        void Refresh()
        {
            var selectedRows = SelectedRows();
            var selectedRow = selectedRows.FirstOrDefault();
            foreach (var row in rows)
                row.Display = Describe(row);

            list.ItemsSource = null;
            list.ItemsSource = rows;

            if (collection.AllowMultipleSelection)
            {
                if (list.SelectedItems is { } selectedItems)
                {
                    selectedItems.Clear();
                    foreach (var row in rows.Where(selectedRows.Contains))
                        selectedItems.Add(row);
                }
            }
            else if (selectedRow is not null)
            {
                list.SelectedIndex = rows.IndexOf(selectedRow);
            }
        }

        void SaveEditor()
        {
            if (suppressEditor || SelectedRows().FirstOrDefault() is not { } row)
                return;
            foreach (var (field, read, _) in editorControls)
                row.Values[field.Key] = read();
            Refresh();
        }

        void UpdateItemEditor()
        {
            if (editor is null)
                return;
            if (SelectedRows().FirstOrDefault() is not { } row)
            {
                editor.IsVisible = false;
                return;
            }

            editor.IsVisible = true;
            suppressEditor = true;
            foreach (var (field, _, write) in editorControls)
                write(row.Values.TryGetValue(field.Key, out var value) ? value : string.Empty);
            suppressEditor = false;
        }

        void UpdateActions()
        {
            var selected = SelectedRows();
            var index = selected.Length == 0 ? -1 : rows.IndexOf(selected[0]);
            foreach (var (action, button) in actionButtons)
            {
                button.IsEnabled = action.Kind switch
                {
                    UiCollectionActionKind.RemoveSelected or UiCollectionActionKind.EditSelected =>
                        selected.Length > 0,
                    UiCollectionActionKind.MoveUp => index > 0,
                    UiCollectionActionKind.MoveDown => index >= 0 && index < rows.Count - 1,
                    _ => true
                };
            }
        }

        void MoveSelected(int offset)
        {
            var selected = SelectedRows().ToHashSet();
            if (selected.Count == 0)
                return;

            if (offset < 0)
            {
                for (var index = 1; index < rows.Count; index++)
                {
                    if (!selected.Contains(rows[index]) || selected.Contains(rows[index - 1]))
                        continue;
                    (rows[index - 1], rows[index]) = (rows[index], rows[index - 1]);
                }
            }
            else
            {
                for (var index = rows.Count - 2; index >= 0; index--)
                {
                    if (!selected.Contains(rows[index]) || selected.Contains(rows[index + 1]))
                        continue;
                    (rows[index], rows[index + 1]) = (rows[index + 1], rows[index]);
                }
            }
        }

        async Task ExecuteAsync(UiCollectionAction action)
        {
            switch (action.Kind)
            {
                case UiCollectionActionKind.AddFromPicker:
                {
                    var paths = await PickPathsAsync(action, window);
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
                        await ShowMessageAsync(window, filtered.Message, "Sélection");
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
                        var subResult = await ShowAsync(window, followUp);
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

                    rows.Add(new CollectionRow(values));
                    break;
                }
                case UiCollectionActionKind.RemoveSelected:
                    foreach (var row in SelectedRows())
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
                    if (SelectedRows().FirstOrDefault() is not { } row || action.FollowUp is null)
                        return;

                    var followUp = action.FollowUp(row.Values);
                    if (followUp is null)
                        return;
                    var subResult = await ShowAsync(window, followUp);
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
            IsVisible = false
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

    private static (Control Element, Func<string> Read, Action<string> Write) CreateFieldControl(
        UiField field, Window window, Action? onChanged = null)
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
                    checkBox.PropertyChanged += (_, args) =>
                    {
                        if (args.Property == CheckBox.IsCheckedProperty)
                            onChanged();
                    };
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
                    ItemsSource = choices.Select(choice => choice.Label).ToList(),
                    SelectedIndex = IndexOfChoice(choices, field.Value)
                };
                if (onChanged is not null)
                    comboBox.SelectionChanged += (_, _) => onChanged();
                return (comboBox,
                    () => comboBox.SelectedIndex >= 0 && comboBox.SelectedIndex < choices.Count
                        ? choices[comboBox.SelectedIndex].Value
                        : string.Empty,
                    value => comboBox.SelectedIndex = IndexOfChoice(choices, value));
            }
            case UiFieldKind.Password:
            {
                var textBox = new TextBox { Text = field.Value ?? string.Empty, PasswordChar = '*' };
                var indicator = new TextBlock
                {
                    Text = "*****",
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    IsVisible = field.HasStoredValue && string.IsNullOrEmpty(textBox.Text)
                };
                var input = new Grid();
                input.Children.Add(textBox);
                input.Children.Add(indicator);
                textBox.TextChanged += (_, _) =>
                {
                    indicator.IsVisible = field.HasStoredValue && string.IsNullOrEmpty(textBox.Text);
                    onChanged?.Invoke();
                };
                return (input, () => textBox.Text ?? string.Empty, value => textBox.Text = value);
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
                browse.Click += async (_, _) =>
                {
                    var selected = await PickPathAsync(field, window);
                    if (selected is not null)
                        textBox.Text = selected;
                };
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                var row = new DockPanel();
                DockPanel.SetDock(browse, Dock.Right);
                row.Children.Add(browse);
                row.Children.Add(textBox);
                return (row, () => textBox.Text?.Trim() ?? string.Empty, value => textBox.Text = value);
            }
            case UiFieldKind.Multiline:
            {
                var textBox = new TextBox
                {
                    Text = field.Value ?? string.Empty,
                    Padding = new Thickness(6),
                    MinHeight = 110,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap
                };
                ScrollViewer.SetHorizontalScrollBarVisibility(textBox, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility(textBox, ScrollBarVisibility.Auto);
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                return (textBox, () => textBox.Text ?? string.Empty,
                    value => textBox.Text = value);
            }
            default:
            {
                var textBox = new TextBox { Text = field.Value ?? string.Empty };
                if (onChanged is not null)
                    textBox.TextChanged += (_, _) => onChanged();
                return (textBox, () => textBox.Text?.Trim() ?? string.Empty, value => textBox.Text = value);
            }
        }
    }

    private static int IndexOfChoice(IReadOnlyList<UiChoice> choices, string? value)
    {
        for (var index = 0; index < choices.Count; index++)
        {
            if (string.Equals(choices[index].Value, value, StringComparison.Ordinal))
                return index;
        }

        return choices.Count > 0 ? 0 : -1;
    }

    private static async Task<string?> PickPathAsync(UiField field, Window owner)
    {
        if (field.Picker == UiPickerKind.Folders)
        {
            var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = field.Label,
                AllowMultiple = false
            });
            return folders.Count > 0 ? folders[0].Path.LocalPath : null;
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = field.Label,
            AllowMultiple = false,
            FileTypeFilter = ParseFilter(field.Filter)
        });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    private static async Task<IReadOnlyList<string>> PickPathsAsync(UiCollectionAction action, Window owner)
    {
        if (action.Picker == UiPickerKind.Folders)
        {
            var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = action.Label,
                AllowMultiple = action.Multiselect
            });
            return folders.Select(folder => folder.Path.LocalPath).ToArray();
        }

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = action.Label,
            AllowMultiple = action.Multiselect,
            FileTypeFilter = ParseFilter(action.Filter)
        });
        return files.Select(file => file.Path.LocalPath).ToArray();
    }

    private static IReadOnlyList<FilePickerFileType>? ParseFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return null;

        var parts = filter.Split('|');
        var types = new List<FilePickerFileType>();
        for (var index = 0; index + 1 < parts.Length; index += 2)
        {
            var patterns = parts[index + 1]
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            types.Add(new FilePickerFileType(parts[index]) { Patterns = patterns });
        }

        return types.Count == 0 ? null : types;
    }

    private static async Task ShowMessageAsync(Window owner, string message, string title)
    {
        var dialog = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            MinWidth = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420
        });
        var ok = new Button
        {
            Content = "OK",
            MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ok.Click += (_, _) => dialog.Close();
        panel.Children.Add(ok);
        dialog.Content = panel;
        await dialog.ShowDialog(owner);
    }

    private sealed class CollectionRow
    {
        public CollectionRow(IReadOnlyDictionary<string, string> values) =>
            Values = new Dictionary<string, string>(values, StringComparer.Ordinal);

        public Dictionary<string, string> Values { get; }

        public string Display { get; set; } = string.Empty;

        public override string ToString() => Display;
    }

    private sealed class DialogState
    {
        private readonly Dictionary<string, Func<string>> _values = new(StringComparer.Ordinal);
        private readonly List<(string Key, Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> Snapshot)> _collections = [];
        private readonly List<Action> _refreshers = [];

        public void AddValue(string key, Func<string> read) => _values[key] = read;

        public void AddCollection(
            string key,
            Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> snapshot) =>
            _collections.Add((key, snapshot));

        public void AddRefresher(Action refresh) => _refreshers.Add(refresh);

        public IReadOnlyDictionary<string, string> ReadValues() =>
            _values.ToDictionary(pair => pair.Key, pair => pair.Value(), StringComparer.Ordinal);

        public void Refresh()
        {
            foreach (var refresh in _refreshers)
                refresh();
        }

        public UiResult Build()
        {
            var values = _values.ToDictionary(pair => pair.Key, pair => pair.Value(), StringComparer.Ordinal);
            var collections = _collections.ToDictionary(
                entry => entry.Key, entry => entry.Snapshot(), StringComparer.Ordinal);
            return new UiResult(values, collections);
        }
    }
}
