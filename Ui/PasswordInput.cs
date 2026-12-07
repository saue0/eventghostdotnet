using System.Windows;
using System.Windows.Controls;

namespace EventGhostDotNet.Ui;

internal sealed class PasswordInput : Grid
{
    private readonly TextBlock _indicator;
    private bool _hasStoredValue;

    public PasswordInput()
    {
        Input = new PasswordBox { Margin = new Thickness(0) };
        _indicator = new TextBlock
        {
            Text = "*****",
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        Children.Add(Input);
        Children.Add(_indicator);
        Input.PasswordChanged += (_, _) => RefreshIndicator();
    }

    public PasswordBox Input { get; }

    public bool HasStoredValue
    {
        get => _hasStoredValue;
        set
        {
            _hasStoredValue = value;
            RefreshIndicator();
        }
    }

    private void RefreshIndicator() =>
        _indicator.Visibility = _hasStoredValue && Input.Password.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
}
