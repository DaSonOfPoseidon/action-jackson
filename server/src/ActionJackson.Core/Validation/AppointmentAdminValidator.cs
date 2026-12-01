using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ActionJackson.Core.Booking;

namespace ActionJackson.Core.Validation;

// The dates and times of the admin's appointment endpoints (public: the API reads a route's date with it too).
// Every one is untrusted text: a shape check first (so "2026-1-5" and "2026-01-05T00:00" are refused, not
// guessed), then a calendar check, then a range, so the arithmetic a handler builds around a date (a day of
// margin on each side, a window of days) can never overflow.
public static partial class AdminDates
{
    // The first and last Chicago dates the admin endpoints take.
    public static readonly DateOnly Earliest = new(2000, 1, 1);
    public static readonly DateOnly Latest = new(2099, 12, 31);

    public static bool TryDate(string? text, out DateOnly date)
    {
        date = default;
        return text is not null
            && DateShape().IsMatch(text)
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            && date >= Earliest
            && date <= Latest;
    }

    public static bool TryTime(string? text, out TimeOnly time)
    {
        time = default;
        return text is not null
            && TimeShape().IsMatch(text)
            && TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex DateShape();

    [GeneratedRegex("^[0-9]{2}:[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeShape();
}

// The checked parameters of GET /api/admin/appointments: the Chicago dates From to To, both included.
public sealed record AppointmentListQuery(Site? Site, AppointmentStatus? Status, string? Search, DateOnly From, DateOnly To);

public static class AppointmentListQueryValidator
{
    public const int MaxSearchLength = 100;

    // The most days one list may cover: a calendar week or a month with room to spare.
    public const int MaxRangeDays = 62;

    // Every argument is the raw query-string text, or null when the parameter is absent. A parameter that is
    // blank counts as absent, except the two dates, which are required. The errors are keyed by the parameter's name.
    public static ValidationErrors Validate(
        string? site,
        string? status,
        string? q,
        string? from,
        string? to,
        out AppointmentListQuery? query)
    {
        var errors = new ValidationErrors();
        query = null;

        Site? parsedSite = null;
        if (!string.IsNullOrWhiteSpace(site))
        {
            if (BusinessSites.TryParse(site, out var found))
            {
                parsedSite = found;
            }
            else
            {
                errors.Add("site", "Choose lan or car.");
            }
        }

        AppointmentStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (AppointmentWorkflow.TryParse(status, out var found))
            {
                parsedStatus = found;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        string? search = null;
        if (!string.IsNullOrWhiteSpace(q))
        {
            search = q.Trim();
            if (search.Length > MaxSearchLength)
            {
                errors.Add("q", $"The search must be at most {MaxSearchLength} characters.");
            }
            else if (!FieldRules.IsSingleLine(search))
            {
                errors.Add("q", "The search has characters that are not allowed.");
            }
        }

        var fromOk = AdminDates.TryDate(from, out var start);
        if (!fromOk)
        {
            errors.Add("from", "Enter the first date as YYYY-MM-DD.");
        }

        var toOk = AdminDates.TryDate(to, out var end);
        if (!toOk)
        {
            errors.Add("to", "Enter the last date as YYYY-MM-DD.");
        }

        if (fromOk && toOk)
        {
            if (end < start)
            {
                errors.Add("to", "The last date must not be before the first.");
            }
            else if (end.DayNumber - start.DayNumber > MaxRangeDays)
            {
                errors.Add("to", $"Ask for at most {MaxRangeDays} days after the first date.");
            }
        }

        if (errors.IsValid)
        {
            query = new AppointmentListQuery(parsedSite, parsedStatus, search, start, end);
        }

        return errors;
    }
}

// The body of PATCH /api/admin/{site}/appointments/{id}. Status is the move (absent for a save of the notes or the
// time only), ExpectedStatus and ExpectedUpdatedAt are what the admin saw when they opened the appointment,
// Notes replaces the notes (absent leaves them, blank clears them), and Date with Time (Chicago, both or
// neither) give the appointment a new start of the same length.
public sealed record AppointmentPatchInput(
    string? Status,
    string? ExpectedStatus,
    string? Notes,
    string? Date,
    string? Time,
    DateTimeOffset? ExpectedUpdatedAt);

public sealed record Reschedule(DateOnly Date, TimeOnly Time, DateTimeOffset StartsAt);

// A checked patch. To is null when the status does not move; SetNotes says whether Notes replaces the stored
// ones (Notes is then null for "no notes"); Reschedule is null when the time does not move.
public sealed record AppointmentPatch(
    AppointmentStatus Expected,
    AppointmentStatus? To,
    bool SetNotes,
    string? Notes,
    Reschedule? Reschedule,
    DateTimeOffset ExpectedUpdatedAt);

public static class AppointmentPatchValidator
{
    public const int MaxNotesLength = 4000;

    public static ValidationErrors Validate(AppointmentPatchInput? input, out AppointmentPatch? patch)
    {
        var errors = new ValidationErrors();
        patch = null;
        if (input is null)
        {
            errors.Add("body", "A JSON object is required.");
            return errors;
        }

        AppointmentStatus expected = default;
        if (input.ExpectedStatus is null || !AppointmentWorkflow.TryParse(input.ExpectedStatus, out expected))
        {
            errors.Add("expectedStatus", "Send the status the appointment had when you opened it.");
        }

        if (input.ExpectedUpdatedAt is null)
        {
            errors.Add("expectedUpdatedAt", "Send the updatedAt the appointment had when you opened it.");
        }

        AppointmentStatus? to = null;
        if (input.Status is { } status)
        {
            if (AppointmentWorkflow.TryParse(status, out var parsed))
            {
                to = parsed;
            }
            else
            {
                errors.Add("status", "Choose a status from the list.");
            }
        }

        var notes = FieldRules.OptionalText(errors, "notes", input.Notes, MaxNotesLength, "Notes");
        var setNotes = input.Notes is not null;

        Reschedule? reschedule = null;
        if (input.Date is not null || input.Time is not null)
        {
            var dateOk = AdminDates.TryDate(input.Date, out var date);
            if (!dateOk)
            {
                errors.Add("date", input.Date is null
                    ? "Send the date with the time."
                    : "Enter a date as YYYY-MM-DD.");
            }

            var timeOk = AdminDates.TryTime(input.Time, out var time);
            if (!timeOk)
            {
                errors.Add("time", input.Time is null
                    ? "Send the time with the date."
                    : "Enter a time as HH:mm.");
            }

            if (dateOk && timeOk)
            {
                if (BusinessTime.TryToInstant(date, time, out var startsAt))
                {
                    reschedule = new Reschedule(date, time, startsAt);
                }
                else
                {
                    errors.Add("time", "That local time does not exist or happens twice that day.");
                }
            }
        }

        if (input.Status is null && !setNotes && input.Date is null && input.Time is null)
        {
            errors.Add("body", "Send a status, notes, a new date and time, or any of them.");
        }

        if (errors.IsValid)
        {
            patch = new AppointmentPatch(expected, to, setNotes, notes, reschedule, input.ExpectedUpdatedAt!.Value);
        }

        return errors;
    }
}

// One day's opening rule as the admin sends it: starts every SlotMinutes from Opens to Closes, both included.
public sealed record RuleInput(int? DayOfWeek, string? Opens, string? Closes, int? SlotMinutes);

public sealed record AvailabilityRulesInput(List<RuleInput?>? Rules, string? ExpectedVersion);

// A checked set of rules (at most one a day, sorted by day) and the version the admin saw.
public sealed record AvailabilityRulesSet(IReadOnlyList<OpeningRule> Rules, string ExpectedVersion);

public static class AvailabilityRulesValidator
{
    // The step between two starts: a quarter hour to four hours. The table only needs it positive; below a
    // quarter hour a day is hundreds of starts, and above four hours a day has two.
    public const int MinSlotMinutes = 15;
    public const int MaxSlotMinutes = 240;

    public const int MaxVersionLength = 128;

    public static ValidationErrors Validate(AvailabilityRulesInput? input, out AvailabilityRulesSet? set)
    {
        var errors = new ValidationErrors();
        set = null;
        if (input is null)
        {
            errors.Add("body", "A JSON object is required.");
            return errors;
        }

        var version = input.ExpectedVersion?.Trim();
        if (string.IsNullOrEmpty(version) || version.Length > MaxVersionLength)
        {
            errors.Add("expectedVersion", "Send the version the opening hours had when you opened them.");
        }

        var rules = new List<OpeningRule>();
        if (input.Rules is not { Count: > 0 })
        {
            errors.Add("rules", "Keep at least one open day: close a day with a blackout date instead.");
        }
        else if (input.Rules.Count > 7)
        {
            errors.Add("rules", "Send at most one rule for each day of the week.");
        }
        else
        {
            var seen = new HashSet<int>();
            for (var i = 0; i < input.Rules.Count; i++)
            {
                var path = $"rules[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (input.Rules[i] is not { } rule)
                {
                    errors.Add(path, "A rule is required.");
                    continue;
                }

                if (Check(errors, path, rule) is { } checkedRule)
                {
                    if (seen.Add(checkedRule.DayOfWeek))
                    {
                        rules.Add(checkedRule);
                    }
                    else
                    {
                        errors.Add($"{path}.dayOfWeek", "Each day has at most one rule.");
                    }
                }
            }
        }

        if (errors.IsValid)
        {
            set = new AvailabilityRulesSet([.. rules.OrderBy(rule => rule.DayOfWeek)], version!);
        }

        return errors;
    }

    private static OpeningRule? Check(ValidationErrors errors, string path, RuleInput rule)
    {
        var ok = true;
        if (rule.DayOfWeek is not (>= 0 and <= 6))
        {
            errors.Add($"{path}.dayOfWeek", "Choose a day from 0 (Sunday) to 6 (Saturday).");
            ok = false;
        }

        var opensOk = AdminDates.TryTime(rule.Opens, out var opens);
        if (!opensOk)
        {
            errors.Add($"{path}.opens", "Enter the opening time as HH:mm.");
            ok = false;
        }

        var closesOk = AdminDates.TryTime(rule.Closes, out var closes);
        if (!closesOk)
        {
            errors.Add($"{path}.closes", "Enter the closing time as HH:mm.");
            ok = false;
        }

        if (opensOk && closesOk && closes <= opens)
        {
            errors.Add($"{path}.closes", "The closing time must be after the opening time.");
            ok = false;
        }

        if (rule.SlotMinutes is not (>= MinSlotMinutes and <= MaxSlotMinutes))
        {
            errors.Add($"{path}.slotMinutes", $"The step must be from {MinSlotMinutes} to {MaxSlotMinutes} minutes.");
            ok = false;
        }

        return ok ? new OpeningRule(rule.DayOfWeek!.Value, opens, closes, rule.SlotMinutes!.Value) : null;
    }
}

// The version of a set of opening rules: the SHA-256 of its canonical text, so a save made against a set that
// has changed since the admin opened it is refused. The same rules in any order give the same version, and each
// field is written whole with a separator, so no two sets share a text.
public static class AvailabilityVersion
{
    public static string Of(IEnumerable<OpeningRule> rules)
    {
        var text = string.Join(
            '\n',
            rules
                .OrderBy(rule => rule.DayOfWeek)
                .ThenBy(rule => rule.Opens)
                .ThenBy(rule => rule.Closes)
                .ThenBy(rule => rule.SlotMinutes)
                .Select(rule => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{rule.DayOfWeek}|{rule.Opens:HH:mm:ss}|{rule.Closes:HH:mm:ss}|{rule.SlotMinutes}")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

public sealed record BlackoutInput(string? Date, string? Reason);

public sealed record BlackoutRequest(DateOnly Date, string Reason);

public static class BlackoutValidator
{
    public const int MaxReasonLength = 200;

    // `today` is the Chicago date now: a day already gone is refused.
    public static ValidationErrors Validate(BlackoutInput? input, DateOnly today, out BlackoutRequest? request)
    {
        var errors = new ValidationErrors();
        request = null;
        if (input is null)
        {
            errors.Add("body", "A JSON object is required.");
            return errors;
        }

        var dateOk = AdminDates.TryDate(input.Date, out var date);
        if (!dateOk)
        {
            errors.Add("date", "Enter a date as YYYY-MM-DD.");
        }
        else if (date < today)
        {
            errors.Add("date", "Choose today or a later date.");
        }

        var reason = FieldRules.OptionalLine(errors, "reason", input.Reason, MaxReasonLength, "The reason");

        if (errors.IsValid)
        {
            request = new BlackoutRequest(date, reason ?? string.Empty);
        }

        return errors;
    }
}
