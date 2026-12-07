using EventGhostDotNet.Plugins.Shared;

namespace EventGhostDotNet.Plugins.PostgreSQL;

/// <summary>
/// Coffre du plugin PostgreSQL : un fichier chiffré avec Windows DPAPI par connexion, dans
/// <c>%LOCALAPPDATA%\EventGhostDotNet\secrets\postgresql\&lt;InstanceId&gt;.secret</c>.
/// La configuration du démarrage ne contient donc aucun mot de passe.
/// </summary>
internal sealed class PostgreSqlSecretStore
{
    private static readonly byte[] Entropy = "EventGhostDotNet.PostgreSQL.v1"u8.ToArray();
    private readonly ProtectedJsonStore<PostgreSqlSecrets> _store;

    public PostgreSqlSecretStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EventGhostDotNet", "secrets", "postgresql"))
    {
    }

    internal PostgreSqlSecretStore(string directory)
    {
        _store = new ProtectedJsonStore<PostgreSqlSecrets>(directory, Entropy);
    }

    public Task<PostgreSqlSecrets?> ReadAsync(string instanceId) => _store.ReadAsync(instanceId);

    public Task<PostgreSqlSecrets?> UpdateAsync(
        string instanceId, Func<PostgreSqlSecrets?, PostgreSqlSecrets?> update) =>
        _store.UpdateAsync(instanceId, update);
}

internal sealed record PostgreSqlSecrets(string Password);
