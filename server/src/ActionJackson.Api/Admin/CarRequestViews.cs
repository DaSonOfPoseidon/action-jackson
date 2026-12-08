using System.Text.Json;
using ActionJackson.Core;

namespace ActionJackson.Api.Admin;

// What a car customer sent with a consultation or a quote request, as the admin shows it. The vehicle is as the form
// stored it (the page joins it into "2019 Ford F-150 XLT"); the services and the equipment are the contract's labels, and a
// value the contract no longer lists is shown as it was stored. Never the address or the browser the request came from.
public sealed record CarVehicleView(int? Year, string? Make, string? Model, string? Trim);

public sealed record CarConsultationView(CarVehicleView? Vehicle, IReadOnlyList<string> InterestedServices, string? Message);

public sealed record CarQuoteView(CarVehicleView? Vehicle, IReadOnlyList<string> Services, string? Equipment, string? Description);

// Reads the details the car forms stored (PublicForms.CreateCarConsultationAsync and CreateCarQuoteAsync). The site comes
// from the record's own schema, never from the request. Stored text that is not the expected JSON shows nothing.
internal static class CarRequestViews
{
    private static readonly JsonSerializerOptions StoredOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static CarConsultationView Consultation(string json)
    {
        var stored = Read<StoredConsultation>(json);
        var options = CarOptions.Instance.Consultation.InterestedServices;
        return new CarConsultationView(
            stored?.Vehicle,
            [.. (stored?.InterestedServices ?? []).Select(value => Labelled(options, value))],
            stored?.Message);
    }

    public static CarQuoteView Quote(string json)
    {
        var stored = Read<StoredQuote>(json);
        var options = CarOptions.Instance.Quote;
        return new CarQuoteView(
            stored?.Vehicle,
            [.. (stored?.Services ?? []).Select(value => Labelled(options.Services, value))],
            stored?.Equipment is { } equipment ? Labelled(options.Equipment, equipment) : null,
            stored?.Description);
    }

    private static string Labelled(IReadOnlyList<Option> list, string value) => list.LabelOf(value) ?? value;

    private static T? Read<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, StoredOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record StoredConsultation(CarVehicleView? Vehicle, List<string>? InterestedServices, string? Message);

    private sealed record StoredQuote(CarVehicleView? Vehicle, List<string>? Services, string? Equipment, string? Description);
}
