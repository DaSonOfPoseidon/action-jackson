using System.Globalization;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Booking;

// The open start times of each date of the range, as local "HH:mm" in the business time zone. A closed date
// has an empty list. Nothing about who holds the other times.
public sealed record AvailabilityResponse(string TimeZone, IReadOnlyList<AvailabilityDay> Days);

public sealed record AvailabilityDay(string Date, IReadOnlyList<string> Starts);

// A checked availability request: the Chicago dates First to Last (First is never before today), the kind and the length of the
// booking the list is for.
public sealed record AvailabilityQuery(DateOnly First, DateOnly Last, string Kind, TimeSpan Duration)
{
    // A range that ended before today: nothing to list, and nothing to read.
    public bool IsEmpty => First > Last;
}

// What Availability.Parse found: the query, or the errors (keyed by the parameter's name).
public sealed record AvailabilityParse(AvailabilityQuery? Query, ValidationErrors Errors);

// The one implementation of the availability list's query rules and answer, shared by the API's endpoint and the edge's offline
// answer, so the two cannot disagree. The caller passes the query's values as text (untrusted) and the Chicago date of now, and
// asks BookingRules (the one rule of "is this start open") for the starts.
public static class Availability
{
    // Most days one availability request may cover.
    public const int MaxRangeDays = 31;

    // Reads from, to, kind and durationMinutes. `values` gives every value sent for a parameter (none, one or several). Every
    // date is compared with its allowed range before anything is built from it. Dates before today are not offered: the range
    // starts at today.
    public static AvailabilityParse Parse(Func<string, IReadOnlyList<string?>> values, DateOnly today, BookingForm options)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(options);
        var lastDay = today.AddDays(options.Limits.DaysAhead);

        var errors = new ValidationErrors();
        var from = QueryDate(errors, values, "from");
        var to = QueryDate(errors, values, "to");
        var kind = Single(errors, values, "kind");
        if (kind is not null && !options.Kinds.Has(kind))
        {
            errors.Add("kind", "Select a valid kind.");
        }

        var duration = TimeSpan.Zero;
        if (kind is not null && options.Kinds.Has(kind))
        {
            duration = QueryDuration(errors, values, kind, options);
        }

        if (from is { } start && to is { } end)
        {
            if (end < start)
            {
                errors.Add("to", "The end date must not be before the start date.");
            }
            else if (end.DayNumber - start.DayNumber + 1 > MaxRangeDays)
            {
                errors.Add("to", $"Ask for at most {MaxRangeDays} days at a time.");
            }
        }

        if (from > lastDay)
        {
            errors.Add("from", $"Dates are available up to {options.Limits.DaysAhead} days ahead.");
        }

        if (to > lastDay)
        {
            errors.Add("to", $"Dates are available up to {options.Limits.DaysAhead} days ahead.");
        }

        if (!errors.IsValid)
        {
            return new AvailabilityParse(null, errors);
        }

        var first = from!.Value < today ? today : from.Value;
        return new AvailabilityParse(new AvailabilityQuery(first, to!.Value, kind!, duration), errors);
    }

    // The days of the query, each with the starts the rules say are open. An empty query has no days.
    public static AvailabilityResponse Answer(BookingRules rules, AvailabilityQuery query)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(query);
        var days = new List<AvailabilityDay>();
        for (var date = query.First; date <= query.Last; date = date.AddDays(1))
        {
            var starts = rules.OpenStarts(date, query.Kind, query.Duration);
            days.Add(new AvailabilityDay(
                date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                [.. starts.Select(time => time.ToString("HH:mm", CultureInfo.InvariantCulture))]));
        }

        return new AvailabilityResponse(BusinessTime.ZoneId, days);
    }

    // The longest a booking of this site can be: the most any kind takes, a request's duration at its maximum. The offline
    // snapshot holds every appointment that could still run into a start of the last bookable day.
    public static TimeSpan LongestBooking(BookingForm options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var longest = TimeSpan.Zero;
        foreach (var kind in options.Kinds)
        {
            var length = BookingKinds.DurationOf(
                kind.Value,
                BookingKinds.TakesDuration(kind.Value) ? options.Limits.DurationMinutes.Max : null);
            if (length > longest)
            {
                longest = length;
            }
        }

        return longest;
    }

    // The single value of a query parameter, or null with an error when it is missing, empty or repeated.
    private static string? Single(ValidationErrors errors, Func<string, IReadOnlyList<string?>> values, string name)
    {
        var sent = values(name);
        if (sent.Count != 1 || string.IsNullOrWhiteSpace(sent[0]))
        {
            errors.Add(name, sent.Count > 1 ? $"Send {name} once." : $"{name} is required.");
            return null;
        }

        return sent[0]!.Trim();
    }

    private static DateOnly? QueryDate(ValidationErrors errors, Func<string, IReadOnlyList<string?>> values, string name)
    {
        var text = Single(errors, values, name);
        if (text is null)
        {
            return null;
        }

        if (text.Length == 10
            && text.All(c => char.IsAsciiDigit(c) || c == '-')
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        errors.Add(name, "Enter a date as YYYY-MM-DD.");
        return null;
    }

    // The length of the booking the list is for: an install's durationMinutes (rounded up to the
    // hour, two hours when missing), the fixed length of the other kinds, which take no durationMinutes.
    private static TimeSpan QueryDuration(ValidationErrors errors, Func<string, IReadOnlyList<string?>> values, string kind, BookingForm options)
    {
        var sent = values("durationMinutes");
        int? minutes = null;
        if (sent.Count > 0)
        {
            var range = options.Limits.DurationMinutes;
            if (!BookingKinds.TakesDuration(kind))
            {
                errors.Add("durationMinutes", BookingKinds.NoDurationSentence(kind));
            }
            else if (sent.Count != 1
                || sent[0] is not { Length: > 0 and <= 4 } text
                || !text.All(char.IsAsciiDigit)
                || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                || !range.Contains(parsed))
            {
                errors.Add("durationMinutes", $"Duration must be between {range.Min} and {range.Max} minutes.");
            }
            else
            {
                minutes = parsed;
            }
        }

        return BookingKinds.DurationOf(kind, minutes);
    }
}
