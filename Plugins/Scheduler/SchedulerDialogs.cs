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
            "Enregistrer")
        {
            InitialWidth = 720
        };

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
                    UiFieldKind.Text, schedule.Cron, VisibleWhen: values => IsKind(values, "Cron"),
                    Hint: values => DescribeCron(Get(values, CronKey))),
                new UiField(EventKey, "Nom de l'événement :", UiFieldKind.Text, schedule.EventName)
            ],
            "Enregistrer",
            ValidateScheduleDialog);

    internal static string DescribeCron(string expression)
    {
        if (!SchedulerModule.TryParseCron(expression, out var cron, out var error))
            return $"Expression invalide : {error}";

        var minutes = Selected(cron!.Minutes, 0);
        var hours = Selected(cron.Hours, 0);
        var time = minutes.Length == 1 && hours.Length == 1
            ? $"À {hours[0]:00}:{minutes[0]:00}"
            : $"{(minutes.Length == 60 ? "À chaque minute" :
                minutes.Length == 1 ? $"À la minute {minutes[0]}" : $"Aux minutes {Format(minutes)}")} " +
              $"{(hours.Length == 24 ? "de chaque heure" :
                hours.Length == 1 ? $"de l'heure {hours[0]}" : $"des heures {Format(hours)}")}";

        var monthDays = Selected(cron.DaysOfMonth, 1);
        var weekdays = Selected(cron.DaysOfWeek, 0);
        var months = Selected(cron.Months, 1);
        string[] dayNames = ["dimanche", "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi"];
        string[] monthNames =
            ["", "janvier", "février", "mars", "avril", "mai", "juin",
                "juillet", "août", "septembre", "octobre", "novembre", "décembre"];

        var date = new List<string>();
        if (cron.DayOfMonthRestricted && cron.DayOfWeekRestricted)
        {
            date.Add($"jour du mois : {Format(monthDays)} ou jour de semaine : {Format(weekdays, dayNames)}");
        }
        else
        {
            if (monthDays.Length != 31)
                date.Add($"jour du mois : {Format(monthDays)}");
            if (weekdays.Length != 7)
                date.Add($"jour de semaine : {Format(weekdays, dayNames)}");
        }

        if (months.Length != 12)
            date.Add($"mois : {Format(months, monthNames)}");

        return $"{time} {(date.Count == 0 ? "chaque jour" : $"; {string.Join(" ; ", date)}")} (heure locale).";
    }

    private static int[] Selected(bool[] values, int min) =>
        Enumerable.Range(min, values.Length - min).Where(index => values[index]).ToArray();

    private static string Format(int[] values, string[]? names = null) =>
        string.Join(", ", values.Select(value => names is null
            ? value.ToString(CultureInfo.InvariantCulture)
            : names[value]));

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
