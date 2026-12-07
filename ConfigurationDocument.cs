using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using EventGhostDotNet.Core.Configuration;

namespace EventGhostDotNet;

internal enum StartupWindowMode
{
    Show,
    MinimizeToTray
}

/// <summary>
/// Options d'affichage et de filtrage conservées avec la configuration.
/// </summary>
internal sealed class DisplaySettings
{
    public bool ShowToolbar { get; set; } = true;
    public bool AutoExpandOnEvent { get; set; } = true;
    public bool AutoScrollLog { get; set; } = true;
    public bool ShowTime { get; set; } = true;
    public bool DateStamp { get; set; }
    public bool Indent { get; set; }
    public bool ShowMacros { get; set; } = true;
    public bool ShowActions { get; set; } = true;
    public bool ShowDebug { get; set; } = true;
    public bool ShowInformation { get; set; } = true;
    public bool ShowWarning { get; set; } = true;
    public bool ShowError { get; set; } = true;
}

/// <summary>
/// Forme sérialisée de la configuration. <see cref="SchemaVersion"/> permet aux
/// migrations de reconnaître le format d'un fichier au lieu de le deviner.
/// </summary>
internal sealed class ConfigurationDocument
{
    public const int DefaultMacroDetachDelaySeconds = 30;
    public const int MaxMacroDetachDelaySeconds = 4294967;
    private int _macroDetachDelaySeconds = DefaultMacroDetachDelaySeconds;

    public int SchemaVersion { get; set; } = ConfigurationMigrator.CurrentSchemaVersion;
    public ObservableCollection<PluginStartupConfiguration> PluginStartups { get; set; } = [];
    public ObservableCollection<MacroAction> StartupActions { get; set; } = [];
    public ObservableCollection<MacroGroup> MacroGroups { get; set; } = [];
    public ObservableCollection<MacroDefinition> Macros { get; set; } = [];
    public bool StartupSectionExpanded { get; set; } = true;
    public StartupWindowMode StartupWindowMode { get; set; } = StartupWindowMode.Show;
    public DisplaySettings Display { get; set; } = new();

    public int MacroDetachDelaySeconds
    {
        get => _macroDetachDelaySeconds;
        set
        {
            if (value is < 1 or > MaxMacroDetachDelaySeconds)
                throw new JsonException($"Le délai de mise en arrière-plan doit être compris entre 1 et {MaxMacroDetachDelaySeconds} secondes.");
            _macroDetachDelaySeconds = value;
        }
    }

    /// <summary>Chemin explicite de PowerShell 7 ; absent pour la détection automatique.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PowerShellPath { get; set; }
}
