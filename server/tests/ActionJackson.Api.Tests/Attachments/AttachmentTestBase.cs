using System.IO.Compression;
using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Admin;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Attachments;

// What the attachment test classes share: owners, files, the calls. They are one collection on one host with a fake store.
public abstract class AttachmentTestBase : InvoiceTestBase
{
    private static int serial;

    private readonly SharedAttachmentHost attachmentHost;

    protected AttachmentTestBase(SharedAttachmentHost shared)
        : base(shared)
    {
        attachmentHost = shared;
        shared.Store.Reset();
    }

    internal FakeAttachmentStore Store => attachmentHost.Store;

    internal BodyLimitRecorder BodyLimits => attachmentHost.BodyLimits;

    internal sealed record Owner(Site Site, AttachmentOwner Kind, string Ref, Guid Id)
    {
        public string Path => $"/api/admin/{Site.Schema()}/{Segment(Kind)}/{Ref}/attachments";

        public string ItemPath(string id) => $"{Path}/{id}";
    }

    internal static string Segment(AttachmentOwner kind) => kind switch
    {
        AttachmentOwner.Quote => "quotes",
        AttachmentOwner.Invoice => "invoices",
        _ => "appointments",
    };

    // A quote, an invoice or an appointment of its own.
    internal async Task<Owner> SeedOwner(Site site, AttachmentOwner kind)
    {
        switch (kind)
        {
            case AttachmentOwner.Quote:
                var quote = await SeedQuote(site, Token());
                return new Owner(site, kind, quote.Number, quote.Id);
            case AttachmentOwner.Invoice:
                var invoice = await SeedInvoice(site, Token());
                return new Owner(site, kind, invoice.Number, invoice.Id);
            default:
                var customer = new Customer { Name = Token(), Email = $"{Guid.NewGuid():N}@example.com" };
                var start = new DateTimeOffset(2030, 1, 1, 15, 0, 0, TimeSpan.Zero).AddDays(Interlocked.Increment(ref serial));
                var appointment = new Appointment
                {
                    CustomerId = customer.Id,
                    Kind = "survey",
                    StartsAt = start,
                    EndsAt = start.AddHours(1),
                    Status = AppointmentStatus.Scheduled,
                };
                await using (var db = Open(site))
                {
                    db.Customers.Add(customer);
                    db.Appointments.Add(appointment);
                    await db.SaveChangesAsync();
                }

                return new Owner(site, kind, appointment.Id.ToString("D"), appointment.Id);
        }
    }

    // A row made straight in the database, with an object in the fake store under its key.
    internal async Task<Attachment> SeedAttachment(Owner owner, string fileName = "seed.pdf", string contentType = "application/pdf", byte[]? bytes = null, bool withObject = true)
    {
        bytes ??= Pdf;
        var id = Guid.CreateVersion7();
        var row = new Attachment
        {
            Id = id,
            OwnerType = owner.Kind,
            OwnerId = owner.Id,
            ObjectKey = $"{owner.Site.Schema()}/{owner.Kind.ToString().ToLowerInvariant()}/{id}",
            FileName = fileName,
            ContentType = contentType,
            SizeBytes = bytes.Length,
            Sha256 = System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
            UploadedBy = "seed@example.com",
            CreatedAt = Base.AddMinutes(Interlocked.Increment(ref serial)),
        };
        await using (var db = Open(owner.Site))
        {
            db.Attachments.Add(row);
            await db.SaveChangesAsync();
        }

        if (withObject)
        {
            Store.Objects[row.ObjectKey] = new FakeAttachmentStore.Stored(bytes, contentType);
        }

        return row;
    }

    internal async Task<List<Attachment>> Rows(Owner owner)
    {
        await using var db = Open(owner.Site);
        return await db.Attachments.AsNoTracking()
            .Where(a => a.OwnerType == owner.Kind && a.OwnerId == owner.Id)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync();
    }

    internal static MultipartFormDataContent Form(byte[] bytes, string fileName, string field = "file", string? mime = "application/octet-stream")
    {
        var form = new MultipartFormDataContent();
        AddFile(form, bytes, fileName, field, mime);
        return form;
    }

    internal static void AddFile(MultipartFormDataContent form, byte[] bytes, string fileName, string field = "file", string? mime = "application/octet-stream")
    {
        var part = new ByteArrayContent(bytes);
        if (mime is not null)
        {
            part.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(mime);
        }

        form.Add(part, field, fileName);
    }

    internal Task<HttpResponseMessage> Upload(AdminSession session, Owner owner, byte[] bytes, string fileName, string? mime = "application/octet-stream", bool withToken = true) =>
        Send(session, owner.Path, Form(bytes, fileName, mime: mime), withToken);

    internal static Task<HttpResponseMessage> Send(AdminSession session, string path, HttpContent content, bool withToken = true) =>
        session.Post(path, null, withToken, configure: request => request.Content = content);

    internal static async Task<JsonElement> Problem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await AdminSession.Json(response);
    }

    // The sentence of a refusal: the detail of a problem, or the first message of a validation problem on the field.
    internal static string Sentence(JsonElement problem, string field = "file") =>
        problem.TryGetProperty("errors", out var errors) && errors.TryGetProperty(field, out var messages)
            ? messages[0].GetString()!
            : problem.GetProperty("detail").GetString()!;

    internal static readonly byte[] Pdf = [.. "%PDF-1.7\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF\n"u8];
    internal static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF"u8, 0x00, 0xFF, 0xD9];
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
    internal static readonly byte[] Gif = [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0];
    internal static readonly byte[] Ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0, 0, 0, 0, 0];
    internal static readonly byte[] Text = [.. "Gate code 1234\r\nBring the ladder.\n"u8];
    internal static readonly byte[] Exe = [.. "MZ"u8, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00];

    internal static byte[] Docx()
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "[Content_Types].xml", "word/document.xml" })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write("<x/>");
            }
        }

        return memory.ToArray();
    }
}
