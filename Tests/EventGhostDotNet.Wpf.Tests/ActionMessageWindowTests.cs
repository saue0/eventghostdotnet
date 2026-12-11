using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Ui;
using Xunit;
using static EventGhostDotNet.Wpf.Tests.WpfTestHelper;

namespace EventGhostDotNet.Wpf.Tests;

public class ActionMessageWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Message_attend_sans_bloquer_la_fenetre_principale(bool cancel)
    {
        RunOnSta(() =>
        {
            var owner = new Window
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000
            };
            owner.Show();
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
            try
            {
                var handle = new WindowInteropHelper(owner).Handle;
                Assert.True(IsWindowEnabled(handle));
                var host = new MessageMacroHost(owner);
                using var cancellation = new CancellationTokenSource();
                var macro = new MacroDefinition { Name = "Test" };
                macro.Actions.Add(new MacroAction { Kind = MacroActionKind.ShowMessage, Value = "Message" });
                macro.Actions.Add(new MacroAction { Kind = MacroActionKind.Log, Value = "Après" });
                var execution = new MacroEngine(host).ExecuteAsync(macro, cancellation.Token);
                Assert.False(execution.IsCompleted);
                var dialogObserved = false;
                var ownerEnabled = false;
                var continuedBeforeClose = false;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    var dialogs = owner.OwnedWindows.Cast<Window>().ToArray();
                    dialogObserved = dialogs.Length == 1;
                    ownerEnabled = IsWindowEnabled(handle);
                    continuedBeforeClose = host.Messages.Contains("Après");
                    if (cancel)
                        cancellation.Cancel();
                    else
                        foreach (var dialog in dialogs)
                            dialog.Close();
                }));

                PumpUntilComplete(execution, owner.Dispatcher);

                Assert.True(dialogObserved);
                Assert.True(ownerEnabled);
                Assert.False(continuedBeforeClose);
                Assert.Equal(!cancel, host.Messages.Contains("Après"));
                Assert.Empty(owner.OwnedWindows);
                Assert.True(IsWindowEnabled(handle));
            }
            finally
            {
                owner.Close();
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
    }

    [Fact]
    public void Fermeture_de_la_fenetre_principale_libere_l_attente_du_message()
    {
        RunOnSta(() =>
        {
            var owner = new Window
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000
            };
            owner.Show();
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
            try
            {
                var task = MainWindow.ShowActionMessageAsync(owner, "Test", "Message", CancellationToken.None);
                Assert.False(task.IsCompleted);
                owner.Close();
                PumpUntilComplete(task, owner.Dispatcher);
            }
            finally
            {
                if (owner.IsVisible)
                    owner.Close();
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
    }

    [Fact]
    public void Json_imbrique_peut_etre_replie_et_rouvert()
    {
        RunOnSta(() =>
        {
            var tree = Assert.IsType<TreeView>(
                JsonMessageView.TryCreate("""{"é\"té":[{"valeur":2},null,[],{}],"é\"té":true}"""));
            var root = Assert.IsType<TreeViewItem>(tree.Items[0]);
            Assert.True(root.IsExpanded);
            Assert.Equal(2, root.Items.Count);
            var array = Assert.IsType<TreeViewItem>(root.Items[0]);
            Assert.Equal("\"é\\\"té\" : [ ... ]", array.Header);
            Assert.False(array.IsExpanded);
            array.IsExpanded = true;
            Assert.Equal(4, array.Items.Count);
            var child = Assert.IsType<TreeViewItem>(array.Items[0]);
            child.IsExpanded = true;
            Assert.Equal("\"valeur\" : 2", Assert.IsType<TreeViewItem>(child.Items[0]).Header);
            Assert.Equal("[1] : null", Assert.IsType<TreeViewItem>(array.Items[1]).Header);
            Assert.Empty(Assert.IsType<TreeViewItem>(array.Items[2]).Items);
            Assert.Empty(Assert.IsType<TreeViewItem>(array.Items[3]).Items);
            array.IsExpanded = false;
            array.IsExpanded = true;
            Assert.Equal(4, array.Items.Count);
            Assert.True(child.IsExpanded);
            Assert.Equal("\"é\\\"té\" : true", Assert.IsType<TreeViewItem>(root.Items[1]).Header);
            Assert.Equal(2, Assert.IsType<TreeViewItem>(JsonMessageView.TryCreate("[1,2]")!.Items[0]).Items.Count);
        });
    }

    [Fact]
    public void Fenetre_json_permet_de_revenir_au_texte_original()
    {
        RunOnSta(() =>
        {
            const string message = """{"objet":{"nom":"été"}}""";
            var dialog = MainWindow.CreateActionMessageWindow(null, "Titre", message);
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            var buttons = Assert.IsType<StackPanel>(layout.Children[0]);
            var fields = Assert.IsType<DockPanel>(layout.Children[1]);
            var viewer = Assert.IsType<ContentControl>(fields.Children[1]);
            var frame = Assert.IsType<Border>(viewer.Content);
            var tree = Assert.IsType<TreeView>(frame.Child);
            Assert.Equal(ResizeMode.CanResize, dialog.ResizeMode);
            var toggle = Assert.IsType<Button>(buttons.Children[0]);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var text = Assert.IsType<TextBox>(viewer.Content);
            Assert.True(text.IsReadOnly);
            Assert.Equal(message, text.Text);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(frame, viewer.Content);
            layout.Measure(new Size(408, 328));
            layout.Arrange(new Rect(0, 0, 408, 328));
            var width = tree.ActualWidth;
            var height = tree.ActualHeight;
            layout.Measure(new Size(688, 468));
            layout.Arrange(new Rect(0, 0, 688, 468));
            Assert.True(tree.ActualWidth > width);
            Assert.True(tree.ActualHeight > height);
        });
    }

    [Theory]
    [InlineData("texte")]
    [InlineData("{invalide")]
    [InlineData("\"scalaire\"")]
    public void Texte_non_structurable_reste_affiche_tel_quel(string message)
    {
        RunOnSta(() =>
        {
            var dialog = MainWindow.CreateActionMessageWindow(null, "Titre", message);
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            Assert.Single(Assert.IsType<StackPanel>(layout.Children[0]).Children);
            var fields = Assert.IsType<DockPanel>(layout.Children[1]);
            var viewer = Assert.IsType<ContentControl>(fields.Children[1]);
            Assert.Equal(message, Assert.IsType<TextBox>(viewer.Content).Text);
        });
    }

    [Theory]
    [InlineData("texte")]
    [InlineData("{\"objet\":[1,2]}")]
    public void Fenetre_respecte_les_marges_et_le_pied_lors_du_redimensionnement(string message)
    {
        RunOnSta(() =>
        {
            var dialog = MainWindow.CreateActionMessageWindow(null, "Titre", message);
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            var buttons = Assert.IsType<StackPanel>(layout.Children[0]);
            var fields = Assert.IsType<DockPanel>(layout.Children[1]);
            var label = Assert.IsType<TextBlock>(fields.Children[0]);
            var viewer = Assert.IsType<ContentControl>(fields.Children[1]);
            double previousViewerHeight = 0;
            foreach (var size in new[] { new Size(440, 360), new Size(720, 500) })
            {
                layout.Measure(size);
                layout.Arrange(new Rect(size));
                layout.UpdateLayout();
                var offset = System.Windows.Media.VisualTreeHelper.GetOffset(layout);
                Assert.Equal(16, offset.X, 3);
                Assert.Equal(16, offset.Y, 3);
                Assert.Equal(size.Width - 32, layout.ActualWidth, 3);
                Assert.Equal(size.Height - 32, layout.ActualHeight, 3);
                var labelPosition = label.TranslatePoint(new Point(), layout);
                var viewerPosition = viewer.TranslatePoint(new Point(), layout);
                var buttonPosition = buttons.TranslatePoint(new Point(), layout);
                Assert.Equal(0, labelPosition.X, 3);
                Assert.Equal(0, labelPosition.Y, 3);
                Assert.Equal(0, viewerPosition.X, 3);
                Assert.Equal(label.ActualHeight + 5, viewerPosition.Y, 3);
                Assert.Equal(layout.ActualWidth, viewerPosition.X + viewer.ActualWidth, 3);
                Assert.Equal(layout.ActualWidth, buttonPosition.X + buttons.ActualWidth, 3);
                Assert.Equal(layout.ActualHeight, buttonPosition.Y + buttons.ActualHeight, 3);
                Assert.Equal(12, buttonPosition.Y - (viewerPosition.Y + viewer.ActualHeight), 3);
                Assert.True(viewer.ActualHeight > previousViewerHeight);
                previousViewerHeight = viewer.ActualHeight;
            }
        });
    }

    [Fact]
    public void Selection_action_respecte_les_marges_et_positionne_les_boutons_en_bas()
    {
        RunOnSta(() =>
        {
            var selector = new ComboBox { ItemsSource = new[] { "Journaliser" }, SelectedIndex = 0 };
            selector.Style = new Style(typeof(ComboBox))
            {
                Setters = { new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 8)) }
            };
            var dialog = MainWindow.CreateActionKindDialog(null, selector);
            Assert.Equal(ResizeMode.NoResize, dialog.ResizeMode);
            Assert.Equal(SizeToContent.WidthAndHeight, dialog.SizeToContent);
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            var buttons = Assert.IsType<StackPanel>(layout.Children[0]);
            var fields = Assert.IsType<StackPanel>(layout.Children[1]);
            var label = Assert.IsType<TextBlock>(fields.Children[0]);
            Assert.Same(selector, fields.Children[1]);
            Assert.Equal("Journaliser", selector.SelectedItem);
            Assert.True(Assert.IsType<Button>(buttons.Children[0]).IsCancel);
            Assert.True(Assert.IsType<Button>(buttons.Children[1]).IsDefault);
            layout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            layout.Arrange(new Rect(layout.DesiredSize));
            layout.UpdateLayout();
            var offset = System.Windows.Media.VisualTreeHelper.GetOffset(layout);
            Assert.Equal(16, offset.X, 3);
            Assert.Equal(16, offset.Y, 3);
            Assert.Equal(300, layout.ActualWidth, 3);
            var labelPosition = label.TranslatePoint(new Point(), layout);
            var selectorPosition = selector.TranslatePoint(new Point(), layout);
            var buttonPosition = buttons.TranslatePoint(new Point(), layout);
            Assert.Equal(0, labelPosition.X, 3);
            Assert.Equal(0, labelPosition.Y, 3);
            Assert.Equal(0, selectorPosition.X, 3);
            Assert.Equal(layout.ActualWidth, selectorPosition.X + selector.ActualWidth, 3);
            Assert.Equal(layout.ActualWidth, buttonPosition.X + buttons.ActualWidth, 3);
            Assert.Equal(layout.ActualHeight, buttonPosition.Y + buttons.ActualHeight, 3);
            Assert.Equal(12, buttonPosition.Y - (selectorPosition.Y + selector.ActualHeight), 3);
        });
    }

    private static void PumpUntilComplete(Task task, Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.True(task.IsCompleted, "La macro ne s'est pas terminée après la fermeture du message.");
        task.GetAwaiter().GetResult();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr handle);

    private sealed class MessageMacroHost(Window owner) : IMacroExecutionHost
    {
        public List<string> Messages { get; } = [];
        public IReadOnlyList<MacroGroup> Groups => [];
        public IReadOnlyList<MacroDefinition> Macros => [];
        public IReadOnlyList<MacroAction> StartupActions => [];
        public IReadOnlyList<PluginStartupConfiguration> PluginStartups => [];
        public void Log(string message, LogLevel level, MacroLogCategory category, int indentLevel) => Messages.Add(message);
        public string ExpandTemplate(string template, object? previousResult, TriggerEvent? triggerEvent) => template;
        public MacroExecutionContext CreateContext(CancellationToken sessionToken, object? initialResult,
            TriggerEvent? triggerEvent, int? logIndentLevel) =>
            new(sessionToken, initialResult, triggerEvent, logIndentLevel,
                (message, level, indent) => Log(message, level, MacroLogCategory.Action, indent ?? 0),
                (_, _, _) => { });
        public Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken) =>
            MainWindow.ShowActionMessageAsync(owner, title, message, cancellationToken);
        public bool AskYesNo(string title, string message) => throw new NotSupportedException();
        public void ShowNotification(string title, string message, string? key) => throw new NotSupportedException();
        public void Beep() => throw new NotSupportedException();
        public void OpenUrl(Uri uri) => throw new NotSupportedException();
        public Task RunPowerShellAsync(MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task RunPluginActionAsync(MacroAction action, MacroExecutionContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public async Task RunSystemActionAsync(string actionId, string value, string target, string? key,
            MacroExecutionContext context, CancellationToken cancellationToken)
        {
            using var json = System.Text.Json.JsonDocument.Parse(value);
            if (actionId == "Log")
            {
                var log = json.RootElement.GetProperty("Message").GetString()!;
                context.Result = log;
                context.Log(log);
                return;
            }
            var message = json.RootElement.GetProperty("Message").GetString()!;
            var title = json.RootElement.GetProperty("Title").GetString()!;
            await ShowMessageAsync(title, message, cancellationToken);
            context.Result = message;
            context.Log($"Message affiché ({message.Length} caractère(s)).");
        }
        public void CopySessionVariable(string source, string destination, object? previousResult) => throw new NotSupportedException();
        public void SetApplicationBadge(ApplicationBadgeMode mode, int? count, ApplicationBadgeColor color) =>
            throw new NotSupportedException();
        public void ApplySystemActionResult(SystemActionResult result) => throw new NotSupportedException();
        public void OnPluginStartupStateChanged() => throw new NotSupportedException();
    }
}
