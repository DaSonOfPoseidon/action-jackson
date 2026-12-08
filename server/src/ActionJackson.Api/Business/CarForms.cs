using System.Globalization;
using ActionJackson.Api.Email;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Pricing;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Business;

// The car site's public forms: the consultation request and the quote request, and the quote's price check. The site is Car by
// the route that maps them, never by anything in the request. Everything the client sends is untrusted and checked by the Core
// validators first. A car quote is a request, not a price: no lines, a total of 0 and no deposit, and the admin prices it by hand
// in the quote builder, UNLESS the vehicle is on the car site's vehicle price list for every service asked (CarPricing, Core's
// VehiclePricing): then it is stored priced, with its lines, still Pending for the admin to review. The calculate endpoint and the
// create ask the same code, so they answer the same amounts for the same input and data. Writes follow the lan forms' rules: one transaction across the car schema and core, the email's
// advisory lock first, a numbered insert that retries a taken number, and the ten-minute cooldown.
internal sealed partial class PublicForms
{
    private const Site Car = Site.Car;

    public async Task<IResult> CreateCarConsultationAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var (input, failure) = await JsonBody.ReadAsync<CarConsultationInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var options = CarOptions.Instance;
        var errors = CarConsultationValidator.Validate(input, options, NewestModelYear());
        CheckRecipient(errors, input?.Customer?.Email);
        if (!errors.IsValid)
        {
            return Invalid(errors);
        }

        // Valid: every member the validator requires is present.
        var customer = input!.Customer!;
        var email = CustomerRules.NormalizeEmail(customer.Email!);
        var name = customer.Name!.Trim();
        var phone = Clean(customer.Phone);
        var vehicle = VehicleOf(input.Vehicle!);
        var chosen = input.InterestedServices!.Select(service => service!).ToList();
        var message = Clean(input.Message);
        var sourceIp = http.GetClientIp().ToString();
        var userAgent = UserAgentOf(http);
        var details = DetailsJson.Serialize(new CarConsultationDetails(vehicle, chosen, message));

        var db = SiteDbContexts.For(services, Car);
        try
        {
            var number = await InsertNumberedAsync(db, ConsultationNumberIndex, async (assigned, token) =>
            {
                await LockEmailAsync(db, Car, email, token);
                var now = clock.GetUtcNow();
                var cutoff = now - Cooldown;
                if (await db.ConsultationRequests.AnyAsync(row => row.Email.ToLower() == email && row.CreatedAt > cutoff, token))
                {
                    throw new CooldownException();
                }

                db.ConsultationRequests.Add(new ConsultationRequest
                {
                    RequestNumber = assigned,
                    Name = name,
                    Email = email,
                    Phone = phone,
                    Status = ConsultationStatus.New,
                    Details = details,
                    SourceIp = sourceIp,
                    UserAgent = userAgent,
                    CreatedAt = now,
                    UpdatedAt = now,
                });

                outbox.QueueAdmin(core, EmailTemplates.Render(new CarConsultationAdminModel(
                    Car,
                    assigned,
                    name,
                    email,
                    phone,
                    VehicleText(vehicle),
                    [.. chosen.Select(service => options.Consultation.InterestedServices.LabelOf(service) ?? service)],
                    message,
                    sourceIp,
                    now)));
                outbox.Queue(core, email, EmailTemplates.Render(new ConsultationAckModel(Car, assigned, name)));

                await db.SaveChangesAsync(token);
                await core.SaveChangesAsync(token);
            }, cancellationToken);

            return Results.Json(new ConsultationCreated(number), statusCode: StatusCodes.Status201Created);
        }
        catch (CooldownException)
        {
            return TooSoon();
        }
    }

    // The price of a car quote, as the create would store it: priced (lines and amounts) for a listed vehicle, else not priced and
    // no amounts. Writes nothing and needs no customer.
    public async Task<IResult> CalculateCarAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var (input, failure) = await JsonBody.ReadAsync<CarCalculateInput>(request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var errors = CarCalculateValidator.Validate(input, CarOptions.Instance, NewestModelYear());
        if (!errors.IsValid)
        {
            return Invalid(errors);
        }

        // Valid: every member the validator requires is present.
        var vehicle = VehicleOf(input!.Vehicle!);
        var chosen = input.Services!.Select(service => service!).ToList();
        var db = SiteDbContexts.For(services, Car);
        var result = await CarPricing.PriceAsync(db, core, vehicle.Year, vehicle.Make, vehicle.Model, chosen, input.Equipment!, cancellationToken);
        return TypedResults.Ok(CarCalculationResponse.From(result));
    }

    public async Task<IResult> CreateCarQuoteAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var (input, failure) = await JsonBody.ReadAsync<CarQuoteInput>(http.Request, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var options = CarOptions.Instance;
        var errors = CarQuoteValidator.Validate(input, options, NewestModelYear());
        CheckRecipient(errors, input?.Customer?.Email);
        if (!errors.IsValid)
        {
            return Invalid(errors);
        }

        // Valid: every member the validator requires is present.
        var kind = input!.Kind!;
        var customerInput = input.Customer!;
        var email = CustomerRules.NormalizeEmail(customerInput.Email!);
        var name = customerInput.Name!.Trim();
        var phone = Clean(customerInput.Phone);
        var vehicle = VehicleOf(input.Vehicle!);
        var quoteServices = input.Services!.Select(service => service!).ToList();
        var equipment = input.Equipment!;
        var description = Clean(input.Description);
        var sourceIp = http.GetClientIp().ToString();
        var userAgent = UserAgentOf(http);
        var details = DetailsJson.Serialize(new CarQuoteDetails(
            new QuoteCustomerDetails(name, phone),
            vehicle,
            quoteServices,
            equipment,
            description,
            sourceIp,
            userAgent));

        var db = SiteDbContexts.For(services, Car);
        VehiclePriceResult priced = VehiclePriceResult.Request;
        try
        {
            var number = await InsertNumberedAsync(db, QuoteNumberIndex, async (assigned, token) =>
            {
                await LockEmailAsync(db, Car, email, token);
                var now = clock.GetUtcNow();
                if (await HasRecentQuoteAsync(db, email, now - Cooldown, token))
                {
                    throw new CooldownException();
                }

                // Inside the transaction, and again on each attempt at a number: the price stored is the one of the data read here.
                priced = await CarPricing.PriceAsync(db, core, vehicle.Year, vehicle.Make, vehicle.Model, quoteServices, equipment, token);
                var calculation = priced.Calculation;

                var customerId = await ReuseOrAddCustomerAsync(
                    db,
                    email,
                    () => new Customer { Name = name, Email = email, Phone = phone, CreatedAt = now, UpdatedAt = now },
                    token);

                // Not on the price list: no price and no deposit, Pending with no lines, until the admin prices it. On the list:
                // the lines and amounts of the calculation, stored as the admin's builder stores a priced quote, and still Pending:
                // the admin reviews it. A car quote owes no deposit either way.
                var quote = new Quote
                {
                    QuoteNumber = assigned,
                    CustomerId = customerId,
                    Status = QuoteStatus.Pending,
                    Kind = kind,
                    DiscountPercent = calculation?.DiscountPercent ?? 0m,
                    Subtotal = calculation?.Subtotal ?? 0m,
                    Total = calculation?.Total ?? 0m,
                    Deposit = calculation?.Deposit ?? 0m,
                    Details = details,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                for (var i = 0; i < (calculation?.Lines.Count ?? 0); i++)
                {
                    var line = calculation!.Lines[i];
                    quote.Lines.Add(new QuoteLine
                    {
                        CatalogItemId = line.CatalogItemId,
                        Description = line.Description,
                        Quantity = line.Quantity,
                        UnitPrice = line.UnitPrice,
                        LineTotal = line.LineTotal,
                        IsLabor = line.IsLabor,
                        LaborHours = line.LaborHours,
                        SortOrder = i,
                    });
                }

                db.Quotes.Add(quote);

                // Only the admin is told: there is no customer quote email, and none is promised.
                outbox.QueueAdmin(core, EmailTemplates.Render(new QuoteAdminModel(
                    Car,
                    assigned,
                    options.Quote.Kinds.LabelOf(kind) ?? kind,
                    name,
                    email,
                    phone,
                    CarScopeLines(options, vehicle, quoteServices, equipment, description, calculation is not null),
                    calculation?.Total,
                    null,
                    [],
                    sourceIp,
                    now)));

                await db.SaveChangesAsync(token);
                await core.SaveChangesAsync(token);
            }, cancellationToken);

            var stored = priced.Calculation is { } result && priced.Priced ? result : null;
            return Results.Json(
                new CarQuoteCreated(number, kind, stored is not null, stored?.Subtotal, stored?.Total, 0m),
                statusCode: StatusCodes.Status201Created);
        }
        catch (CooldownException)
        {
            return TooSoon();
        }
    }

    // The newest model year taken: next year by the Chicago date of now.
    private int NewestModelYear() => BusinessTime.LocalDate(clock.GetUtcNow()).Year + 1;

    private static CarVehicleDetails VehicleOf(VehicleInput vehicle) =>
        new(vehicle.Year!.Value, vehicle.Make!.Trim(), vehicle.Model!.Trim(), Clean(vehicle.Trim));

    // "2019 Ford F-150 XLT": the one line the emails and the admin show.
    internal static string VehicleText(CarVehicleDetails vehicle) =>
        string.Join(' ', new[] { vehicle.Year.ToString(CultureInfo.InvariantCulture), vehicle.Make, vehicle.Model, vehicle.Trim }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

    private static List<EmailLine> CarScopeLines(
        CarOptions options,
        CarVehicleDetails vehicle,
        IReadOnlyList<string> services,
        string equipment,
        string? description,
        bool priced)
    {
        var lines = new List<EmailLine>
        {
            new("Vehicle", VehicleText(vehicle)),
            new("Services", string.Join(", ", services.Select(service => options.Quote.Services.LabelOf(service) ?? service))),
            new("Equipment", options.Quote.Equipment.LabelOf(equipment) ?? equipment),
        };
        AddText(lines, "Description", description);
        if (priced)
        {
            lines.Add(new("Pricing", "Priced from the vehicle price list. Review it before you confirm."));
        }

        return lines;
    }
}
