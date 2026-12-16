using System.Text.Json;
using System.Text.Json.Serialization;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;

namespace ActionJackson.Api.Business;

// What the public endpoints answer. No internal id leaves the API: a line has the catalog code, never
// the catalog row's id.

internal sealed record ConsultationCreated(string RequestNumber);

// The answer of POST /api/car/appointments/length.
internal sealed record CarInstallLengthResponse(int DurationMinutes);

// The 201 of a booking: the quote number is the reference, the instants carry the Chicago offset. No id and no
// customer data.
//
// Status is there only on the answer to a replay of a booking the edge queued while the API was down ("Scheduled", or "NeedsReview" when its
// time was not available and it was saved to be settled by an admin): an ordinary booking's answer has no such member.
internal sealed record AppointmentBooked(
    string Reference,
    string Kind,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null);

internal sealed record QuoteCreated(string QuoteNumber, string Kind, decimal Subtotal, decimal Total, decimal Deposit);

// The 201 of a car quote: a request (Priced false, no amounts: a 0 is never sent as a price) or an instant price from the vehicle
// price list (Priced true, with the amounts). The deposit is always 0: car has none.
internal sealed record CarQuoteCreated(string QuoteNumber, string Kind, bool Priced, decimal? Subtotal, decimal? Total, decimal Deposit);

// What is stored in the jsonb details column of a row, serialized by us from the checked request: client
// JSON is never stored as it came.

internal sealed record ConsultationDetails(
    string SquareFootage,
    string? Isp,
    IReadOnlyList<string> CurrentIssues,
    IReadOnlyList<string> InterestedServices,
    string? InterestedPackage);

internal sealed record QuoteCustomerDetails(string Name, string? Phone);

internal sealed record QuoteAddressDetails(string Street, string City, string State, string Zip);

internal sealed record QuoteHomeDetails(
    string HomeAge,
    int Stories,
    string AtticAccess,
    bool HasMediaPanel,
    string? MediaPanelLocation,
    bool HasCrawlspaceOrBasement);

internal sealed record WholeHomeScopeDetails(bool Networking, bool Security, bool Voip);

internal sealed record WholeHomeDetails(
    WholeHomeScopeDetails Scope,
    string? InternetSpeed,
    bool HasOwnEquipment,
    string? EquipmentDescription,
    string? NetworkingBrand,
    string? SecurityBrand,
    string? SurveyPreference,
    string? NetworkingDetails,
    string? SecurityDetails,
    string? VoipDetails,
    string? Notes);

internal sealed record QuoteDetails(
    QuoteCustomerDetails Customer,
    QuoteAddressDetails Address,
    QuoteHomeDetails HomeInfo,
    string? Centralization,
    WholeHomeDetails? WholeHome,
    string SourceIp,
    string UserAgent);

// The car forms' details: the vehicle, the services (the contract's values), and what the customer wrote. A car quote's
// customer part is the same record as lan's, so the admin reads the phone fallback from one place.
internal sealed record CarVehicleDetails(int Year, string Make, string Model, string? Trim);

internal sealed record CarConsultationDetails(CarVehicleDetails Vehicle, IReadOnlyList<string> InterestedServices, string? Message);

internal sealed record CarQuoteDetails(
    QuoteCustomerDetails Customer,
    CarVehicleDetails Vehicle,
    IReadOnlyList<string> Services,
    string Equipment,
    string? Description,
    string SourceIp,
    string UserAgent);

// The jsonb details of an appointment: what the customer gave that has no column of its own.
internal sealed record AppointmentDetails(string? Phone);

internal static class DetailsJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T details) => JsonSerializer.Serialize(details, Options);
}
