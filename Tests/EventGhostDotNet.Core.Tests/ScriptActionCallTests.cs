using System.Text.Json;
using EventGhostDotNet.Core.Macros;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class ScriptActionCallTests
{
    private static ScriptActionCall Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ScriptActionCall.Parse(document.RootElement);
    }

    [Fact]
    public void Un_appel_complet_transmet_plugin_action_valeur_et_cible() =>
        Assert.Equal(
            new ScriptActionCall("PostgreSQL", "Query", "{\"Sql\":\"SELECT 1\"}", "cible"),
            Parse("""{"Operation":"Action","Name":"PostgreSQL","Value":{"ActionId":"Query","Value":{"Sql":"SELECT 1"},"Target":"cible"}}"""));

    [Fact]
    public void Une_valeur_chaine_est_transmise_telle_quelle() =>
        Assert.Equal("SELECT 1", Parse(
            """{"Operation":"Action","Name":"Wallpaper","Value":{"ActionId":"Definir","Value":"SELECT 1"}}""").Value);

    [Fact]
    public void Une_valeur_absente_devient_une_chaine_vide() =>
        Assert.Equal(string.Empty, Parse(
            """{"Operation":"Action","Name":"PostgreSQL","Value":{"ActionId":"Query"}}""").Value);

    [Fact]
    public void Un_plugin_absent_est_refuse() =>
        Assert.Throws<InvalidOperationException>(() => Parse(
            """{"Operation":"Action","Value":{"ActionId":"Query","Value":"x"}}"""));

    [Fact]
    public void Une_action_absente_est_refusee() =>
        Assert.Throws<InvalidOperationException>(() => Parse(
            """{"Operation":"Action","Name":"PostgreSQL","Value":{"Value":"x"}}"""));
}
