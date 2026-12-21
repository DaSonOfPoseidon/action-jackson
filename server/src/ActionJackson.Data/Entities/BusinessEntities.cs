using ActionJackson.Core;

namespace ActionJackson.Data.Entities;

// The tables of one business site (lan or car). Both schemas hold exactly these tables.
// Ids are uuid v7, set here on the client. Money is decimal (numeric(12,2) unless noted).

public class Customer : IHasDetails, IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public required string Email { get; set; }
    public string? Phone { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public string Details { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class ServicePackage : IHasDetails
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public decimal? PriceFrom { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public string Details { get; set; } = "{}";
}

public class CatalogItem : IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }

    // Display text such as "Cable Runs". Not an enum: the values differ per site.
    public required string Category { get; set; }
    public CatalogUnitType UnitType { get; set; }
    public required string UnitLabel { get; set; }
    public decimal Price { get; set; }
    public decimal? ThresholdAmount { get; set; }
    public decimal? MaterialCost { get; set; }
    public CatalogUnitType? CostUnitType { get; set; }

    // numeric(6,2)
    public decimal? LaborHours { get; set; }
    public string? PurchaseUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// The bill of materials: parent needs Quantity of component.
public class CatalogItemComponent
{
    public Guid ParentId { get; set; }
    public Guid ComponentId { get; set; }

    // numeric(10,2)
    public decimal Quantity { get; set; }
}

// The car site's vehicle price list: for one make and model, over a range of model years (both ends included), one service has
// these catalog parts and these labor hours, and a car quote for that vehicle is priced at once. Both business schemas have the
// table; lan's stays empty and unused. Make and Model are the text as typed, for display; MakeKey and ModelKey (Core's
// VehicleKey.Normalize) are what is matched. The entries of one make, model and service never overlap: no constraint can say
// so without the btree_gist extension, so every write that can make or move an entry checks it under one advisory lock.
public class VehiclePrice : IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Make { get; set; }
    public required string Model { get; set; }
    public required string MakeKey { get; set; }
    public required string ModelKey { get; set; }
    public int YearFrom { get; set; }
    public int YearTo { get; set; }

    // A service value of contracts/car-options.json. Not an enum: the contract owns the list.
    public required string Service { get; set; }

    // numeric(6,2)
    public decimal LaborHours { get; set; }

    // Minutes added to (or, negative, taken from) the base time of this entry's service when a car install is booked for a vehicle
    // this entry applies to: -240 to 240, in steps of 15 (a check constraint). 0 is no adjustment.
    public int InstallMinutesAdjust { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// A part of a vehicle price: Quantity of a catalog item. The item cannot be deleted while a price uses it (ON DELETE RESTRICT).
public class VehiclePricePart
{
    public Guid VehiclePriceId { get; set; }
    public Guid CatalogItemId { get; set; }

    // numeric(10,2)
    public decimal Quantity { get; set; }
}

public class AvailabilityRule
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    // 0 (Sunday) to 6, like System.DayOfWeek. smallint.
    public short DayOfWeek { get; set; }
    public TimeOnly Opens { get; set; }
    public TimeOnly Closes { get; set; }
    public short SlotMinutes { get; set; }
}

public class BlackoutDate
{
    public DateOnly Date { get; set; }
    public required string Reason { get; set; }
}

public class Appointment : IHasDetails, IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid CustomerId { get; set; }
    public Guid? QuoteId { get; set; }

    // Not an enum: the kinds differ per site (the API validates them against contracts/).
    public required string Kind { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public AppointmentStatus Status { get; set; }
    public string? Notes { get; set; }
    public string Details { get; set; } = "{}";
    public string? SourceIp { get; set; }
    public string? UserAgent { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<AppointmentHistoryEntry> History { get; } = [];
}

public class AppointmentHistoryEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AppointmentId { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public required string Actor { get; set; }
    public AppointmentStatus? FromStatus { get; set; }
    public AppointmentStatus ToStatus { get; set; }
    public DateTimeOffset? FromStartsAt { get; set; }
    public DateTimeOffset? ToStartsAt { get; set; }
    public string? Note { get; set; }
}

public class ConsultationRequest : IHasDetails, IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    // char(8), eight random digits. Unique; see UniqueNumber.
    public required string RequestNumber { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public string? Phone { get; set; }
    public ConsultationStatus Status { get; set; }
    public string? Message { get; set; }

    // What the admin wrote about this request. At most 4000 characters (a check constraint). Only the admin API
    // reads or writes it: never an email, a log line or an audit row.
    public string? AdminNotes { get; set; }
    public string Details { get; set; } = "{}";
    public required string SourceIp { get; set; }
    public required string UserAgent { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class Quote : IHasDetails, IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    // char(8), eight random digits. Unique; see UniqueNumber.
    public required string QuoteNumber { get; set; }
    public Guid CustomerId { get; set; }
    public QuoteStatus Status { get; set; }

    // Not an enum: the kinds differ per site (drops-only and whole-home for lan).
    public required string Kind { get; set; }

    // numeric(5,2), 0 to 100
    public decimal DiscountPercent { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Total { get; set; }
    public decimal Deposit { get; set; }
    public string? Notes { get; set; }
    public string Details { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<QuoteLine> Lines { get; } = [];
}

public class QuoteLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid QuoteId { get; set; }
    public Guid? CatalogItemId { get; set; }
    public required string Description { get; set; }

    // numeric(10,2)
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
    public bool IsLabor { get; set; }

    // numeric(6,2)
    public decimal? LaborHours { get; set; }
    public int SortOrder { get; set; }

    // What we paid for one unit of purchased equipment, numeric(12,2). Null on every other line (catalog and labor).
    // The line's price has the acquisition fee inside it; the fee itself is never stored. An invoice does not copy this.
    public decimal? UnitCost { get; set; }
}

public class Invoice : IHasUpdatedAt
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    // "INV-{year}-{n:D4}", from NumberAllocator.
    public required string InvoiceNumber { get; set; }

    // At most one live (not Cancelled) invoice per quote: a partial unique index.
    public Guid QuoteId { get; set; }
    public Guid CustomerId { get; set; }
    public InvoiceStatus Status { get; set; }
    public DateOnly? IssuedOn { get; set; }
    public DateOnly? DueOn { get; set; }
    public decimal Subtotal { get; set; }

    // The quote's discount percent, copied (0 to 100). The API calls it discountPercent.
    public decimal Discount { get; set; }
    public decimal Total { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<InvoiceLine> Lines { get; } = [];
}

public class InvoiceLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid InvoiceId { get; set; }
    public Guid? CatalogItemId { get; set; }
    public required string Description { get; set; }

    // numeric(10,2)
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
    public bool IsLabor { get; set; }

    // numeric(6,2)
    public decimal? LaborHours { get; set; }
    public int SortOrder { get; set; }
}

public class Payment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public DateOnly PaidOn { get; set; }
    public PaymentMethod Method { get; set; }
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// A file in object storage. OwnerId points at a quote, invoice or appointment (by OwnerType), so it
// has no foreign key.
public class Attachment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public AttachmentOwner OwnerType { get; set; }
    public Guid OwnerId { get; set; }
    public required string ObjectKey { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }

    // char(64), lowercase hex
    public required string Sha256 { get; set; }
    public required string UploadedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
}

public class Testimonial
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Author { get; set; }
    public required string Body { get; set; }

    // smallint, 1 to 5
    public short Rating { get; set; }
    public bool IsPublished { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// A public write (a consultation request or a booking) that the edge queued while the API was down, sent again after it, and that the
// API answered with a 4xx: the quote does not exist, the 24-hour rule, a validation error. Nothing a customer sent is dropped, so the
// refusal is kept for an admin to answer (Core's OfflineRefusalKinds). Kept only for a request that carried a trusted
// X-Edge-Replay, never for an ordinary one. IdempotencyKey is the request's own key, unique: a refused replay that is sent again is the
// same row. Body is the request as it was received, JSON text (a body that is not JSON is kept as one JSON string), and null when it
// could not be read (over the public endpoints' 32 KB, or not sent as JSON); it holds personal data, and only the admin API reads it.
// Name, Email and Phone are what the body said, for the list.
public class OfflineRefusal
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    // "consultation" or "booking"
    public required string Kind { get; set; }

    // When the edge received the request (X-Edge-Replay), and when the API refused it.
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset RefusedAt { get; set; } = DateTimeOffset.UtcNow;

    // 400 to 499
    public int Status { get; set; }
    public required string Title { get; set; }
    public string? Detail { get; set; }

    // jsonb object: the problem's field errors, keyed by JSON path ("{}" for none).
    public string Errors { get; set; } = "{}";
    public string? Name { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }

    // jsonb, null when the body could not be read at all (too large, not JSON content).
    public string? Body { get; set; }

    // The Idempotency-Key of the request, in its hyphenated lower-case form.
    public string? IdempotencyKey { get; set; }
}
