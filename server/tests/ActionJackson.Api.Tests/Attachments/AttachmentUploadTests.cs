using System.Net;
using System.Text;
using System.Text.Json;
using ActionJackson.Api.Attachments;
using ActionJackson.Core;
using ActionJackson.Core.Attachments;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Attachments;

[Collection(AttachmentCollection.Name)]
public class AttachmentUploadTests(SharedAttachmentHost shared) : AttachmentTestBase(shared)
{
    [DbTheory]
    [InlineData(AttachmentOwner.Quote)]
    [InlineData(AttachmentOwner.Invoice)]
    [InlineData(AttachmentOwner.Appointment)]
    public async Task A_file_is_attached_to_each_kind_of_owner_and_streamed_to_the_store(AttachmentOwner kind)
    {
        var (session, email) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, kind);

        using var response = await Upload(session, owner, Pdf, "scope of work.pdf");

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal("scope of work.pdf", body.GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", body.GetProperty("contentType").GetString());
        Assert.Equal(Pdf.Length, body.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(email, body.GetProperty("uploadedBy").GetString());
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"{owner.Path}/{id}", response.Headers.Location?.OriginalString);

        var row = Assert.Single(await Rows(owner));
        Assert.Equal(id, row.Id);
        Assert.Equal($"lan/{kind.ToString().ToLowerInvariant()}/{id}", row.ObjectKey);
        Assert.Equal(System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Pdf)), row.Sha256);
        Assert.Null(row.DeletedAt);
        var stored = Assert.Single(Store.Objects);
        Assert.Equal(row.ObjectKey, stored.Key);
        Assert.Equal(Pdf, stored.Value.Bytes);
        Assert.Equal("application/pdf", stored.Value.ContentType);
    }

    [DbFact]
    public async Task A_car_owner_is_attached_through_its_own_site_only()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Car, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        await Ok(response, HttpStatusCode.Created);
        Assert.Single(await Rows(owner));
        Assert.StartsWith("car/quote/", Assert.Single(Store.Objects).Key);
        await using var lan = database.Lan();
        Assert.False(await lan.Attachments.AnyAsync(a => a.OwnerId == owner.Id));
    }

    public static TheoryData<string, string, string, string> Types => new()
    {
        { "a.pdf", "pdf", "application/pdf", "%PDF" },
        { "a.jpg", "jpeg", "image/jpeg", "jpeg" },
        { "a.png", "png", "image/png", "png" },
        { "a.gif", "gif", "image/gif", "gif" },
        { "a.doc", "doc", "application/msword", "doc" },
        { "a.docx", "docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx" },
        { "a.txt", "text", "text/plain; charset=utf-8", "text" },
    };

    private static byte[] Sample(string kind) => kind switch
    {
        "%PDF" or "pdf" => Pdf,
        "jpeg" => Jpeg,
        "png" => Png,
        "gif" => Gif,
        "doc" => Ole,
        "docx" => Docx(),
        _ => Text,
    };

    [DbTheory]
    [MemberData(nameof(Types))]
    public async Task Every_allowed_type_is_accepted_and_stored_with_the_detected_content_type(string name, string label, string contentType, string sample)
    {
        Assert.NotEmpty(label);
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        // The client says it is a video: the bytes decide.
        using var response = await Upload(session, owner, Sample(sample), name, mime: "video/mp4");

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal(contentType, body.GetProperty("contentType").GetString());
        Assert.Equal(contentType, Assert.Single(await Rows(owner)).ContentType);
        Assert.Equal(contentType, Assert.Single(Store.Objects).Value.ContentType);
    }

    [DbFact]
    public async Task A_png_named_pdf_is_stored_as_a_png()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, Png, "invoice.pdf", mime: "application/pdf");

        var body = await Ok(response, HttpStatusCode.Created);
        Assert.Equal("image/png", body.GetProperty("contentType").GetString());
    }

    [DbTheory]
    [InlineData("setup.pdf")]
    [InlineData("setup.exe")]
    public async Task An_executable_is_refused_whatever_its_name_or_mime_type(string name)
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, Exe, name, mime: "application/pdf");

        var problem = await Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal(AttachmentTypes.Refusal, Sentence(problem));
        await NothingStored(owner);
    }

    [DbTheory]
    [InlineData("sheet.xls")]
    [InlineData("notes.pdf")]
    public async Task Ole_with_another_name_and_text_with_another_name_are_refused(string name)
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var ole = await Upload(session, owner, Ole, name);
        using var text = await Upload(session, owner, Text, name);

        await Problem(ole, HttpStatusCode.BadRequest);
        await Problem(text, HttpStatusCode.BadRequest);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_file_with_no_bytes_is_a_400()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, [], "empty.txt");

        var problem = await Problem(response, HttpStatusCode.BadRequest);
        Assert.Contains("empty", Sentence(problem), StringComparison.OrdinalIgnoreCase);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_name_is_stripped_of_its_path_and_the_client_cannot_choose_the_key()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var traversal = await Upload(session, owner, Text, "../../etc/passwd.txt");
        using var windows = await Upload(session, owner, Pdf, "C:\\x\\y.pdf");
        using var rtl = await Upload(session, owner, Pdf, "invoice\u202Efdp.pdf");
        using var none = await Upload(session, owner, Pdf, "\u202E");

        Assert.Equal("passwd.txt", (await Ok(traversal, HttpStatusCode.Created)).GetProperty("fileName").GetString());
        Assert.Equal("y.pdf", (await Ok(windows, HttpStatusCode.Created)).GetProperty("fileName").GetString());
        Assert.Equal("invoicefdp.pdf", (await Ok(rtl, HttpStatusCode.Created)).GetProperty("fileName").GetString());
        Assert.Equal("file.pdf", (await Ok(none, HttpStatusCode.Created)).GetProperty("fileName").GetString());
        Assert.All(Store.Objects.Keys, key => Assert.Matches("^lan/quote/[0-9a-f-]{36}$", key));
    }

    [DbFact]
    public async Task A_long_name_is_kept_to_255_characters_with_its_extension()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, Pdf, new string('a', 300) + ".pdf");

        var name = (await Ok(response, HttpStatusCode.Created)).GetProperty("fileName").GetString()!;
        Assert.Equal(255, name.Length);
        Assert.EndsWith(".pdf", name);
    }

    [DbFact]
    public async Task The_audit_row_has_the_type_and_size_and_never_the_file_name()
    {
        var (session, email) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Invoice);

        using var response = await Upload(session, owner, Pdf, "secret-customer-name.pdf");

        var id = (await Ok(response, HttpStatusCode.Created)).GetProperty("id").GetString()!;
        await using var core = database.Core();
        var row = await core.AuditLog.AsNoTracking().SingleAsync(a => a.EntityId == id);
        Assert.Equal("attachment-add", row.Action);
        Assert.Equal("attachment", row.EntityType);
        Assert.Equal(Site.Lan, row.Site);
        Assert.Equal(email, row.Actor);
        Assert.DoesNotContain("secret-customer-name", row.Data);
        var data = JsonDocument.Parse(row.Data).RootElement;
        Assert.Equal("Invoice", data.GetProperty("ownerType").GetString());
        Assert.Equal(owner.Ref, data.GetProperty("owner").GetString());
        Assert.Equal("application/pdf", data.GetProperty("contentType").GetString());
        Assert.Equal(Pdf.Length, data.GetProperty("sizeBytes").GetInt64());
    }

    [DbFact]
    public async Task An_upload_never_touches_the_owners_version()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        var owner = new Owner(Site.Lan, AttachmentOwner.Quote, quote.Number, quote.Id);

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        await Ok(response, HttpStatusCode.Created);
        await using var db = database.Lan();
        Assert.Equal(quote.UpdatedAt, (await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id)).UpdatedAt);
    }

    [DbFact]
    public async Task A_body_that_is_not_multipart_is_a_415()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var json = await session.Post(owner.Path, new System.Text.Json.Nodes.JsonObject { ["file"] = "x" });
        using var text = await Send(session, owner.Path, new StringContent("hello", Encoding.UTF8, "text/plain"));
        using var urlencoded = await Send(session, owner.Path, new FormUrlEncodedContent([new("file", "x")]));

        await Problem(json, HttpStatusCode.UnsupportedMediaType);
        await Problem(text, HttpStatusCode.UnsupportedMediaType);
        await Problem(urlencoded, HttpStatusCode.UnsupportedMediaType);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_multipart_body_with_no_boundary_or_garbage_is_a_400()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        var noBoundary = new ByteArrayContent(Pdf);
        noBoundary.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data");
        var garbage = new ByteArrayContent("this is not multipart at all"u8.ToArray());
        garbage.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=xyz");

        using var first = await Send(session, owner.Path, noBoundary);
        using var second = await Send(session, owner.Path, garbage);

        await Problem(first, HttpStatusCode.BadRequest);
        await Problem(second, HttpStatusCode.BadRequest);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_body_with_two_file_parts_is_a_400_and_nothing_is_stored()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var form = new MultipartFormDataContent();
        AddFile(form, Pdf, "a.pdf");
        AddFile(form, Png, "b.png");

        using var response = await Send(session, owner.Path, form);

        var problem = await Problem(response, HttpStatusCode.BadRequest);
        Assert.Contains("one file", Sentence(problem), StringComparison.OrdinalIgnoreCase);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_body_with_no_file_part_or_the_wrong_field_is_a_400()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var textOnly = new MultipartFormDataContent { { new StringContent("hello"), "file" } };

        using var empty = await Send(session, owner.Path, new MultipartFormDataContent());
        using var field = await Send(session, owner.Path, Form(Pdf, "a.pdf", field: "attachment"));
        using var notAFile = await Send(session, owner.Path, textOnly);
        var extra = Form(Pdf, "a.pdf");
        extra.Add(new StringContent("x"), "note");
        using var withNote = await Send(session, owner.Path, extra);

        await Problem(empty, HttpStatusCode.BadRequest);
        await Problem(field, HttpStatusCode.BadRequest);
        await Problem(notAFile, HttpStatusCode.BadRequest);
        await Problem(withNote, HttpStatusCode.BadRequest);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task A_file_of_exactly_the_cap_is_accepted_and_one_byte_more_is_a_413_with_nothing_stored()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var exact = Enumerable.Repeat((byte)'a', (int)SharedAttachmentHost.TestCap).ToArray();
        var over = Enumerable.Repeat((byte)'a', (int)SharedAttachmentHost.TestCap + 1).ToArray();

        using var tooBig = await Upload(session, owner, over, "big.txt");
        var problem = await Problem(tooBig, HttpStatusCode.RequestEntityTooLarge);
        Assert.Contains("too large", Sentence(problem), StringComparison.OrdinalIgnoreCase);
        await NothingStored(owner);

        using var fits = await Upload(session, owner, exact, "fits.txt");
        Assert.Equal(SharedAttachmentHost.TestCap, (await Ok(fits, HttpStatusCode.Created)).GetProperty("sizeBytes").GetInt64());
    }

    [DbFact]
    public async Task The_declared_length_is_not_trusted_and_the_bytes_are_counted()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        // No Content-Length on the part or the request: the body is chunked.
        var over = Enumerable.Repeat((byte)'a', (int)SharedAttachmentHost.TestCap + 10).ToArray();

        using var response = await Send(session, owner.Path, new ChunkedContent(Form(over, "big.txt")).Typed());

        await Problem(response, HttpStatusCode.RequestEntityTooLarge);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task The_upload_raises_the_body_limit_for_this_request_only()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var upload = await Upload(session, owner, Pdf, "a.pdf");
        using var list = await session.Get(owner.Path);

        await Ok(upload, HttpStatusCode.Created);
        Assert.Equal(SharedAttachmentHost.TestCap + AttachmentLimits.FramingBytes, BodyLimits.ByPath[$"POST {owner.Path}"].MaxRequestBodySize);
        Assert.Equal(30_000_000, BodyLimits.ByPath[$"GET {owner.Path}"].MaxRequestBodySize);
    }

    [DbFact]
    public async Task A_write_without_the_antiforgery_header_is_a_400_and_the_body_is_never_read()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, owner, Pdf, "a.pdf", withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Store.PutCalls);
        await NothingStored(owner);
    }

    [DbFact]
    public async Task No_session_is_a_401()
    {
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(host.NewSession(), owner, Pdf, "a.pdf");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, Store.PutCalls);
    }

    [DbFact]
    public async Task An_unknown_owner_or_site_is_a_404_and_nothing_is_stored()
    {
        var (session, _) = await SignedIn();
        var known = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var paths = new[]
        {
            "/api/admin/lan/quotes/00000000/attachments",
            "/api/admin/lan/quotes/abc/attachments",
            "/api/admin/lan/invoices/INV-2026-000000/attachments",
            $"/api/admin/lan/appointments/{Guid.NewGuid():D}/attachments",
            $"/api/admin/lan/appointments/{Guid.NewGuid():N}/attachments",
            "/api/admin/lan/appointments/not-a-guid/attachments",
            $"/api/admin/main/quotes/{known.Ref}/attachments",
            $"/api/admin/LAN/quotes/{known.Ref}/attachments",
            // A lan quote number on the car site.
            $"/api/admin/car/quotes/{known.Ref}/attachments",
        };

        foreach (var path in paths)
        {
            using var response = await Send(session, path, Form(Pdf, "a.pdf"));
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {response.StatusCode}");
        }

        Assert.Equal(0, Store.PutCalls);
    }

    [DbFact]
    public async Task A_store_that_fails_is_a_503_with_no_row()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        Store.FailPut = true;

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        var problem = await Problem(response, HttpStatusCode.ServiceUnavailable);
        Assert.Equal("File storage is not available right now.", Sentence(problem));
        Assert.Empty(await Rows(owner));
    }

    [DbFact]
    public async Task A_store_that_is_not_set_up_is_a_503_before_anything_is_read()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        Store.Configured = false;

        using var upload = await Upload(session, owner, Pdf, "a.pdf");
        using var list = await session.Get(owner.Path);

        var problem = await Problem(upload, HttpStatusCode.ServiceUnavailable);
        Assert.Equal("File storage is not set up.", Sentence(problem));
        Assert.Equal(0, Store.PutCalls);
        // The list is the database's alone: the rest of the API works.
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Store.Configured = true;
    }

    [DbFact]
    public async Task A_row_that_cannot_be_inserted_after_the_put_deletes_the_object_and_is_a_problem()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        // Between the put and the insert, another row takes the key: the insert breaks the unique key.
        Store.AfterPut = async key =>
        {
            await using var db = database.Lan();
            db.Attachments.Add(new Attachment
            {
                OwnerType = AttachmentOwner.Quote,
                OwnerId = Guid.NewGuid(),
                ObjectKey = key,
                FileName = "x.pdf",
                ContentType = "application/pdf",
                SizeBytes = 1,
                Sha256 = new string('0', 64),
                UploadedBy = "x",
            });
            await db.SaveChangesAsync();
        };

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(Store.Objects);
        Assert.Equal(1, Store.DeleteCalls);
        Assert.Empty(await Rows(owner));
    }

    [DbFact]
    public async Task A_refusal_inside_the_transaction_deletes_the_object_too()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        // The owner fills up to the limit between the early check and the locked one.
        Store.AfterPut = async _ =>
        {
            for (var i = 0; i < AttachmentLimits.MaxPerOwner; i++)
            {
                await SeedAttachment(owner, withObject: false);
            }
        };

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        await Problem(response, HttpStatusCode.Conflict);
        Assert.Empty(Store.Objects);
        Assert.Equal(AttachmentLimits.MaxPerOwner, (await Rows(owner)).Count);
    }

    [DbFact]
    public async Task A_failing_cleanup_does_not_change_the_answer()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        Store.AfterPut = async _ =>
        {
            for (var i = 0; i < AttachmentLimits.MaxPerOwner; i++)
            {
                await SeedAttachment(owner, withObject: false);
            }

            Store.FailDelete = true;
        };

        using var response = await Upload(session, owner, Pdf, "a.pdf");

        await Problem(response, HttpStatusCode.Conflict);
    }

    [DbFact]
    public async Task The_twenty_first_live_attachment_is_a_409_and_a_removal_makes_room()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        Attachment first = null!;
        for (var i = 0; i < AttachmentLimits.MaxPerOwner; i++)
        {
            var row = await SeedAttachment(owner);
            first ??= row;
        }

        using var refused = await Upload(session, owner, Pdf, "21.pdf");
        var problem = await Problem(refused, HttpStatusCode.Conflict);
        Assert.Contains("20", Sentence(problem));
        Assert.Equal(0, Store.PutCalls);

        using var removed = await session.Send(HttpMethod.Delete, owner.ItemPath(first.Id.ToString("D")), null, withToken: true);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var accepted = await Upload(session, owner, Pdf, "21.pdf");
        await Ok(accepted, HttpStatusCode.Created);
    }

    [DbFact]
    public async Task Other_owners_attachments_do_not_count_toward_the_limit()
    {
        var (session, _) = await SignedIn();
        var full = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        for (var i = 0; i < AttachmentLimits.MaxPerOwner; i++)
        {
            await SeedAttachment(full);
        }

        var other = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await Upload(session, other, Pdf, "a.pdf");

        await Ok(response, HttpStatusCode.Created);
    }

    [DbFact]
    public async Task Two_uploads_at_the_same_time_with_one_place_left_are_one_201_and_one_409()
    {
        var first = await SignedIn();
        var second = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        for (var i = 0; i < AttachmentLimits.MaxPerOwner - 1; i++)
        {
            await SeedAttachment(owner);
        }

        var calls = await Task.WhenAll(
            Upload(first.Session, owner, Pdf, "a.pdf"),
            Upload(second.Session, owner, Pdf, "b.pdf"));
        using var a = calls[0];
        using var b = calls[1];

        var statuses = new[] { a.StatusCode, b.StatusCode }.Order().ToArray();
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], statuses);
        Assert.Equal(AttachmentLimits.MaxPerOwner, (await Rows(owner)).Count);
        Assert.Equal(AttachmentLimits.MaxPerOwner, Store.Objects.Count);
    }

    [DbFact]
    public async Task The_upload_limit_is_twenty_requests_in_the_window_and_the_21st_is_a_429()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        for (var i = 0; i < 20; i++)
        {
            using var ok = await Upload(session, owner, Text, $"{i}.txt");
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        using var limited = await Upload(session, owner, Text, "21.txt");

        var problem = await Problem(limited, HttpStatusCode.TooManyRequests);
        Assert.Equal("Too many file uploads. Please try again later.", Sentence(problem));
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    private async Task NothingStored(Owner owner)
    {
        Assert.Empty(await Rows(owner));
        Assert.Empty(Store.Objects);
    }

    // A request body sent without a length (chunked): the server cannot see how big it is until it has read it.
    private sealed class ChunkedContent(HttpContent inner) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            await inner.CopyToAsync(stream);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        public ChunkedContent Typed()
        {
            Headers.ContentType = inner.Headers.ContentType;
            return this;
        }
    }
}
