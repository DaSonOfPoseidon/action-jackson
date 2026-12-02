using System.Buffers;
using System.Security.Claims;
using System.Security.Cryptography;
using ActionJackson.Api.Attachments;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Sites;
using ActionJackson.Core;
using ActionJackson.Core.Attachments;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace ActionJackson.Api.Admin;

// One file on a quote, an invoice or an appointment, as the admin sees it. Never the object key or the hash.
public sealed record AttachmentItem(Guid Id, string FileName, string ContentType, long SizeBytes, string UploadedBy, DateTimeOffset CreatedAt);

public sealed record AttachmentList(IReadOnlyList<AttachmentItem> Items);

// The files attached to a quote, an invoice or an appointment. The bytes stream through the API to the object store and back; the
// type is decided by Core from the bytes alone; every query goes through the context of the one site in the route. Admin only
// (the group's policy), antiforgery on the writes, and the upload and download rate limits on their routes.
public sealed class AttachmentAdmin(
    IServiceProvider services,
    CoreDbContext core,
    AdminAudit audit,
    IAttachmentStore store,
    AttachmentSettings settings,
    TimeProvider clock,
    ILogger<AttachmentAdmin> logger)
{
    private const string OwnerNotFoundSentence = "That record was not found.";
    private const string NotFoundSentence = "That file was not found.";
    private const string NotSetUpSentence = "File storage is not set up.";
    private const string OnePartSentence = "Send exactly one file, in the field \"file\".";

    // The routes' segments, one per kind of owner: the same names the admin's own detail routes use.
    internal static readonly IReadOnlyList<(AttachmentOwner Kind, string Segment)> Owners =
    [
        (AttachmentOwner.Quote, "quotes"),
        (AttachmentOwner.Invoice, "invoices"),
        (AttachmentOwner.Appointment, "appointments"),
    ];

    // GET .../attachments: the live files of the owner, oldest first. The database only: it works with the store down.
    public async Task<IResult> ListAsync(AttachmentOwner kind, string site, string owner, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var found = await FindOwnerAsync(kind, site, owner, cancellationToken);
        if (found is null)
        {
            return NotFound(OwnerNotFoundSentence);
        }

        var db = SiteDbContexts.For(services, found.Site);
        var rows = await db.Attachments
            .AsNoTracking()
            .Where(a => a.OwnerType == kind && a.OwnerId == found.Id && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
        return Results.Json(new AttachmentList([.. rows.Select(Item)]));
    }

    // POST .../attachments: multipart/form-data with exactly one file part, field "file". The part is streamed to a temp file
    // (deleted when this method ends) while its bytes are counted and hashed; the type comes from the bytes; then the object is
    // put, and the row and the audit row are written in one transaction. If the transaction does not commit, the object is deleted.
    public async Task<IResult> UploadAsync(AttachmentOwner kind, string site, string owner, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";

        // Before anything reads the body: a file may be 50 MiB, the framework's default is about 30 MB. This request only.
        AttachmentBodyLimit.Raise(http, settings.MaxBytes + AttachmentLimits.FramingBytes);

        var found = await FindOwnerAsync(kind, site, owner, cancellationToken);
        if (found is null)
        {
            return NotFound(OwnerNotFoundSentence);
        }

        if (!store.IsConfigured)
        {
            return Unavailable(NotSetUpSentence);
        }

        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var mediaType)
            || !string.Equals(mediaType.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, detail: "Send the file as multipart/form-data.");
        }

        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary) || boundary.Length > 70)
        {
            return Invalid("The upload could not be read.");
        }

        // A declared length is only a quick refusal: the bytes are counted as they are read.
        if (http.Request.ContentLength > settings.MaxBytes + AttachmentLimits.FramingBytes)
        {
            return TooLarge();
        }

        var db = SiteDbContexts.For(services, found.Site);
        if (await LiveCountAsync(db, kind, found.Id, cancellationToken) >= AttachmentLimits.MaxPerOwner)
        {
            return TooMany(kind);
        }

        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();

        // The temp file lives only as long as this call: closing it deletes it, on every path out.
        await using var temp = new FileStream(
            Path.Combine(Path.GetTempPath(), $"aj-upload-{Guid.NewGuid():N}"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        string? rawName;
        long total;
        string sha256;
        try
        {
            (rawName, total, sha256, var refusal) = await ReceiveAsync(http, boundary, temp, cancellationToken);
            if (refusal is not null)
            {
                return refusal;
            }
        }
        catch (InvalidDataException)
        {
            return Invalid("The upload could not be read.");
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }
        catch (BadHttpRequestException)
        {
            return Invalid("The upload could not be read.");
        }

        if (total == 0)
        {
            return Invalid("The file is empty.");
        }

        var type = AttachmentTypes.Detect(temp, rawName);
        if (type is null)
        {
            return Invalid(AttachmentTypes.Refusal);
        }

        var id = Guid.CreateVersion7();
        var key = $"{found.Site.Schema()}/{kind.ToString().ToLowerInvariant()}/{id:D}";
        var name = AttachmentFileName.Clean(rawName, type.Extension);
        var now = clock.GetUtcNow();

        try
        {
            await store.PutAsync(key, temp, total, type.ContentType, cancellationToken);
        }
        catch (StorageUnavailableException error)
        {
            logger.LogWarning(error, "The object store refused the upload of attachment {AttachmentId}.", id);
            return Unavailable(error.Message);
        }

        var committed = false;
        try
        {
            var refusal = await AdminWrite.RunAsync(
                db,
                core,
                async token =>
                {
                    // One upload at a time per owner, so the count and the insert cannot interleave with another's.
                    await LockOwnerAsync(db, found.Site, kind, found.Id, token);
                    if (await LiveCountAsync(db, kind, found.Id, token) >= AttachmentLimits.MaxPerOwner)
                    {
                        return TooMany(kind);
                    }

                    db.Attachments.Add(new Attachment
                    {
                        Id = id,
                        OwnerType = kind,
                        OwnerId = found.Id,
                        ObjectKey = key,
                        FileName = name,
                        ContentType = type.ContentType,
                        SizeBytes = total,
                        Sha256 = sha256,
                        UploadedBy = actor,
                        CreatedAt = now,
                    });
                    await db.SaveChangesAsync(token);

                    // Never the file's name: it is the customer's, and the audit log is not where it belongs.
                    await audit.WriteForSiteAsync(
                        found.Site,
                        "attachment-add",
                        "attachment",
                        id.ToString("D"),
                        actor,
                        ip,
                        new { ownerType = kind.ToString(), owner = found.Ref, contentType = type.ContentType, sizeBytes = total },
                        token);
                    return null;
                },
                cancellationToken);
            if (refusal is not null)
            {
                return refusal;
            }

            committed = true;
            return Results.Created(
                $"/api/admin/{found.Site.Schema()}/{SegmentOf(kind)}/{found.Ref}/attachments/{id:D}",
                new AttachmentItem(id, name, type.ContentType, total, actor, now));
        }
        finally
        {
            if (!committed)
            {
                await DeleteObjectQuietlyAsync(key, id);
            }
        }
    }

    // GET .../attachments/{attachmentId}: the bytes, as an attachment.
    public async Task<IResult> DownloadAsync(
        AttachmentOwner kind,
        string site,
        string owner,
        string attachmentId,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var found = await FindOwnerAsync(kind, site, owner, cancellationToken);
        if (found is null || !TryId(attachmentId, out var id))
        {
            return NotFound(found is null ? OwnerNotFoundSentence : NotFoundSentence);
        }

        if (!store.IsConfigured)
        {
            return Unavailable(NotSetUpSentence);
        }

        var db = SiteDbContexts.For(services, found.Site);
        var row = await db.Attachments
            .AsNoTracking()
            .Where(a => a.Id == id && a.OwnerType == kind && a.OwnerId == found.Id && a.DeletedAt == null)
            .Select(a => new { a.ObjectKey, a.FileName, a.ContentType })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return NotFound(NotFoundSentence);
        }

        AttachmentObject? stored;
        try
        {
            stored = await store.GetAsync(row.ObjectKey, cancellationToken);
        }
        catch (StorageUnavailableException error)
        {
            logger.LogWarning(error, "The object store could not give attachment {AttachmentId}.", id);
            return Unavailable(error.Message);
        }

        if (stored is null)
        {
            logger.LogWarning("The object {ObjectKey} of attachment {AttachmentId} is missing from the store.", row.ObjectKey, id);
            return NotFound("That file is no longer in storage.");
        }

        return new AttachmentDownloadResult(stored, row.ContentType, row.FileName);
    }

    // DELETE .../attachments/{attachmentId}: the row is marked removed and audited in one transaction, then the object is
    // deleted. A failure to delete it is logged and leaves the key on the row for a sweep; it never fails the removal.
    public async Task<IResult> DeleteAsync(
        AttachmentOwner kind,
        string site,
        string owner,
        string attachmentId,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        var found = await FindOwnerAsync(kind, site, owner, cancellationToken);
        if (found is null || !TryId(attachmentId, out var id))
        {
            return NotFound(found is null ? OwnerNotFoundSentence : NotFoundSentence);
        }

        var db = SiteDbContexts.For(services, found.Site);
        var actor = http.User.FindFirstValue(ClaimTypes.Email) ?? http.User.Identity?.Name ?? AuditActions.Anonymous;
        var ip = http.GetClientIp().ToString();
        var now = clock.GetUtcNow();

        string? key = null;
        var refusal = await AdminWrite.RunAsync(
            db,
            core,
            async token =>
            {
                var row = await db.Attachments
                    .AsNoTracking()
                    .Where(a => a.Id == id && a.OwnerType == kind && a.OwnerId == found.Id && a.DeletedAt == null)
                    .Select(a => new { a.ObjectKey, a.ContentType })
                    .SingleOrDefaultAsync(token);
                if (row is null)
                {
                    return NotFound(NotFoundSentence);
                }

                // The condition again, in the statement itself: two removals at once are one 204 and one 404.
                var changed = await db.Attachments
                    .Where(a => a.Id == id && a.DeletedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.DeletedAt, now), token);
                if (changed == 0)
                {
                    return NotFound(NotFoundSentence);
                }

                await audit.WriteForSiteAsync(
                    found.Site,
                    "attachment-remove",
                    "attachment",
                    id.ToString("D"),
                    actor,
                    ip,
                    new { ownerType = kind.ToString(), owner = found.Ref, contentType = row.ContentType },
                    token);
                key = row.ObjectKey;
                return null;
            },
            cancellationToken);
        if (refusal is not null)
        {
            return refusal;
        }

        await DeleteObjectQuietlyAsync(key!, id);
        return Results.NoContent();
    }

    // Reads the one file part into the temp file. Returns its name as sent, the bytes read, their SHA-256 (lowercase hex) and,
    // for a body that is not one file part, the refusal. The size is counted here, byte by byte, so a declared length cannot lie.
    private async Task<(string? Name, long Total, string Sha256, IResult? Refusal)> ReceiveAsync(
        HttpContext http,
        string boundary,
        FileStream temp,
        CancellationToken cancellationToken)
    {
        var reader = new MultipartReader(boundary, http.Request.Body);
        var section = await Reading(() => reader.ReadNextSectionAsync(cancellationToken), cancellationToken);
        if (section is null || !TryFilePart(section, out var rawName))
        {
            return (null, 0, string.Empty, Invalid(OnePartSentence));
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        long total = 0;
        try
        {
            int read;
            while ((read = await Reading(() => section.Body.ReadAsync(buffer, cancellationToken).AsTask(), cancellationToken)) > 0)
            {
                total += read;
                if (total > settings.MaxBytes)
                {
                    return (null, total, string.Empty, TooLarge());
                }

                hash.AppendData(buffer, 0, read);
                await temp.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        // A second part of any kind is not what this endpoint takes.
        if (await Reading(() => reader.ReadNextSectionAsync(cancellationToken), cancellationToken) is not null)
        {
            return (null, total, string.Empty, Invalid(OnePartSentence));
        }

        await temp.FlushAsync(cancellationToken);
        return (rawName, total, Convert.ToHexStringLower(hash.GetHashAndReset()), null);
    }

    // A read of the request body. A body that ends where the multipart reader still expects its boundary raises an IOException,
    // which is a body that is not valid multipart (InvalidDataException, a 400); the server's own refusals (a body over the
    // limit is a BadHttpRequestException, also an IOException) and a cancelled request are left alone.
    private static async Task<T> Reading<T>(Func<Task<T>> read, CancellationToken cancellationToken)
    {
        try
        {
            return await read();
        }
        catch (BadHttpRequestException)
        {
            throw;
        }
        catch (IOException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidDataException("The multipart body ended early.", error);
        }
    }

    // The part is a file (it has a file name) in the field "file". The part's own Content-Type is never read.
    private static bool TryFilePart(MultipartSection section, out string? fileName)
    {
        fileName = null;
        var disposition = section.GetContentDispositionHeader();
        if (disposition is null
            || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(disposition.Name).Value != "file")
        {
            return false;
        }

        var star = disposition.FileNameStar;
        var plain = HeaderUtilities.RemoveQuotes(disposition.FileName);
        if (StringSegment.IsNullOrEmpty(star) && StringSegment.IsNullOrEmpty(plain))
        {
            return false;
        }

        fileName = (StringSegment.IsNullOrEmpty(star) ? plain : star).Value;
        return true;
    }

    private sealed record OwnerRef(Site Site, Guid Id, string Ref);

    // The owner by the route's own shape and lookup, in the one site's context. Anything else is null (a 404).
    private async Task<OwnerRef?> FindOwnerAsync(AttachmentOwner kind, string site, string owner, CancellationToken cancellationToken)
    {
        if (!BusinessSites.TryParse(site, out var parsed))
        {
            return null;
        }

        var db = SiteDbContexts.For(services, parsed);
        Guid? id;
        switch (kind)
        {
            case AttachmentOwner.Quote:
                if (!QuoteAdmin.TryRoute(site, owner, out _))
                {
                    return null;
                }

                id = await db.Quotes.AsNoTracking().Where(q => q.QuoteNumber == owner).Select(q => (Guid?)q.Id).SingleOrDefaultAsync(cancellationToken);
                break;
            case AttachmentOwner.Invoice:
                if (!InvoiceRules.IsNumber(owner))
                {
                    return null;
                }

                id = await db.Invoices.AsNoTracking().Where(i => i.InvoiceNumber == owner).Select(i => (Guid?)i.Id).SingleOrDefaultAsync(cancellationToken);
                break;
            default:
                if (!TryId(owner, out var appointmentId))
                {
                    return null;
                }

                id = await db.Appointments.AsNoTracking().Where(a => a.Id == appointmentId).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(cancellationToken);
                break;
        }

        return id is { } value ? new OwnerRef(parsed, value, owner) : null;
    }

    // The hyphenated form only: no braces, no bare digits, no other way to spell the same id.
    private static bool TryId(string text, out Guid id)
    {
        id = default;
        return text.Length == 36 && Guid.TryParseExact(text, "D", out id);
    }

    private static Task<int> LiveCountAsync(BusinessDbContext db, AttachmentOwner kind, Guid ownerId, CancellationToken cancellationToken) =>
        db.Attachments.CountAsync(a => a.OwnerType == kind && a.OwnerId == ownerId && a.DeletedAt == null, cancellationToken);

    // Held until the transaction ends: two uploads to one owner take turns.
    private static Task LockOwnerAsync(BusinessDbContext db, Site site, AttachmentOwner kind, Guid ownerId, CancellationToken cancellationToken)
    {
        var key = $"{site.Schema()}:attachments:{kind}:{ownerId:D}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    private async Task DeleteObjectQuietlyAsync(string key, Guid id)
    {
        try
        {
            // Not the request's token: the row is already settled, and an aborted request must not leave the object behind.
            await store.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "The object {ObjectKey} of attachment {AttachmentId} could not be deleted; the key stays on the row.", key, id);
        }
    }

    private static string SegmentOf(AttachmentOwner kind) => Owners.Single(owner => owner.Kind == kind).Segment;

    private static AttachmentItem Item(Attachment row) =>
        new(row.Id, row.FileName, row.ContentType, row.SizeBytes, row.UploadedBy, row.CreatedAt);

    private static IResult NotFound(string sentence) => Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: sentence);

    private static IResult Unavailable(string sentence) => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: sentence);

    private static IResult TooLarge() =>
        Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, detail: "That file is too large. The limit is 50 MiB.");

    private static IResult TooMany(AttachmentOwner kind) =>
        Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            detail: $"This {kind.ToString().ToLowerInvariant()} already has {AttachmentLimits.MaxPerOwner} files. Remove one first.");

    // A 400 on the field "file", like the other endpoints' validation problems.
    private static IResult Invalid(string sentence) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [sentence] });
}
