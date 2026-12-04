using EventGhostDotNet.PluginContracts;
using EventGhostDotNet.Plugins.Shared;

namespace EventGhostDotNet.Core.Secrets;

public sealed class SecretVault
{
    private const string StoreKey = "vault";
    private static readonly byte[] Entropy = "EventGhostDotNet.SecretVault.v1"u8.ToArray();
    private readonly ProtectedJsonStore<Dictionary<string, string>> _store;

    public SecretVault(string directory) => _store = new(directory, Entropy);

    public IReadOnlyList<string> GetNames() =>
        (_store.ReadAsync(StoreKey).GetAwaiter().GetResult() ?? new(StringComparer.Ordinal))
        .Keys.Order(StringComparer.Ordinal).ToArray();

    public string Get(string name)
    {
        ValidateName(name);
        var secrets = _store.ReadAsync(StoreKey).GetAwaiter().GetResult();
        return secrets is not null && secrets.TryGetValue(name, out var value)
            ? value
            : throw new InvalidOperationException($"Le secret « {name} » est introuvable.");
    }

    public void Set(string name, string value)
    {
        ValidateName(name);
        ArgumentNullException.ThrowIfNull(value);
        _store.UpdateAsync(StoreKey, secrets =>
        {
            secrets ??= new Dictionary<string, string>(StringComparer.Ordinal);
            secrets[name] = value;
            return secrets;
        }).GetAwaiter().GetResult();
    }

    public bool Remove(string name)
    {
        ValidateName(name);
        var removed = false;
        _store.UpdateAsync(StoreKey, secrets =>
        {
            if (secrets is null)
                return null;
            removed = secrets.Remove(name);
            return removed ? secrets : null;
        }).GetAwaiter().GetResult();
        return removed;
    }

    private static void ValidateName(string name)
    {
        if (!SecretName.IsValid(name))
            throw new ArgumentException("Le nom du secret doit commencer par une lettre ou « _ » et contenir seulement des lettres, des chiffres ou « _ ».", nameof(name));
    }
}
