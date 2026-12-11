using System.Text.Json.Serialization;
using EventGhostDotNet.Core.Macros;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet;

public sealed class MacroAction : ConfigurationItem
{
    private bool _isEnabled = true;
    private string? _name;
    private string? _systemDisplayName;
    private string? _pluginDisplayName;

    public Guid Id { get; set; } = Guid.NewGuid();
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
                return;
            _isEnabled = value;
            NotifyChanged();
        }
    }

    public MacroActionKind Kind { get; set; }
    public string Value { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name
    {
        get => _name;
        set
        {
            if (_name == value)
                return;
            _name = value;
            NotifyChanged(nameof(DisplayName));
        }
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActivationTargetKind? ActivationTarget { get; set; }
    public string PluginId { get; set; } = string.Empty;
    public string ActionId { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UnlimitedExecution { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseWindowsPowerShell { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FormatJson { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationBadgeMode? ApplicationBadgeMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationBadgeColor? ApplicationBadgeColor { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LogLevel? LogLevel { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InstanceId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NotificationKey { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResultVariable { get; set; }

    [JsonIgnore]
    public string? PluginDisplayName
    {
        get => _pluginDisplayName;
        set
        {
            if (_pluginDisplayName == value)
                return;
            _pluginDisplayName = value;
            NotifyChanged(nameof(DisplayName));
        }
    }

    [JsonIgnore]
    public string? SystemDisplayName
    {
        get => _systemDisplayName;
        set
        {
            if (_systemDisplayName == value)
                return;
            _systemDisplayName = value;
            NotifyChanged(nameof(DisplayName));
        }
    }

    [JsonIgnore]
    public string DisplayName => Kind switch
    {
        MacroActionKind.Log => DisplayNameWithName("Journaliser", $"Journaliser : {Value}"),
        MacroActionKind.Delay => DisplayNameWithName("Attendre", $"Attendre : {Value} ms"),
        MacroActionKind.Beep => DisplayNameWithName("Émettre un signal sonore", "Émettre un signal sonore"),
        MacroActionKind.RaiseEvent => DisplayNameWithName("Déclencher l'événement", $"Déclencher l'événement : {Target}"),
        MacroActionKind.ShowMessage => DisplayNameWithName("Afficher un message", $"Afficher un message : {Value}"),
        MacroActionKind.Notify => DisplayNameWithName("Afficher une notification",
            $"Afficher une notification : {Value.Split(['\r', '\n'], 2)[0]}"),
        MacroActionKind.AskYesNo => DisplayNameWithName("Question Oui/Non", $"Question Oui/Non : {Value}"),
        MacroActionKind.Stop => DisplayNameWithName("Arrêter la macro", "Arrêter la macro"),
        MacroActionKind.OpenUrl => DisplayNameWithName("Ouvrir l'URL", $"Ouvrir l'URL : {Value}"),
        MacroActionKind.PowerShell => DisplayNameWithName("Script PowerShell", Value.Split(['\r', '\n'], 2)[0]),
        MacroActionKind.CopyVariable => DisplayNameWithName("Copier",
            $"Copier {(Value.Length == 0 ? "le résultat" : $"« {Value} »")} vers « {Target} »"),
        MacroActionKind.DisplayInputSource => DisplayNameWithName("Entrée écran", $"Entrée écran : {Target} → {Value}"),
        MacroActionKind.LogitechStart => DisplayNameWithName("Logitech — démarrer l'écoute",
            $"Logitech — démarrer l'écoute : {Value}"),
        MacroActionKind.LogitechChangeHost => DisplayNameWithName("Logitech — changer d'hôte",
            $"Logitech — changer d'hôte : {Value}"),
        MacroActionKind.LogitechSendRaw => DisplayNameWithName("Logitech — envoyer HID",
            $"Logitech — envoyer HID : {Value}"),
        MacroActionKind.Plugin => DisplayNameWithName($"{PluginId} — {ActionId}",
            PluginDisplayName ?? $"{PluginId} — {ActionId} : {Value}"),
        MacroActionKind.EnableMacro or MacroActionKind.DisableMacro or
        MacroActionKind.EnableAction or MacroActionKind.DisableAction or
        MacroActionKind.ActivateItem or MacroActionKind.DeactivateItem =>
            DisplayNameWithName(SystemActionExecutor.SystemActionName(Kind),
                SystemDisplayName ?? "Action système : cible indisponible"),
        MacroActionKind.SetApplicationBadge =>
            DisplayNameWithName(SystemActionExecutor.SystemActionName(Kind),
                SystemDisplayName ?? SystemActionExecutor.SystemActionName(Kind)),
        MacroActionKind.Jump or MacroActionKind.If or MacroActionKind.IfJump =>
            DisplayNameWithName(SystemActionExecutor.SystemActionName(Kind),
                SystemDisplayName ?? "Branchement système : configuration indisponible"),
        _ => DisplayNameWithName(Kind.ToString(), Kind.ToString())
    };

    private string DisplayNameWithName(string prefix, string fallback) =>
        string.IsNullOrWhiteSpace(Name) ? fallback : $"{prefix} : {Name}";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JumpMode? JumpMode { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IfComparison? IfComparison { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IfLeft { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConditionalJumpMode? IfBranchMode { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConditionalJumpMode? ElseBranchMode { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ElseTarget { get; set; }
}

public enum MacroActionKind
{
    Log,
    Delay,
    Beep,
    ShowMessage,
    Notify,
    AskYesNo,
    Stop,
    OpenUrl,
    PowerShell,
    DisplayInputSource,
    LogitechStart,
    LogitechChangeHost,
    LogitechSendRaw,
    Plugin,
    EnableMacro,
    DisableMacro,
    EnableAction,
    DisableAction,
    Jump,
    If,
    RaiseEvent,
    ActivateItem,
    DeactivateItem,
    IfJump,
    CopyVariable,
    SetApplicationBadge
}

public enum ApplicationBadgeMode
{
    Dot,
    Count,
    Clear
}

public enum ActivationTargetKind
{
    Group,
    Macro,
    Event,
    Action,
    PluginStartup
}

public enum JumpMode
{
    CallAndStop,
    CallAndResume,
    GotoAction
}

public enum IfComparison
{
    Equals,
    Contains,
    NotEquals
}

public enum ConditionalJumpMode
{
    GotoAction,
    Continue,
    Stop,
    GotoMacro
}
