using EventGhostDotNet.Plugins.Shared;

namespace EventGhostDotNet.Plugins.Bluelink;

internal sealed class BluelinkSecretStore
{
    private static readonly byte[] Entropy =
        "EventGhostDotNet.Bluelink.v1"u8.ToArray();
    private readonly ProtectedJsonStore<BluelinkSecrets> _store;

    public BluelinkSecretStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EventGhostDotNet", "secrets", "bluelink"))
    {
    }

    internal BluelinkSecretStore(string directory) =>
        _store = new ProtectedJsonStore<BluelinkSecrets>(directory, Entropy);

    public Task<BluelinkSecrets?> ReadAsync(string instanceId) => _store.ReadAsync(instanceId);

    public Task<BluelinkSecrets?> UpdateAsync(
        string instanceId, Func<BluelinkSecrets?, BluelinkSecrets?> update) =>
        _store.UpdateAsync(instanceId, update);
}
