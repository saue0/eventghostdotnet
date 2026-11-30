using System.Globalization;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Scheduler;

internal static class SchedulerDialogs
{
    internal sealed record ActionValues(string Id, int Seconds, string EventName, string Payload, Guid MacroId);

    private sealed record ScheduleKind(string Id, string Name);

    private const string SchedulesKey = "Schedules";
    private const string KindKey = "Kind";
    private const string TimeKey = "Time";
    private const string DaysKey = "Days";
    private const string DateKey = "Date";
    private const string IdleKey = "IdleSeconds";
    private const string IntervalKey = "IntervalSeconds";
    private const string CronKey = "Cron";
    private const string EventKey = "EventName";
    private const string PayloadKey = "Payload";
    private const string IdKey = "Id";
    private const string SecondsKey = "Seconds";
    private const string MacroKey = "MacroId";

    private static readonly ScheduleKind[] Kinds =
    [
        new("Daily", "Quotidienne"),
        new("Weekly", "Hebdomadaire"),
        new("Once", "Date précise"),
        new("Idle", "Inactivité système"),
        new("Interval", "Intervalle"),
        new("Cron", "Cron")
    ];

    private static readonly UiChoice[] KindChoices =
        Kinds.Select(kind => new UiChoice(kind.Id, kind.Name)).ToArray();

    public static List<SchedulerModule.Schedule>? ConfigureSchedules(
        IPluginHost host, IReadOnlyList<SchedulerModule.Schedule> initial)
    {
        var dialog = new UiDialog(
            "Planifications",
            [
                new UiCollection(
                    SchedulesKey,
                    initial.Select(ToItem).ToArray(),
                    [
                        new UiCollectionAction("Ajouter", UiCollectionActionKind.AddItem,
                            FollowUp: _ => BuildScheduleDialog(DefaultSchedule("Daily"),
                                "Ajouter une planification")),
                        new UiCollectionAction("Modifier", UiCollectionActionKind.EditSelected,
                            FollowUp: values => BuildScheduleDialog(ToSchedule(values),
                                "Modifier la planification")),
                        new UiCollectionAction("Supprimer", UiCollectionActionKind.RemoveSelected),
                        new UiCollectionAction("Monter", UiCollectionActionKind.MoveUp),
                        new UiCollectionAction("Descendre", UiCollectionActionKind.MoveDown)
                    ],
                    Display: values => SchedulerModule.DescribeSchedule(ToSchedule(values)))
            ],
            "Enregistrer");

        var result = host.UserInterface.ShowDialog(dialog);
        return result?.GetItems(SchedulesKey).Select(ToSchedule).ToList();
    }

    public static ActionValues? ConfigureAction(
        IPluginHost host, string actionId, string id, int seconds, string eventName, string payload, Guid macroId,
        Func<string, string, int, string, Guid, string?> validate)
    {
        var body = new List<UiNode>
        {
            new UiField(IdKey, "Identifiant de la tâche (plusieurs tâches peuvent le partager) :",
                UiFieldKind.Text, id)
        };
        if (actionId != "Cancel")
        {
            body.Add(new UiField(SecondsKey, "Délai (secondes) :", UiFieldKind.Integer,
                seconds.ToString(CultureInfo.InvariantCulture)));
            if (actionId == "DelayedMacro")
            {
                body.Add(new UiField(MacroKey, "Macro à exécuter :", UiFieldKind.Choice, macroId.ToString(),
                    host.GetMacros().Select(macro => new UiChoice(macro.Id.ToString(), macro.Name)).ToArray()));
            }
            else
            {
                body.Add(new UiField(EventKey, "Nom de l'événement :", UiFieldKind.Text, eventName));
                body.Add(new UiField(PayloadKey, "Payload (facultatif) :", UiFieldKind.Text, payload));
            }
        }

        var dialog = new UiDialog(
            "Configurer l'action du planificateur",
            body,
            "Enregistrer",
            result => ValidateActionDialog(result.Values, actionId, validate));

        var values = host.UserInterface.ShowDialog(dialog);
        if (values is null)
            return null;

        return new ActionValues(
            Get(values.Values, IdKey).Trim(),
            ParseInt(values.Values, SecondsKey),
            Get(values.Values, EventKey).Trim(),
            Get(values.Values, PayloadKey),
            Guid.TryParse(Get(values.Values, MacroKey), out var selectedMacro) ? selectedMacro : Guid.Empty);
    }

    private static UiDialog BuildScheduleDialog(SchedulerModule.Schedule schedule, string title) =>
        new(
            title,
            [
                new UiField(KindKey, "Type de planification :", UiFieldKind.Choice, schedule.Kind, KindChoices),
                new UiField(TimeKey, "Heure locale (HH:mm) :", UiFieldKind.Text, schedule.Time,
                    VisibleWhen: values => IsKind(values, "Daily", "Weekly", "Once")),
                new UiField(DaysKey,
                    "Jours (0 = dimanche, 1 = lundi, …, 6 = samedi ; séparés par des virgules) :",
                    UiFieldKind.Text, schedule.Days, VisibleWhen: values => IsKind(values, "Weekly")),
                new UiField(DateKey, "Date locale (AAAA-MM-JJ) :", UiFieldKind.Text, schedule.Date,
                    VisibleWhen: values => IsKind(values, "Once")),
                new UiField(IdleKey, "Inactivité clavier/souris (secondes) :", UiFieldKind.Integer,
                    schedule.IdleSeconds.ToString(CultureInfo.InvariantCulture),
                    VisibleWhen: values => IsKind(values, "Idle")),
                new UiField(IntervalKey, "Intervalle entre deux déclenchements (secondes) :",
                    UiFieldKind.Integer, schedule.IntervalSeconds.ToString(CultureInfo.InvariantCulture),
                    VisibleWhen: values => IsKind(values, "Interval")),
                new UiField(CronKey,
                    "Expression cron (minute heure jour-du-mois mois jour-de-semaine, ex. 0 * * * *) :",
                    UiFieldKind.Text, schedule.Cron, VisibleWhen: values => IsKind(values, "Cron")),
                new UiField(EventKey, "Nom de l'événement :", UiFieldKind.Text, schedule.EventName)
            ],
            "Enregistrer",
            ValidateScheduleDialog);

    private static string? ValidateScheduleDialog(UiResult result)
    {
        var values = result.Values;
        if (!Kinds.Any(kind => string.Equals(kind.Id, Get(values, KindKey), StringComparison.Ordinal)))
            return "Type de planification inconnu.";

        foreach (var key in new[] { IdleKey, IntervalKey })
        {
            var applies = key == IdleKey ? IsKind(values, "Idle") : IsKind(values, "Interval");
            if (applies && !int.TryParse(Get(values, key), NumberStyles.None, CultureInfo.InvariantCulture,
                    out _))
                return "La durée doit être un nombre entier.";
        }

        return SchedulerModule.ValidateSchedule(ToSchedule(values));
    }

    private static string? ValidateActionDialog(
        IReadOnlyDictionary<string, string> values, string actionId,
        Func<string, string, int, string, Guid, string?> validate)
    {
        var seconds = 0;
        if (actionId != "Cancel" &&
            !int.TryParse(Get(values, SecondsKey), NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            return "La durée doit être un nombre entier.";
        var macroId = Guid.TryParse(Get(values, MacroKey), out var parsed) ? parsed : Guid.Empty;
        return validate(actionId, Get(values, IdKey).Trim(), seconds, Get(values, EventKey).Trim(), macroId);
    }

    private static SchedulerModule.Schedule DefaultSchedule(string kind) =>
        new(kind, "08:00", "1,2,3,4,5", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            300, "Schedule.Event", 60, "0 * * * *");

    private static UiItem ToItem(SchedulerModule.Schedule schedule) =>
        new(new Dictionary<string, string>
        {
            [KindKey] = schedule.Kind,
            [TimeKey] = schedule.Time,
            [DaysKey] = schedule.Days,
            [DateKey] = schedule.Date,
            [IdleKey] = schedule.IdleSeconds.ToString(CultureInfo.InvariantCulture),
            [EventKey] = schedule.EventName,
            [IntervalKey] = schedule.IntervalSeconds.ToString(CultureInfo.InvariantCulture),
            [CronKey] = schedule.Cron
        });

    private static SchedulerModule.Schedule ToSchedule(IReadOnlyDictionary<string, string> values) =>
        new(
            Get(values, KindKey),
            Get(values, TimeKey),
            Get(values, DaysKey).Replace(" ", string.Empty),
            Get(values, DateKey),
            ParseInt(values, IdleKey),
            Get(values, EventKey),
            ParseInt(values, IntervalKey),
            Get(values, CronKey));

    private static bool IsKind(IReadOnlyDictionary<string, string> values, params string[] kinds) =>
        kinds.Contains(Get(values, KindKey));

    private static string Get(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static int ParseInt(IReadOnlyDictionary<string, string> values, string key) =>
        int.TryParse(Get(values, key), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
