using System.Text.Json;
using System.Text.Json.Serialization;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Offline;

// What the API gives the edge (GET /internal/edge/snapshot) so that the edge can answer the public reads while the PC is down: the
// opening rules, blackout dates and held times behind the availability list, the lan price book behind the lan price list and
// calculator, and the car vehicle price list, labor rate and install times behind the car calculator and the car booking's length.
// It is the one contract: the API writes it with EdgeSnapshotJson and the edge reads it with EdgeSnapshot.Read, and every rule the
// edge applies to it is a Core one (Availability, BookingRules, QuoteCalculator, VehiclePricing), never a second copy.
//
// What is never in it: an id, a customer, an email, a phone, a name, a note, a quote, request or invoice number, an address, or
// anything of an appointment but its start, end and kind. A price list is exported by code, never by catalog row id.
public sealed record EdgeSnapshot(
    int Version,
    [property: JsonConverter(typeof(ExplicitOffsetConverter))] DateTimeOffset AsOf,
    SiteSnapshot Lan,
    SiteSnapshot Car)
{
    // The version this code writes and reads. A reader refuses any other, so a change of shape is a new number.
    public const int CurrentVersion = 1;

    public string ToJson() => JsonSerializer.Serialize(this, EdgeSnapshotJson.Options);

    // The snapshot in the text, or EdgeSnapshotException for anything that is not exactly the contract: malformed JSON, another
    // version, a missing site or member, a member the contract does not have, a null where a type says none, a value of the
    // wrong kind, and a value outside what the admin's own validators accept for it (Validate). The edge reads untrusted-in-shape
    // text (a file on disk, a body a bug truncated), so it never reads half of one. No message echoes a value of the text.
    public static EdgeSnapshot Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        EdgeSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<EdgeSnapshot>(json, EdgeSnapshotJson.Options);
        }
        catch (JsonException e)
        {
            throw new EdgeSnapshotException("The snapshot is not valid: " + e.Message, e);
        }

        if (snapshot is null)
        {
            throw new EdgeSnapshotException("The snapshot is not valid: it is null.");
        }

        if (snapshot.Version != CurrentVersion)
        {
            throw new EdgeSnapshotException($"The snapshot is version {snapshot.Version}; this reader reads version {CurrentVersion}.");
        }

        snapshot.Lan.Validate(Site.Lan, snapshot.AsOf);
        snapshot.Car.Validate(Site.Car, snapshot.AsOf);
        return snapshot;
    }
}

public sealed class EdgeSnapshotException : Exception
{
    public EdgeSnapshotException(string message)
        : base(message)
    {
    }

    public EdgeSnapshotException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

// The JSON rules of the snapshot, for the writer and the reader alike: camelCase members, strict on reading (a member the contract
// does not have, a member given twice (the last would silently win), a member name or an enum name in a different case, a number in a string, a null for a member that is not nullable,
// a missing member, and an enum as a number or a number in a string are all errors).
public static class EdgeSnapshotJson
{
    public static readonly JsonSerializerOptions Options = Build();

    private static JsonSerializerOptions Build()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            NumberHandling = JsonNumberHandling.Strict,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.Converters.Add(new StrictEnumConverterFactory());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

// An enum is its exact member name as text: no number, no number in a string and no other case (JsonStringEnumConverter reads names
// without regard to case, and Enum.Parse would take a number).
internal sealed class StrictEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(StrictEnumConverter<>).MakeGenericType(typeToConvert))!;
}

internal sealed class StrictEnumConverter<T> : JsonConverter<T>
    where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            foreach (var name in Enum.GetNames<T>())
            {
                if (string.Equals(name, text, StringComparison.Ordinal))
                {
                    return Enum.Parse<T>(name);
                }
            }
        }

        throw new JsonException($"The value is not a {typeof(T).Name} member name.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

// The instant a snapshot was made: ISO 8601 text with an explicit offset (Z or +hh:mm). DateTimeOffset's own reader takes text with
// no offset and reads it in the reader's local zone, so the same text would mean different instants on different hosts; a snapshot
// that does not say which instant it is, is refused.
internal sealed class ExplicitOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("The instant is not text.");
        }

        var text = reader.GetString() ?? string.Empty;
        if (!HasOffset(text) || !reader.TryGetDateTimeOffset(out var instant))
        {
            throw new JsonException("The instant is not ISO 8601 text with an explicit offset.");
        }

        return instant;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    // Ends with Z, or with a sign and hh:mm.
    private static bool HasOffset(string text)
    {
        if (text.EndsWith('Z'))
        {
            return true;
        }

        return text.Length >= 6
            && (text[^6] == '+' || text[^6] == '-')
            && char.IsAsciiDigit(text[^5]) && char.IsAsciiDigit(text[^4])
            && text[^3] == ':'
            && char.IsAsciiDigit(text[^2]) && char.IsAsciiDigit(text[^1]);
    }
}

// One business site's part of the snapshot. The price book is lan's, the vehicle prices, labor rate and install times are car's;
// the other site's are empty (or null), so a reader never has to know which is which to use one.
public sealed record SiteSnapshot(
    IReadOnlyList<OpeningRule> Rules,
    IReadOnlyList<DateOnly> Blackouts,
    IReadOnlyList<BookedSlot> Booked,
    [property: JsonPropertyName("priceBook")] IReadOnlyList<SnapshotCatalogItem> Prices,
    decimal? LaborRate,
    IReadOnlyList<SnapshotVehiclePrice> VehiclePrices,
    IReadOnlyDictionary<string, int>? InstallMinutes)
{
    // The rules the availability list and a booking check starts with, as of `now`.
    public BookingRules ToBookingRules(DateTimeOffset now, int daysAhead) =>
        new(Rules, Blackouts.ToHashSet(), Booked, now, daysAhead);

    // The price book of the items, built by the one PriceBook (only active items of PriceCodes count). The rows carry no catalog
    // id, so the items have an empty one; no answer a price book gives reads it.
    public PriceBook ToPriceBook() => new(Prices.Select(item => item.ToEntry()));

    // The vehicle price entries of a make and model (by VehicleKey), the input VehiclePricing and CarInstallLength take.
    public IReadOnlyList<VehiclePriceEntry> EntriesFor(string makeKey, string modelKey) =>
    [
        .. VehiclePrices
            .Where(price => IsListedService(price.Service)
                && string.Equals(price.MakeKey, makeKey, StringComparison.Ordinal)
                && string.Equals(price.ModelKey, modelKey, StringComparison.Ordinal))
            .Select(price => price.ToEntry()),
    ];

    // A row for a service this build's contract does not list (the admin keeps one a later contract dropped, and the API exports every
    // row) is skipped: it is read, never matched, so a vehicle with only such a row is the request it is with no entry.
    private static bool IsListedService(string service) => CarOptions.Instance.Quote.Services.Has(service);

    // The values, as the admin's validators would have accepted them when they were saved (their constants, never new numbers), so
    // the offline rules and calculators never run on a row the API itself would have refused. Throws without echoing a value.
    // Only what the validators and the database's checks can never store is refused. What a later contract can leave behind (a row for
    // a service it dropped, a held time of a kind it dropped, an install time for a service this edge's contract lacks) is read, and
    // behaves as the API's own rules do with it: a vehicle price for an unlisted service never matches, and a held time still holds.
    internal void Validate(Site site, DateTimeOffset asOf)
    {
        var name = site.Schema();
        if (LaborRate is { } rate && !Validation.LaborRate.IsUsable(rate))
        {
            throw new EdgeSnapshotException($"The {name} labor rate is not a usable rate.");
        }

        if (Rules.Any(rule => rule is null) || Booked.Any(slot => slot is null) || Prices.Any(item => item is null)
            || VehiclePrices.Any(price => price is null || price.Parts.Any(part => part is null))
            || (InstallMinutes is not null && InstallMinutes.Keys.Any(key => key is null)))
        {
            throw new EdgeSnapshotException($"The {name} snapshot has a null item.");
        }

        CheckRules(name);
        CheckBooked(name);
        CheckPrices(site, name);
        CheckCar(site, name, asOf);
    }

    private void CheckRules(string name)
    {
        var days = new HashSet<int>();
        foreach (var rule in Rules)
        {
            if (rule.DayOfWeek is < 0 or > 6)
            {
                throw new EdgeSnapshotException($"A {name} opening rule has a day outside 0 to 6.");
            }

            if (!days.Add(rule.DayOfWeek))
            {
                throw new EdgeSnapshotException($"The {name} snapshot has two opening rules for one weekday.");
            }

            if (rule.Closes <= rule.Opens)
            {
                throw new EdgeSnapshotException($"A {name} opening rule does not close after it opens.");
            }

            if (rule.SlotMinutes is < AvailabilityRulesValidator.MinSlotMinutes or > AvailabilityRulesValidator.MaxSlotMinutes)
            {
                throw new EdgeSnapshotException($"A {name} opening rule has a step outside the range the admin allows.");
            }
        }
    }

    private void CheckBooked(string name)
    {
        foreach (var slot in Booked)
        {
            if (slot.EndsAt <= slot.StartsAt)
            {
                throw new EdgeSnapshotException($"A {name} held time does not end after it starts.");
            }
        }
    }

    private void CheckPrices(Site site, string name)
    {
        if (site != Site.Lan && Prices.Count > 0)
        {
            throw new EdgeSnapshotException($"The {name} snapshot has a price book; only lan has one.");
        }

        foreach (var item in Prices)
        {
            if (!MoneyInRange(item.Price) || (item.ThresholdAmount is { } threshold && !MoneyInRange(threshold)))
            {
                throw new EdgeSnapshotException($"A {name} price book item has an amount outside 0 to the most the catalog allows.");
            }
        }
    }

    private void CheckCar(Site site, string name, DateTimeOffset asOf)
    {
        if (site != Site.Car)
        {
            if (VehiclePrices.Count > 0 || InstallMinutes is not null)
            {
                throw new EdgeSnapshotException($"The {name} snapshot has vehicle prices or install times; only car has them.");
            }

            return;
        }

        var options = CarOptions.Instance;
        var newestYear = BusinessTime.NewestModelYear(asOf);
        var adjust = options.Limits.Booking.InstallAdjustMinutes!;
        foreach (var price in VehiclePrices)
        {
            if (!IsListedService(price.Service))
            {
                continue;
            }

            if (price.YearFrom < options.Limits.VehicleYearMin || price.YearTo > newestYear || price.YearFrom > price.YearTo)
            {
                throw new EdgeSnapshotException("A vehicle price has model years outside the range the admin allows.");
            }

            if (price.LaborHours < 0m || price.LaborHours > VehiclePriceRules.MaxHours || !Money.IsCents(price.LaborHours))
            {
                throw new EdgeSnapshotException("A vehicle price has labor hours outside the range the admin allows.");
            }

            if (!adjust.Allows(price.InstallMinutesAdjust))
            {
                throw new EdgeSnapshotException("A vehicle price has an install time adjustment the admin would not allow.");
            }

            if (price.Parts.Count > VehiclePriceRules.MaxParts)
            {
                throw new EdgeSnapshotException("A vehicle price has more parts than the admin allows.");
            }

            foreach (var part in price.Parts)
            {
                if (part.Quantity <= 0m || part.Quantity > VehiclePriceRules.MaxQuantity || !Money.IsCents(part.Quantity))
                {
                    throw new EdgeSnapshotException("A vehicle part has a quantity outside the range the admin allows.");
                }

                if (!MoneyInRange(part.Price))
                {
                    throw new EdgeSnapshotException("A vehicle part has a price outside 0 to the most the catalog allows.");
                }
            }
        }

        if (InstallMinutes is null)
        {
            return;
        }

        var baseMinutes = options.Limits.Booking.InstallMinutes!;
        foreach (var (service, minutes) in InstallMinutes)
        {
            if (IsListedService(service) && !baseMinutes.Allows(minutes))
            {
                throw new EdgeSnapshotException("An install time is outside its limits.");
            }
        }
    }

    private static bool MoneyInRange(decimal amount) => amount >= 0m && amount <= CatalogRules.MaxMoney;
}

// A catalog item of the price book, by code: the name and price the answers show, and the deposit threshold.
public sealed record SnapshotCatalogItem(string Code, string Name, decimal Price, decimal? ThresholdAmount)
{
    public CatalogEntry ToEntry() => new(Guid.Empty, Code, Name, Price, ThresholdAmount, true);

    // The items of a book, by code, so the same book is always the same text.
    public static IReadOnlyList<SnapshotCatalogItem> Of(PriceBook book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return
        [
            .. book.Entries
                .OrderBy(entry => entry.Code, StringComparer.Ordinal)
                .Select(entry => new SnapshotCatalogItem(entry.Code, entry.Name, entry.Price, entry.ThresholdAmount)),
        ];
    }
}

// One row of the car vehicle price list with the keys of its make and model (VehicleKey), as VehiclePriceEntry is without them.
public sealed record SnapshotVehiclePrice(
    string MakeKey,
    string ModelKey,
    string Service,
    int YearFrom,
    int YearTo,
    decimal LaborHours,
    bool IsActive,
    int InstallMinutesAdjust,
    IReadOnlyList<SnapshotVehiclePart> Parts)
{
    public VehiclePriceEntry ToEntry() =>
        new(
            Guid.Empty,
            Service,
            YearFrom,
            YearTo,
            LaborHours,
            IsActive,
            [.. Parts.Select(part => new VehiclePriceItem(part.ToItem(), part.Quantity))],
            InstallMinutesAdjust);

    // An entry of the make and model keys, its parts by code. The row's id and its parts' catalog ids are left out.
    public static SnapshotVehiclePrice Of(string makeKey, string modelKey, VehiclePriceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new SnapshotVehiclePrice(
            makeKey,
            modelKey,
            entry.Service,
            entry.YearFrom,
            entry.YearTo,
            entry.LaborHours,
            entry.IsActive,
            entry.InstallMinutesAdjust,
            [
                .. entry.Parts
                    .OrderBy(part => part.Item.Code, StringComparer.Ordinal)
                    .Select(part => new SnapshotVehiclePart(
                        part.Item.Code,
                        part.Item.Name,
                        part.Item.Category,
                        part.Item.UnitLabel,
                        part.Item.Price,
                        part.Item.UnitType,
                        part.Item.IsActive,
                        part.Quantity)),
            ]);
    }
}

// A part of a vehicle price: the catalog item as the matcher needs it (its code, its price now, whether it is on and may be a
// line) and how many.
public sealed record SnapshotVehiclePart(
    string Code,
    string Name,
    string Category,
    string UnitLabel,
    decimal Price,
    CatalogUnitType UnitType,
    bool IsActive,
    decimal Quantity)
{
    public BuilderItem ToItem() => new(Guid.Empty, Code, Name, Category, UnitLabel, Price, UnitType, IsActive);
}
