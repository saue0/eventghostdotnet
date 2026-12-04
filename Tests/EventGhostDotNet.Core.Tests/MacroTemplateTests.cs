using System.Text.Json;
using EventGhostDotNet.Core.Macros;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class MacroTemplateTests
{
    [Fact]
    public void Jeton_du_resultat_est_remplace()
    {
        Assert.Equal("Vous avez répondu Oui", MacroTemplate.Expand(
            "Vous avez répondu {{$eg.result}}", path => path == "result" ? "Oui" : null));
    }

    [Fact]
    public void Plusieurs_jetons_et_espaces_sont_acceptes()
    {
        Assert.Equal("A = 1, B = 2", MacroTemplate.Expand(
            "A = {{ $eg.first }}, B = {{$EG.second}}",
            path => path switch { "first" => "1", "second" => "2", _ => null }));
    }

    [Fact]
    public void Valeur_absente_donne_une_chaine_vide()
    {
        Assert.Equal("Vous avez répondu ", MacroTemplate.Expand(
            "Vous avez répondu {{$eg.result}}", _ => string.Empty));
    }

    [Fact]
    public void Jeton_inconnu_est_conserve()
    {
        Assert.Equal("{{$eg.inconnu}}", MacroTemplate.Expand("{{$eg.inconnu}}", _ => null));
    }

    [Fact]
    public void Texte_sans_jeton_est_inchange()
    {
        Assert.Equal("Texte simple", MacroTemplate.Expand("Texte simple", _ => "valeur"));
    }

    [Fact]
    public void Chemin_de_variable_est_transmis_tel_quel()
    {
        Assert.Equal("valeur", MacroTemplate.Expand(
            "{{$eg.variable.Ma Variable}}", path => path == "variable.Ma Variable" ? "valeur" : null));
    }

    [Fact]
    public void Une_valeur_json_est_lisible_par_propriete()
    {
        using var document = JsonDocument.Parse("""{"status":"ok","count":3}""");

        Assert.Equal("ok", MacroValueFormatter.FormatPath(document.RootElement, "status"));
        Assert.Equal("3", MacroValueFormatter.FormatPath(document.RootElement, "count"));
    }

    [Fact]
    public void Les_chemins_json_acceptent_les_objets_et_tableaux()
    {
        using var document = JsonDocument.Parse("""{"users":[{"name":"Alice"}]}""");

        Assert.Equal("Alice", MacroValueFormatter.FormatPath(document.RootElement, "users[0].name"));
        Assert.Null(MacroValueFormatter.FormatPath(document.RootElement, "users[1].name"));
        Assert.Equal("Alice", MacroValueFormatter.FormatPath(document.RootElement, "USERS[0].NAME"));
    }

    [Fact]
    public void Le_chemin_d_une_variable_json_preserve_le_nom_exact()
    {
        using var document = JsonDocument.Parse("""{"details":{"city":"Montréal"}}""");
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["profile.with.dot"] = document.RootElement.Clone(),
            ["profile"] = document.RootElement.Clone()
        };

        Assert.Equal("""{"details":{"city":"Montréal"}}""",
            MacroValueFormatter.FormatVariablePath(variables, "profile.with.dot"));
        Assert.Equal("Montréal",
            MacroValueFormatter.FormatVariablePath(variables, "profile.with.dot.details.city"));
    }
}
