using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using EventGhostDotNet.Core.Configuration;

namespace EventGhostDotNet.Ui.Avalonia;

/// <summary>
/// Lecture en lecture seule de la configuration de l'application, avec la même migration de
/// schéma que l'hôte WPF, mise à plat pour l'affichage en arbre.
/// </summary>
public sealed class ConfigurationPreview
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private ConfigurationPreview(string path, IReadOnlyList<PreviewNode> roots,
        int groupCount, int macroCount, int eventCount, int actionCount, string? error)
    {
        Path = path;
        Roots = roots;
        GroupCount = groupCount;
        MacroCount = macroCount;
        EventCount = eventCount;
        ActionCount = actionCount;
        Error = error;
    }

    /// <summary>Même emplacement que l'hôte WPF.</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EventGhostDotNet",
        "configuration.json");

    public string Path { get; }
    public IReadOnlyList<PreviewNode> Roots { get; }
    public int GroupCount { get; }
    public int MacroCount { get; }
    public int EventCount { get; }
    public int ActionCount { get; }
    public string? Error { get; }

    public static ConfigurationPreview Load(string configurationPath)
    {
        var path = System.IO.Path.GetFullPath(configurationPath);
        try
        {
            if (!File.Exists(path))
                return Failed(path, $"Fichier introuvable : {path}");

            var document = JsonSerializer.Deserialize<PreviewDocument>(
                    ConfigurationMigrator.Normalize(File.ReadAllText(path)), JsonOptions)
                ?? throw new JsonException("Le fichier ne contient pas de configuration.");

            return Build(path, document);
        }
        catch (Exception exception)
        {
            return Failed(path, exception.Message);
        }
    }

    private static ConfigurationPreview Failed(string path, string error) =>
        new(path, [], 0, 0, 0, 0, error);

    private static ConfigurationPreview Build(string path, PreviewDocument document)
    {
        var groups = document.MacroGroups ?? [];
        var macros = document.Macros ?? [];
        var startups = document.PluginStartups ?? [];
        var startupActions = document.StartupActions ?? [];

        var roots = new List<PreviewNode>();
        var startupChildren = new List<PreviewNode>();
        foreach (var startup in startups.Where(startup => startup is not null))
            startupChildren.Add(new PreviewNode(LabelFor(startup.PluginId, startup.IsEnabled),
                string.IsNullOrWhiteSpace(startup.Target) ? startup.ConfigurationId : startup.Target));
        foreach (var action in startupActions.Where(action => action is not null))
            startupChildren.Add(new PreviewNode(LabelFor(action.DisplayName, action.IsEnabled), string.Empty));
        if (startupChildren.Count > 0)
            roots.Add(new PreviewNode("Démarrage", $"{startupChildren.Count} élément(s)", startupChildren));

        var groupsById = new Dictionary<Guid, MacroGroup>();
        foreach (var group in groups.Where(group => group is not null && group.Id != Guid.Empty))
            groupsById.TryAdd(group.Id, group);

        var macroNodesByGroup = groupsById.Keys.ToDictionary(id => id, _ => new List<PreviewNode>());
        var orphanMacros = new List<PreviewNode>();
        foreach (var macro in macros.Where(macro => macro is not null))
        {
            var node = MacroNode(macro);
            if (macro.GroupId != Guid.Empty && macroNodesByGroup.TryGetValue(macro.GroupId, out var siblings))
                siblings.Add(node);
            else
                orphanMacros.Add(node);
        }

        var groupNodes = new Dictionary<Guid, PreviewNode>();
        PreviewNode BuildGroup(MacroGroup group, HashSet<Guid> ancestors)
        {
            if (groupNodes.TryGetValue(group.Id, out var cached))
                return cached;

            ancestors.Add(group.Id);
            var childGroups = new List<PreviewNode>();
            foreach (var child in groups.Where(child => child is not null && child.ParentGroupId == group.Id))
            {
                if (child.Id == group.Id || ancestors.Contains(child.Id))
                    continue;
                childGroups.Add(BuildGroup(child, ancestors));
            }
            ancestors.Remove(group.Id);

            var children = childGroups.Concat(macroNodesByGroup[group.Id]).ToArray();
            var node = new PreviewNode(LabelFor(group.Name, group.IsEnabled),
                $"{macroNodesByGroup[group.Id].Count} macro(s) · {childGroups.Count} sous-groupe(s)",
                children);
            groupNodes[group.Id] = node;
            return node;
        }

        foreach (var group in groups.Where(group => group is not null &&
                     (group.ParentGroupId is null || !groupsById.ContainsKey(group.ParentGroupId.Value))))
            roots.Add(BuildGroup(group, []));

        // Groupes orphelins ou cycliques : visibles à la racine plutôt que perdus.
        foreach (var group in groups.Where(group => group is not null && !groupNodes.ContainsKey(group.Id)))
            roots.Add(BuildGroup(group, []));

        if (orphanMacros.Count > 0)
            roots.Add(new PreviewNode("Macros sans groupe", $"{orphanMacros.Count} macro(s)", orphanMacros));

        return new ConfigurationPreview(path, roots, groups.Count, macros.Count,
            macros.Sum(macro => macro?.EventNames.Count ?? 0),
            macros.Sum(macro => macro?.Actions.Count ?? 0) + startupActions.Count,
            error: null);
    }

    private static PreviewNode MacroNode(MacroDefinition macro)
    {
        var children = new List<PreviewNode>();
        foreach (var macroEvent in macro.EventItems)
            children.Add(new PreviewNode(LabelFor(macroEvent.Name, macroEvent.IsEnabled), "événement"));
        foreach (var action in macro.Actions)
            children.Add(new PreviewNode(LabelFor(action.DisplayName, action.IsEnabled), "action"));

        var events = macro.EventNames.Count == 0 ? "aucun événement" : string.Join(", ", macro.EventNames);
        if (events.Length > 70)
            events = events[..69] + "…";
        return new PreviewNode(LabelFor(macro.Name, macro.IsEnabled),
            $"{events} · {macro.Actions.Count} action(s)", children);
    }

    private static string LabelFor(string label, bool isEnabled) =>
        string.IsNullOrWhiteSpace(label) ? "(sans nom)" : isEnabled ? label : label + " (désactivé)";

    /// <summary>Forme lue du fichier ; seuls les champs affichés sont repris.</summary>
    private sealed class PreviewDocument
    {
        public List<PluginStartupConfiguration>? PluginStartups { get; set; }
        public List<MacroAction>? StartupActions { get; set; }
        public List<MacroGroup>? MacroGroups { get; set; }
        public List<MacroDefinition>? Macros { get; set; }
    }
}

/// <summary>Ligne de l'arbre : un groupe, une macro, un événement, une action ou un démarrage.</summary>
public sealed class PreviewNode
{
    public PreviewNode(string label, string detail, IReadOnlyList<PreviewNode>? children = null)
    {
        Label = label;
        Detail = detail;
        Children = children ?? [];
    }

    public string Label { get; }
    public string Detail { get; }
    public IReadOnlyList<PreviewNode> Children { get; }
}
