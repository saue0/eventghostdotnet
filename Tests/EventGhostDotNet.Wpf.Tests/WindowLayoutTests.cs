using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.Json;
using Xunit;
using static EventGhostDotNet.Wpf.Tests.WpfTestHelper;

namespace EventGhostDotNet.Wpf.Tests;

public class WindowLayoutTests
{
    [Fact]
    public void Delai_macro_est_persistant_et_vaut_30_secondes_si_absent()
    {
        var store = new ConfigurationStore("inutilise", new JsonSerializerOptions());
        var legacy = store.Deserialize("{}");
        Assert.Equal(30, legacy.MacroDetachDelaySeconds);
        legacy.MacroDetachDelaySeconds = 12;
        Assert.Equal(12, store.Deserialize(store.Serialize(legacy)).MacroDetachDelaySeconds);
        Assert.Throws<JsonException>(() => store.Deserialize("""{"MacroDetachDelaySeconds":0}"""));
        Assert.Throws<JsonException>(() => store.Deserialize("""{"MacroDetachDelaySeconds":4294968}"""));
    }

    [Fact]
    public void Preferences_macros_respectent_les_marges_et_le_pied()
    {
        RunOnSta(() =>
        {
            var dialog = MainWindow.CreateMacroPreferencesDialog(null, 30, out var input);
            Assert.Equal("30", input.Text);
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            var footer = Assert.IsType<StackPanel>(layout.Children[0]);
            var fields = Assert.IsType<StackPanel>(layout.Children[1]);
            layout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            layout.Arrange(new Rect(layout.DesiredSize));
            layout.UpdateLayout();
            var offset = VisualTreeHelper.GetOffset(layout);
            Assert.Equal(16, offset.X, 3);
            Assert.Equal(16, offset.Y, 3);
            var footerPosition = footer.TranslatePoint(new Point(), layout);
            var fieldsPosition = fields.TranslatePoint(new Point(), layout);
            Assert.Equal(12, footerPosition.Y - fieldsPosition.Y - fields.ActualHeight, 3);
            Assert.Equal(layout.ActualWidth, footerPosition.X + footer.ActualWidth, 3);
            Assert.Equal(layout.ActualHeight, footerPosition.Y + footer.ActualHeight, 3);
        });
    }

    [Fact]
    public void Preferences_macros_acceptent_un_delai_valide()
    {
        RunOnSta(() =>
        {
            var dialog = MainWindow.CreateMacroPreferencesDialog(null, 30, out var input);
            dialog.ShowActivated = false;
            dialog.ShowInTaskbar = false;
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -32000;
            dialog.Top = -32000;
            var layout = Assert.IsType<DockPanel>(dialog.Content);
            var footer = Assert.IsType<StackPanel>(layout.Children[0]);
            var save = Assert.IsType<Button>(footer.Children[1]);
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                input.Text = "45";
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Assert.True(dialog.ShowDialog());
            Assert.Equal("45", input.Text);
        });
    }

    [Fact]
    public void Apercu_journal_respecte_les_marges_et_garde_les_boutons_visibles()
    {
        RunOnSta(() =>
        {
            var window = new LogPreviewWindow("journal-test", () => ["ligne de test"]);
            var layout = Assert.IsType<DockPanel>(window.Content);
            var footer = Assert.IsType<StackPanel>(layout.Children[1]);
            var text = Assert.IsType<TextBox>(layout.Children[2]);
            Assert.Equal("ligne de test", text.Text);
            VerifyLayout(layout, footer, text, [new Size(520, 300), new Size(760, 460)]);
        });
    }

    [Fact]
    public void Historique_notifications_respecte_les_marges_et_garde_le_pied_visible()
    {
        RunOnSta(() =>
        {
            var window = new NotificationHistoryWindow(
                [new NotificationHistoryEntry("Titre", "Message", DateTimeOffset.Now)],
                _ => { }, () => { });
            var layout = Assert.IsType<DockPanel>(window.Content);
            var footer = Assert.IsType<StackPanel>(layout.Children[1]);
            var list = Assert.IsType<ListBox>(layout.Children[2]);
            VerifyLayout(layout, footer, list, [new Size(360, 220), new Size(480, 460)]);
        });
    }

    private static void VerifyLayout(DockPanel layout, StackPanel footer, FrameworkElement content, Size[] sizes)
    {
        double previousHeight = 0;
        foreach (var size in sizes)
        {
            layout.Measure(size);
            layout.Arrange(new Rect(size));
            layout.UpdateLayout();
            var offset = VisualTreeHelper.GetOffset(layout);
            Assert.Equal(16, offset.X, 3);
            Assert.Equal(16, offset.Y, 3);
            Assert.Equal(size.Width - 32, layout.ActualWidth, 3);
            Assert.Equal(size.Height - 32, layout.ActualHeight, 3);
            var footerPosition = footer.TranslatePoint(new Point(), layout);
            var contentPosition = content.TranslatePoint(new Point(), layout);
            Assert.Equal(layout.ActualWidth, footerPosition.X + footer.ActualWidth, 3);
            Assert.Equal(layout.ActualHeight, footerPosition.Y + footer.ActualHeight, 3);
            Assert.Equal(12, footerPosition.Y - (contentPosition.Y + content.ActualHeight), 3);
            Assert.True(content.ActualHeight > previousHeight);
            previousHeight = content.ActualHeight;
        }
    }
}
