using Avalonia.Controls;

namespace EventGhostDotNet.Ui.Avalonia;

public partial class MainWindow : Window
{
    private readonly ConfigurationPreview _preview;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(string? configurationPath)
    {
        InitializeComponent();
        _preview = ConfigurationPreview.Load(configurationPath ?? ConfigurationPreview.DefaultPath);
        DataContext = this;
    }

    public IReadOnlyList<PreviewNode> Roots => _preview.Roots;

    public string ConfigurationPath => _preview.Path;

    public string Summary => _preview.Error
        ?? $"{_preview.GroupCount} groupe(s) · {_preview.MacroCount} macro(s) · " +
           $"{_preview.EventCount} événement(s) · {_preview.ActionCount} action(s)";
}
