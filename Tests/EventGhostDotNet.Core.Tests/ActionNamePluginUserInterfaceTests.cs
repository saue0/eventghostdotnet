using EventGhostDotNet.PluginContracts;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class ActionNamePluginUserInterfaceTests
{
    [Fact]
    public void Sans_dialogue_du_plugin_le_nom_et_la_variable_sont_proposes_et_enregistres()
    {
        var inner = new CaptureUi
        {
            Values =
            {
                ["__EventGhostDotNet_ActionName"] = "  Véhicules  ",
                ["__EventGhostDotNet_ResultVariable"] = "vehicules"
            }
        };
        var variableUi = new ResultVariablePluginUserInterface(inner, "ancienne");
        var ui = new ActionNamePluginUserInterface(variableUi, "Ancien nom");

        Assert.True(ui.EnsureDialogShown());

        var fields = Assert.Single(inner.Dialogs).Body.OfType<UiField>().ToArray();
        Assert.Equal(2, fields.Length);
        Assert.Equal("__EventGhostDotNet_ActionName", fields[0].Key);
        Assert.Equal("Ancien nom", fields[0].Value);
        Assert.True(fields[0].InlineLabel);
        Assert.Equal("__EventGhostDotNet_ResultVariable", fields[1].Key);
        Assert.Equal("ancienne", fields[1].Value);
        Assert.Equal("Véhicules", ui.Name);
        Assert.Equal("vehicules", variableUi.ResultVariable);
    }

    [Fact]
    public void Sans_variable_l_annulation_du_dialogue_annule_la_configuration()
    {
        var inner = new CaptureUi { Cancel = true };
        var ui = new ActionNamePluginUserInterface(inner, "Nom existant");

        Assert.False(ui.EnsureDialogShown());
        Assert.Single(Assert.Single(inner.Dialogs).Body.OfType<UiField>());
        Assert.Equal("Nom existant", ui.Name);
    }

    [Fact]
    public void Avec_variable_l_annulation_conserve_les_valeurs_existantes()
    {
        var inner = new CaptureUi { Cancel = true };
        var variableUi = new ResultVariablePluginUserInterface(inner, "ancienne");
        var ui = new ActionNamePluginUserInterface(variableUi, "Nom existant");

        Assert.False(ui.EnsureDialogShown());
        Assert.Equal("Nom existant", ui.Name);
        Assert.Equal("ancienne", variableUi.ResultVariable);
        Assert.Equal(2, Assert.Single(inner.Dialogs).Body.OfType<UiField>().Count());
    }

    [Theory]
    [InlineData("  rotation  ", "rotation")]
    [InlineData("   ", null)]
    public void Sans_variable_le_nom_reste_facultatif(string input, string? expected)
    {
        var inner = new CaptureUi { Values = { ["__EventGhostDotNet_ActionName"] = input } };
        var ui = new ActionNamePluginUserInterface(inner, null);

        Assert.True(ui.EnsureDialogShown());

        Assert.Single(Assert.Single(inner.Dialogs).Body.OfType<UiField>());
        Assert.Equal(expected, ui.Name);
    }

    [Fact]
    public void Un_dialogue_du_plugin_ne_provoque_pas_de_second_dialogue()
    {
        var inner = new CaptureUi
        {
            Values =
            {
                ["__EventGhostDotNet_ActionName"] = "Nom",
                ["Champ"] = "Valeur"
            }
        };
        var ui = new ActionNamePluginUserInterface(inner, null);

        var result = ui.ShowDialog(new UiDialog("Plugin", [new UiField("Champ", "Champ")]));

        Assert.NotNull(result);
        Assert.Equal("Valeur", result.Get("Champ"));
        Assert.Null(result.Get("__EventGhostDotNet_ActionName"));
        Assert.Equal("Nom", ui.Name);
        Assert.True(ui.EnsureDialogShown());
        Assert.Single(inner.Dialogs);
    }

    private sealed class CaptureUi : IPluginUserInterface
    {
        public List<UiDialog> Dialogs { get; } = [];
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public bool Cancel { get; init; }

        public UiResult? ShowDialog(UiDialog dialog)
        {
            Dialogs.Add(dialog);
            return Cancel ? null : new UiResult(Values,
                new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, string>>>());
        }

        public void ShowMessage(string message, string title) { }
        public bool Confirm(string message, string title) => false;
    }
}
