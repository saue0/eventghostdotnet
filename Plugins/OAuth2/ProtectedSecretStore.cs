using EventGhostDotNet.Plugins.Shared;

namespace EventGhostDotNet.Plugins.OAuth2;

internal sealed class ProtectedSecretStore
{
    private static readonly byte[] Entropy =
        "EventGhostDotNet.OAuth2.v1"u8.ToArray();
    private readonly ProtectedJsonStore<OAuth2Secrets> _store;

    public ProtectedSecretStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EventGhostDotNet", "secrets", "oauth2"))
    {
    }

    internal ProtectedSecretStore(string directory) =>
        _store = new ProtectedJsonStore<OAuth2Secrets>(directory, Entropy);

    public Task<OAuth2Secrets?> ReadAsync(string instanceId) => _store.ReadAsync(instanceId);

    public Task<OAuth2Secrets?> UpdateAsync(
        string instanceId, Func<OAuth2Secrets?, OAuth2Secrets?> update) =>
        _store.UpdateAsync(instanceId, update);
}
