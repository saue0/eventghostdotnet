using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Ui;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace EventGhostDotNet;

public partial class MainWindow
{
    private void ManageSecrets_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Title = "Secrets",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Padding = new Thickness(16)
        };
        var panel = new StackPanel { Width = 440 };
        panel.Children.Add(new TextBlock
        {
            Text = "***** indique une valeur enregistrée. Sélectionnez un nom pour le remplacer ou le supprimer.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        var list = new ListBox { Height = 140, Margin = new Thickness(0, 0, 0, 10) };
        var name = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
        var value = new PasswordInput { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(list);
        panel.Children.Add(new TextBlock { Text = "Nom :", Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = "Nouvelle valeur :", Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(value);
        void UpdateStoredIndicator() =>
            value.HasStoredValue = list.SelectedItem is string selected &&
                string.Equals(name.Text, selected, StringComparison.Ordinal);
        name.TextChanged += (_, _) => UpdateStoredIndicator();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is string selected)
                name.Text = selected;
            value.Input.Clear();
            UpdateStoredIndicator();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Ajouter / remplacer", Margin = new Thickness(0, 0, 8, 0) };
        var remove = new Button { Content = "Supprimer", Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = "Fermer", IsCancel = true };
        buttons.Children.Add(save);
        buttons.Children.Add(remove);
        buttons.Children.Add(close);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        void Refresh() => list.ItemsSource = _secretVault.GetNames();
        void ShowError(Exception exception) =>
            MessageBox.Show(dialog, exception.Message, "Erreur du coffre", MessageBoxButton.OK, MessageBoxImage.Error);

        save.Click += (_, _) =>
        {
            if (!SecretName.IsValid(name.Text) || value.Input.Password.Length == 0)
            {
                MessageBox.Show(dialog, "Saisissez une valeur et un nom commençant par une lettre ou « _ », contenant seulement des lettres, des chiffres ou « _ ».",
                    "Secret invalide", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                if (_secretVault.GetNames().Contains(name.Text, StringComparer.Ordinal) &&
                    MessageBox.Show(dialog, $"Remplacer le secret « {name.Text} » ?", "Confirmation",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                _secretVault.Set(name.Text, value.Input.Password);
                value.Input.Clear();
                Refresh();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidOperationException or JsonException or ArgumentException)
            {
                ShowError(exception);
            }
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not string selected)
                return;
            if (MessageBox.Show(dialog, $"Supprimer le secret « {selected} » ?", "Confirmation",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            try
            {
                if (!_secretVault.Remove(selected))
                    throw new InvalidOperationException($"Le secret « {selected} » est introuvable.");
                name.Clear();
                value.Input.Clear();
                Refresh();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidOperationException or JsonException or ArgumentException)
            {
                ShowError(exception);
            }
        };
        try
        {
            Refresh();
            dialog.ShowDialog();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           InvalidOperationException or JsonException or ArgumentException)
        {
            MessageBox.Show(this, exception.Message, "Erreur du coffre", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
