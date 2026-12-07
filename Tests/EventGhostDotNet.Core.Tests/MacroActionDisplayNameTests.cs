using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class MacroActionDisplayNameTests
{
    [Fact]
    public void Nom_personnalise_conserve_le_prefixe_de_l_action()
    {
        var action = new MacroAction
        {
            Kind = MacroActionKind.Log,
            Value = "détail",
            Name = "Mon libellé"
        };

        Assert.Equal("Journaliser : Mon libellé", action.DisplayName);
    }

    [Fact]
    public void Nom_PowerShell_conserve_le_prefixe_de_type()
    {
        var action = new MacroAction
        {
            Kind = MacroActionKind.PowerShell,
            Value = "Write-Output 'détail'",
            Name = "Mon script"
        };

        Assert.Equal("Script PowerShell : Mon script", action.DisplayName);
    }

    [Fact]
    public void Nom_vide_conserve_le_libelle_par_defaut()
    {
        var action = new MacroAction
        {
            Kind = MacroActionKind.Log,
            Value = "détail",
            Name = " "
        };

        Assert.Equal("Journaliser : détail", action.DisplayName);
    }
}
