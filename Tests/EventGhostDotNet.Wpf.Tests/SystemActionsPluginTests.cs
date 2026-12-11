using EventGhostDotNet.PluginContracts;
using Xunit;

namespace EventGhostDotNet.Wpf.Tests;

public sealed class SystemActionsPluginTests
{
    [Fact]
    public void Declare_les_effets_systeme_sans_actions_de_controle_de_flux()
    {
        var plugin = new SystemActionsPlugin();
        var ids = plugin.Actions.Select(action => action.Id).ToArray();

        Assert.Equal(
            ["SetApplicationBadge", "Notify", "Log", "RaiseEvent",
                "ShowMessage", "Beep", "OpenUrl", "AskYesNo"],
            ids);
        Assert.DoesNotContain("Jump", ids);
        Assert.DoesNotContain("If", ids);
    }

    [Fact]
    public async Task Execute_une_notification_par_le_plugin_systeme()
    {
        var system = new CapturingSystemActionService();
        var host = new Host(new CapturingBadgeService()) { SystemActions = system };
        var plugin = new SystemActionsPlugin();

        await plugin.ExecuteActionAsync(
            new PluginActionData(
                "Notify",
                """{"Title":"Teams","Message":"Disponible","Key":"teams-status"}""",
                string.Empty),
            host,
            CancellationToken.None);

        Assert.Equal(("Teams", "Disponible", "teams-status"), Assert.Single(system.Notifications));
        Assert.Equal("Disponible", host.Result);
    }

    [Fact]
    public async Task Execute_la_pastille_par_le_contrat_IPlugin()
    {
        var badges = new CapturingBadgeService();
        var host = new Host(badges);
        var plugin = new SystemActionsPlugin();

        await plugin.ExecuteActionAsync(
            new PluginActionData(
                "SetApplicationBadge",
                """{"Mode":"Count","Color":"Blue","Count":12}""",
                string.Empty),
            host,
            CancellationToken.None);

        var badge = Assert.Single(badges.Values);
        Assert.Equal(ApplicationBadgeMode.Count, badge.Mode);
        Assert.Equal(12, badge.Count);
        Assert.Equal(ApplicationBadgeColor.Blue, badge.Color);
        Assert.Equal(12, host.Result);
    }

    [Fact]
    public async Task Un_compteur_nul_masque_la_pastille()
    {
        var badges = new CapturingBadgeService();
        var plugin = new SystemActionsPlugin();

        await plugin.ExecuteActionAsync(
            new PluginActionData(
                "SetApplicationBadge",
                """{"Mode":"Count","Color":"Green","Count":0}""",
                string.Empty),
            new Host(badges),
            CancellationToken.None);

        var badge = Assert.Single(badges.Values);
        Assert.Equal(ApplicationBadgeMode.Clear, badge.Mode);
        Assert.Null(badge.Count);
        Assert.Equal(ApplicationBadgeColor.Green, badge.Color);
    }

    [Fact]
    public async Task Le_runtime_resout_System_comme_plugin_integre()
    {
        var runtime = new PluginRuntime();

        var plugin = runtime.Find("system");

        Assert.NotNull(plugin);
        Assert.Contains(plugin.Actions, action => action.Id == "SetApplicationBadge");
    }

    private sealed class Host(IApplicationBadgeService badges) : IPluginHost
    {
        public IPluginUserInterface UserInterface => throw new NotSupportedException();
        public IApplicationBadgeService ApplicationBadges => badges;
        public ISystemActionService? SystemActions { get; init; }
        public object? Result { get; set; }
        public void Log(string message) { }
        public void RaiseEvent(string name, string? payload) => throw new NotSupportedException();
        public IReadOnlyList<PluginActionData> GetConfiguredActions(string pluginId) => [];
    }

    private sealed class CapturingBadgeService : IApplicationBadgeService
    {
        public List<(ApplicationBadgeMode Mode, int? Count, ApplicationBadgeColor Color)> Values { get; } = [];

        public void Set(ApplicationBadgeMode mode, int? count, ApplicationBadgeColor color) =>
            Values.Add((mode, count, color));
    }

    private sealed class CapturingSystemActionService : ISystemActionService
    {
        public List<(string Title, string Message, string? Key)> Notifications { get; } = [];
        public Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public void ShowNotification(string title, string message, string? key) =>
            Notifications.Add((title, message, key));
        public void Beep() { }
        public void OpenUrl(Uri uri) { }
        public bool AskYesNo(string title, string message) => true;
    }
}
