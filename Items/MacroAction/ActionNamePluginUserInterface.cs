using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet;

internal sealed class ActionNamePluginUserInterface(IPluginUserInterface inner, string? initialName)
    : IPluginUserInterface
{
    private const string FieldKey = "__EventGhostDotNet_ActionName";
    public string? Name { get; private set; } = initialName;
    private bool _shown;

    public bool EnsureDialogShown() =>
        _shown || ShowDialog(new UiDialog("Configuration de l'action", [], "Enregistrer")) is not null;

    public UiResult? ShowDialog(UiDialog dialog)
    {
        if (dialog.Body.OfType<UiField>().Any(field => field.Key == FieldKey))
            throw new InvalidOperationException("Le dialogue du plugin utilise un nom de champ réservé.");
        var extended = dialog with
        {
            Body = [new UiField(FieldKey, "Nom de l'action (facultatif) :", Value: Name) { InlineLabel = true },
                .. dialog.Body],
            Action = dialog.Action is null
                ? null
                : dialog.Action with
                {
                    Run = values => dialog.Action.Run(
                        values.Where(pair => pair.Key != FieldKey)
                            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal))
                }
        };
        _shown = true;
        var result = inner.ShowDialog(extended);
        if (result is null)
            return null;

        var name = result.Get(FieldKey);
        Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var values = result.Values
            .Where(pair => pair.Key != FieldKey)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return new UiResult(values, result.Collections);
    }

    public void ShowMessage(string message, string title) => inner.ShowMessage(message, title);
    public bool Confirm(string message, string title) => inner.Confirm(message, title);
}

internal sealed class ResultVariablePluginUserInterface(IPluginUserInterface inner, string? initialValue)
    : IPluginUserInterface
{
    private const string FieldKey = "__EventGhostDotNet_ResultVariable";
    public string? ResultVariable { get; private set; } = initialValue;

    public UiResult? ShowDialog(UiDialog dialog)
    {
        if (dialog.Body.OfType<UiField>().Any(field => field.Key == FieldKey))
            throw new InvalidOperationException("Le dialogue du plugin utilise un nom de champ réservé.");
        var extended = dialog with
        {
            Body = [.. dialog.Body, new UiField(FieldKey,
                "Enregistrer le résultat dans une variable (facultatif) :", UiFieldKind.Text, ResultVariable)]
        };
        var result = inner.ShowDialog(extended);
        if (result is not null)
        {
            var value = result.Get(FieldKey);
            ResultVariable = string.IsNullOrWhiteSpace(value) ? null : value;
        }
        return result;
    }

    public void ShowMessage(string message, string title) => inner.ShowMessage(message, title);
    public bool Confirm(string message, string title) => inner.Confirm(message, title);
}
