using System.Text;
using EventGhostDotNet.Core.Secrets;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class SecretVaultTests
{
    [Fact]
    public void Secrets_sont_chiffres_persistants_et_sensibles_a_la_casse()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-vault-{Guid.NewGuid():N}");
        try
        {
            var vault = new SecretVault(directory);
            vault.Set("Token", "valeur-confidentielle");
            vault.Set("token", "autre");
            var reloaded = new SecretVault(directory);
            Assert.Equal("valeur-confidentielle", reloaded.Get("Token"));
            Assert.Equal("autre", reloaded.Get("token"));
            Assert.Equal(new[] { "Token", "token" }, reloaded.GetNames());
            Assert.DoesNotContain("valeur-confidentielle", Encoding.UTF8.GetString(
                File.ReadAllBytes(Path.Combine(directory, "vault.secret"))));
            Assert.True(reloaded.Remove("Token"));
            Assert.Throws<InvalidOperationException>(() => reloaded.Get("Token"));
            Assert.Equal("autre", reloaded.Get("token"));
            Assert.False(reloaded.Remove("Token"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("nom.invalide")]
    [InlineData("1nom")]
    public void Noms_invalides_sont_refuses(string name)
    {
        var vault = new SecretVault(Path.Combine(Path.GetTempPath(), $"eg-vault-{Guid.NewGuid():N}"));
        Assert.Throws<ArgumentException>(() => vault.Set(name, "valeur"));
    }

    [Fact]
    public void Ecritures_concurrentes_ne_perdent_pas_de_secret()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"eg-vault-{Guid.NewGuid():N}");
        try
        {
            var vault = new SecretVault(directory);
            Parallel.For(0, 12, index => vault.Set($"Token{index}", $"valeur{index}"));
            for (var index = 0; index < 12; index++)
                Assert.Equal($"valeur{index}", vault.Get($"Token{index}"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
