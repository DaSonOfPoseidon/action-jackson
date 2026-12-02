using System.Text;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Telemetry;

// The body of POST /api/{site}/beacon. Every member is nullable: a missing value is a validation error, never an
// exception. One flat event with a type, because the browser sends one small object per event; the members that do
// not belong to the event's type are ignored.
public sealed record BeaconEventInput(
    string? Type,
    string? Path,
    string? Referrer,
    string? Metric,
    double? Value,
    string? Name,
    string? Message,
    string? Stack);

public sealed record BeaconInput(List<BeaconEventInput?>? Events);

// The events of a valid batch, cleaned and ready to store.
public sealed record BeaconView(string Path, string? ReferrerHost);

public sealed record BeaconVitalEvent(string Path, string Metric, decimal Value);

// Stack is empty, never null, when the browser sent none: the column is not null.
public sealed record BeaconErrorEvent(string Path, string Name, string Message, string Stack);

public sealed record BeaconEvents(
    IReadOnlyList<BeaconView> Views,
    IReadOnlyList<BeaconVitalEvent> Vitals,
    IReadOnlyList<BeaconErrorEvent> Errors);

public static class BeaconLimits
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxEvents = 20;
    public const int MaxPath = 512;
    public const int MaxName = 100;
    public const int MaxMessage = 500;
    public const int MaxStack = 4000;
    public const int MaxUserAgent = 512;
}

// Checks a beacon against the contract. Pure: no I/O, no ASP.NET types. A bad event makes the whole batch invalid,
// keyed by its JSON path ("events[3].metric"). Error text is cut to its limit, never refused, because the browser
// decides how long its messages and stacks are.
public static class BeaconValidator
{
    public const string View = "view";
    public const string Vital = "vital";
    public const string Error = "error";

    public static (ValidationErrors Errors, BeaconEvents Events) Validate(BeaconInput? input, Site site)
    {
        var errors = new ValidationErrors();
        var views = new List<BeaconView>();
        var vitals = new List<BeaconVitalEvent>();
        var failures = new List<BeaconErrorEvent>();
        var events = input?.Events;

        if (events is null || events.Count is 0 or > BeaconLimits.MaxEvents)
        {
            errors.Add("events", $"Send 1 to {BeaconLimits.MaxEvents} events.");
            return (errors, new BeaconEvents(views, vitals, failures));
        }

        for (var i = 0; i < events.Count; i++)
        {
            var path = $"events[{i}]";
            var item = events[i];
            if (item is null)
            {
                errors.Add(path, "An event is required.");
                continue;
            }

            switch (item.Type)
            {
                case View:
                    ValidateView(errors, path, item, site, views);
                    break;
                case Vital:
                    ValidateVital(errors, path, item, vitals);
                    break;
                case Error:
                    ValidateError(errors, path, item, failures);
                    break;
                default:
                    errors.Add($"{path}.type", "The type must be view, vital or error.");
                    break;
            }
        }

        return (errors, new BeaconEvents(views, vitals, failures));
    }

    // A page's path: one leading slash, no query or fragment (those can hold tokens), at most 512 characters, no
    // control character, no lone surrogate (the database refuses text that is not valid UTF-8).
    public static bool IsValidPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > BeaconLimits.MaxPath || path[0] != '/')
        {
            return false;
        }

        if (path.Length > 1 && path[1] == '/')
        {
            return false;
        }

        return path.IndexOfAny(['?', '#']) < 0 && FieldRules.IsWellFormed(path) && !path.Any(char.IsControl);
    }

    private static void ValidateView(ValidationErrors errors, string path, BeaconEventInput item, Site site, List<BeaconView> views)
    {
        if (!CheckPath(errors, path, item))
        {
            return;
        }

        views.Add(new BeaconView(item.Path!, ReferrerHost.Of(item.Referrer, site)));
    }

    private static void ValidateVital(ValidationErrors errors, string path, BeaconEventInput item, List<BeaconVitalEvent> vitals)
    {
        var ok = CheckPath(errors, path, item);
        if (!VitalValue.IsMetric(item.Metric))
        {
            errors.Add($"{path}.metric", "The metric must be LCP, INP, CLS, FCP or TTFB.");
            ok = false;
        }

        decimal value = 0;
        if (item.Value is null || (VitalValue.IsMetric(item.Metric) && !VitalValue.TryNormalize(item.Metric, item.Value.Value, out value)))
        {
            errors.Add($"{path}.value", "The value must be a number from 0 up to the metric's limit.");
            ok = false;
        }

        if (ok)
        {
            vitals.Add(new BeaconVitalEvent(item.Path!, item.Metric!, value));
        }
    }

    private static void ValidateError(ValidationErrors errors, string path, BeaconEventInput item, List<BeaconErrorEvent> failures)
    {
        var ok = CheckPath(errors, path, item);
        var name = Cleaned(item.Name, BeaconLimits.MaxName);
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add($"{path}.name", "A name is required.");
            ok = false;
        }

        if (item.Message is null)
        {
            errors.Add($"{path}.message", "A message is required.");
            ok = false;
        }

        if (ok)
        {
            failures.Add(new BeaconErrorEvent(
                item.Path!,
                name!,
                Cleaned(item.Message, BeaconLimits.MaxMessage)!,
                Cleaned(item.Stack, BeaconLimits.MaxStack) ?? string.Empty));
        }
    }

    private static bool CheckPath(ValidationErrors errors, string path, BeaconEventInput item)
    {
        if (IsValidPath(item.Path))
        {
            return true;
        }

        errors.Add($"{path}.path", $"The path must start with one / and have no ? or #, at most {BeaconLimits.MaxPath} characters.");
        return false;
    }

    // At most max characters: control characters other than newline and tab are removed, a lone surrogate becomes
    // U+FFFD, and a surrogate pair is never split by the cut. Null stays null.
    internal static string? Cleaned(string? text, int max)
    {
        if (text is null)
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(text.Length, max));
        for (var i = 0; i < text.Length && builder.Length < max; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    if (builder.Length + 2 > max)
                    {
                        break;
                    }

                    builder.Append(c).Append(text[++i]);
                }
                else
                {
                    builder.Append('�');
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                builder.Append('�');
            }
            else if (!char.IsControl(c) || c is '\n' or '\t')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
