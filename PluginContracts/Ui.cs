using System.Globalization;

namespace EventGhostDotNet.PluginContracts;

/// <summary>
/// Description déclarative d'une boîte de dialogue. Le plugin décrit la structure et la politique
/// (validation, libellés) ; l'hôte la dessine avec son propre toolkit, ce qui garde le plugin
/// indépendant de l'interface finale.
/// </summary>
public sealed record UiDialog(
    string Title,
    IReadOnlyList<UiNode> Body,
    string SubmitLabel = "Enregistrer",
    Func<UiResult, string?>? Validate = null,
    UiDialogAction? Action = null)
{
    /// <summary>Largeur initiale souhaitée, en unités indépendantes de la résolution.</summary>
    public double? InitialWidth { get; init; }
}

/// <summary>
/// Retour d'un <see cref="UiDialogAction"/> : le message est affiché par l'hôte, et
/// <see cref="IsError"/> choisit simplement l'icône (avertissement ou information).
/// </summary>
public sealed record UiActionFeedback(string Message, bool IsError = false);

/// <summary>
/// Bouton secondaire d'une boîte de dialogue, placé à côté d'Annuler. Il reçoit les valeurs saisies
/// au moment du clic et retourne un message sans fermer la boîte : un plugin peut ainsi vérifier une
/// connexion, un chemin ou un service avant d'enregistrer.
/// </summary>
public sealed record UiDialogAction(
    string Label,
    Func<IReadOnlyDictionary<string, string>, UiActionFeedback> Run);

/// <summary>Élément d'une boîte de dialogue déclarative.</summary>
public abstract record UiNode;

/// <summary>Paragraphe de texte explicatif.</summary>
public sealed record UiText(string Text) : UiNode;

public enum UiFieldKind
{
    Text,
    Password,
    Integer,
    Boolean,
    Choice,
    /// <summary>Chemin de fichier ou de dossier, avec un bouton qui ouvre le sélecteur natif.</summary>
    Path,
    Multiline
}

public sealed record UiChoice(string Value, string Label);

/// <summary>
/// Champ de saisie. La valeur transite sous forme de chaîne ; <see cref="UiResult"/> propose des
/// accesseurs typés pour la relire. <see cref="VisibleWhen"/> masque le champ selon les autres valeurs
/// du dialogue (par exemple le type de planification sélectionné) et <see cref="Hint"/> affiche une
/// ligne d'aide recalculée à chaque modification. Un champ <see cref="UiFieldKind.Path"/> ouvre le
/// sélecteur natif décrit par <see cref="Picker"/> et <see cref="Filter"/>. <see cref="InlineLabel"/>
/// place son libellé à gauche du champ ; <see cref="UiFieldKind.Multiline"/> fournit un éditeur
/// multiligne avec barres de défilement. Pour un mot de passe, <see cref="HasStoredValue"/> affiche
/// un indicateur sans transmettre le secret enregistré comme valeur du champ.
/// </summary>
public sealed record UiField(
    string Key,
    string Label,
    UiFieldKind Kind = UiFieldKind.Text,
    string? Value = null,
    IReadOnlyList<UiChoice>? Choices = null,
    Func<IReadOnlyDictionary<string, string>, bool>? VisibleWhen = null,
    Func<IReadOnlyDictionary<string, string>, string?>? Hint = null,
    UiPickerKind Picker = UiPickerKind.Files,
    string? Filter = null) : UiNode
{
    public bool InlineLabel { get; init; }
    public bool HasStoredValue { get; init; }
}

public enum UiPickerKind
{
    Files,
    Folders
}

/// <summary>Résultat d'un filtre de sélection : chemins acceptés et message facultatif à afficher.</summary>
public sealed record UiPickerFilterResult(IReadOnlyList<string> Accepted, string? Message = null);

public enum UiCollectionActionKind
{
    /// <summary>Ouvre la sélection de fichiers ou de dossiers et ajoute les chemins retenus.</summary>
    AddFromPicker,
    /// <summary>Ajoute un élément vide, ou construit par <see cref="UiCollectionAction.FollowUp"/>.</summary>
    AddItem,
    RemoveSelected,
    MoveUp,
    MoveDown,
    /// <summary>Modifie l'élément sélectionné avec <see cref="UiCollectionAction.FollowUp"/>.</summary>
    EditSelected
}

/// <summary>
/// Bouton d'une collection. <see cref="ValueKey"/> désigne le champ qui reçoit le chemin pour
/// <see cref="UiCollectionActionKind.AddFromPicker"/> ; <see cref="FollowUp"/> fournit le sous-dialogue
/// dont les valeurs initialisent ou remplacent celles de l'élément ; <see cref="Defaults"/> initialise
/// l'élément créé par <see cref="UiCollectionActionKind.AddItem"/>.
/// </summary>
public sealed record UiCollectionAction(
    string Label,
    UiCollectionActionKind Kind,
    string? ValueKey = null,
    UiPickerKind Picker = UiPickerKind.Files,
    string? Filter = null,
    bool Multiselect = false,
    Func<IReadOnlyList<string>, UiPickerFilterResult>? FilterPaths = null,
    Func<IReadOnlyDictionary<string, string>, UiDialog?>? FollowUp = null,
    IReadOnlyDictionary<string, string>? Defaults = null);

public sealed record UiItem(IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Liste éditable : ajout, retrait, réordonnancement et édition des éléments. <see cref="Display"/>
/// calcule le libellé de chaque ligne à partir de ses valeurs ; <see cref="ItemFields"/> ajoute un
/// panneau d'édition de l'élément sélectionné.
/// </summary>
public sealed record UiCollection(
    string Key,
    IReadOnlyList<UiItem> Items,
    IReadOnlyList<UiCollectionAction> Actions,
    string? Title = null,
    IReadOnlyList<UiField>? ItemFields = null,
    bool AllowMultipleSelection = false,
    Func<IReadOnlyDictionary<string, string>, string>? Display = null,
    double MinHeight = 160) : UiNode;

/// <summary>Valeurs retournées par une boîte de dialogue déclarative acceptée.</summary>
public sealed class UiResult
{
    public UiResult(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> collections)
    {
        Values = values;
        Collections = collections;
    }

    public IReadOnlyDictionary<string, string> Values { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>> Collections { get; }

    public string? Get(string key) => Values.TryGetValue(key, out var value) ? value : null;

    public bool GetBoolean(string key) => bool.TryParse(Get(key), out var value) && value;

    public int? GetInteger(string key) =>
        int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    public IReadOnlyList<IReadOnlyDictionary<string, string>> GetItems(string key) =>
        Collections.TryGetValue(key, out var items) ? items : [];

    public IReadOnlyList<string> GetItemValues(string collectionKey, string itemKey) =>
        GetItems(collectionKey)
            .Select(item => item.TryGetValue(itemKey, out var value) ? value : null)
            .OfType<string>()
            .ToArray();
}
