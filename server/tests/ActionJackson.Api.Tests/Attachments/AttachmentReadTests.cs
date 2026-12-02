using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Admin;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Attachments;

[Collection(AttachmentCollection.Name)]
public class AttachmentReadTests(SharedAttachmentHost shared) : AttachmentTestBase(shared)
{
    private Task<HttpResponseMessage> Delete(AdminSession session, string path, bool withToken = true) =>
        session.Send(HttpMethod.Delete, path, null, withToken);

    [DbTheory]
    [InlineData(AttachmentOwner.Quote)]
    [InlineData(AttachmentOwner.Invoice)]
    [InlineData(AttachmentOwner.Appointment)]
    public async Task The_list_is_oldest_first_and_has_only_live_files_of_this_owner(AttachmentOwner kind)
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, kind);
        var other = await SeedOwner(Site.Lan, kind);
        var first = await SeedAttachment(owner, "first.pdf");
        var second = await SeedAttachment(owner, "second.txt", "text/plain; charset=utf-8", Text);
        await SeedAttachment(other, "not-mine.pdf");
        var gone = await SeedAttachment(owner, "gone.pdf");
        await using (var db = database.Lan())
        {
            await db.Attachments.Where(a => a.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, Base));
        }

        using var response = await session.Get(owner.Path);

        var body = await Ok(response);
        var items = body.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(first.Id, items[0].GetProperty("id").GetGuid());
        Assert.Equal("first.pdf", items[0].GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", items[0].GetProperty("contentType").GetString());
        Assert.Equal(Pdf.Length, items[0].GetProperty("sizeBytes").GetInt64());
        Assert.Equal("seed@example.com", items[0].GetProperty("uploadedBy").GetString());
        Assert.Equal(first.CreatedAt, items[0].GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(second.Id, items[1].GetProperty("id").GetGuid());
        Assert.False(items[0].TryGetProperty("objectKey", out _));
        Assert.False(items[0].TryGetProperty("sha256", out _));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [DbFact]
    public async Task An_owner_with_no_files_has_an_empty_list()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var response = await session.Get(owner.Path);

        Assert.Equal(0, (await Ok(response)).GetProperty("items").GetArrayLength());
    }

    [DbFact]
    public async Task The_list_of_an_unknown_owner_or_without_a_session_is_refused()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);

        using var unknown = await session.Get("/api/admin/lan/quotes/00000000/attachments");
        using var wrongSite = await session.Get($"/api/admin/car/quotes/{owner.Ref}/attachments");
        using var anonymous = await host.NewSession().Get(owner.Path);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongSite.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [DbFact]
    public async Task A_download_is_the_stored_bytes_as_an_attachment_with_the_hardening_headers()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner, "plan.pdf");

        using var response = await session.Get(owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Pdf, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.ToString());
        Assert.Equal(Pdf.Length, response.Content.Headers.ContentLength);
        Assert.Equal("attachment; filename=\"plan.pdf\"; filename*=UTF-8''plan.pdf", response.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("sandbox; default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(response.Headers.CacheControl is { NoStore: true, Private: true });
    }

    [DbTheory]
    [InlineData("say \"hi\" é.pdf", "say _hi_ _.pdf", "say%20%22hi%22%20%C3%A9.pdf")]
    [InlineData("a;b\\c%d.pdf", "a_b_c_d.pdf", "a%3Bb%5Cc%25d.pdf")]
    [InlineData("it's (1).pdf", "it's (1).pdf", "it%27s%20%281%29.pdf")]
    [InlineData("日本.pdf", "__.pdf", "%E6%97%A5%E6%9C%AC.pdf")]
    public async Task The_name_in_the_header_has_an_ascii_fallback_and_an_encoded_form(string name, string ascii, string encoded)
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner, name);

        using var response = await session.Get(owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal($"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}", response.Content.Headers.GetValues("Content-Disposition").Single());
    }

    [DbFact]
    public async Task A_text_file_is_served_with_its_stored_type_and_never_inline()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner, "<script>.txt", "text/plain; charset=utf-8", Text);

        using var response = await session.Get(owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.StartsWith("attachment;", response.Content.Headers.GetValues("Content-Disposition").Single());
    }

    [DbFact]
    public async Task A_download_needs_a_session()
    {
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner);

        using var response = await host.NewSession().Get(owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DbFact]
    public async Task An_attachment_is_found_only_under_its_own_owner_site_and_kind()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var another = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var carQuote = await SeedOwner(Site.Car, AttachmentOwner.Quote);
        var invoice = await SeedOwner(Site.Lan, AttachmentOwner.Invoice);
        var row = await SeedAttachment(owner);
        var id = row.Id.ToString("D");

        var wrong = new[]
        {
            another.ItemPath(id),
            carQuote.ItemPath(id),
            // The lan quote's number on the car route, and the attachment under an invoice route.
            $"/api/admin/car/quotes/{owner.Ref}/attachments/{id}",
            invoice.ItemPath(id),
            owner.ItemPath(Guid.NewGuid().ToString("D")),
            owner.ItemPath(id.Replace("-", string.Empty, StringComparison.Ordinal)),
            owner.ItemPath(id.ToUpperInvariant()) + "x",
            owner.ItemPath("not-a-guid"),
            owner.ItemPath("{" + id + "}"),
        };

        foreach (var path in wrong)
        {
            using var get = await session.Get(path);
            using var delete = await Delete(session, path);
            Assert.True(get.StatusCode == HttpStatusCode.NotFound, $"GET {path}: {get.StatusCode}");
            Assert.True(delete.StatusCode == HttpStatusCode.NotFound, $"DELETE {path}: {delete.StatusCode}");
        }

        // Nothing was removed by any of them.
        Assert.Single(await Rows(owner), a => a.DeletedAt is null);
        Assert.Contains(row.ObjectKey, Store.Objects.Keys);
    }

    [DbFact]
    public async Task A_removed_attachment_is_a_404_for_get_and_delete()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner);
        await using (var db = database.Lan())
        {
            await db.Attachments.Where(a => a.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, Base));
        }

        using var get = await session.Get(owner.ItemPath(row.Id.ToString("D")));
        using var delete = await Delete(session, owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [DbFact]
    public async Task A_row_whose_object_is_missing_is_a_404_and_is_logged()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner, withObject: false);

        using var response = await session.Get(owner.ItemPath(row.Id.ToString("D")));

        await Problem(response, HttpStatusCode.NotFound);
        Assert.Contains(host.Forms.Logs.Lines, entry => entry.Message.Contains(row.Id.ToString("D"), StringComparison.Ordinal));
    }

    [DbFact]
    public async Task A_store_that_is_down_or_not_set_up_is_a_503_on_download()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner);

        Store.FailGet = true;
        using var down = await session.Get(owner.ItemPath(row.Id.ToString("D")));
        Store.FailGet = false;
        Store.Configured = false;
        using var off = await session.Get(owner.ItemPath(row.Id.ToString("D")));

        var down503 = await Problem(down, HttpStatusCode.ServiceUnavailable);
        Assert.Equal("File storage is not available right now.", Sentence(down503));
        var off503 = await Problem(off, HttpStatusCode.ServiceUnavailable);
        Assert.Equal("File storage is not set up.", Sentence(off503));
    }

    [DbFact]
    public async Task A_removal_marks_the_row_removes_the_object_and_writes_an_audit_row_without_the_name()
    {
        var (session, email) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Invoice);
        var row = await SeedAttachment(owner, "private-name.pdf");
        var keep = await SeedAttachment(owner, "keep.pdf");

        using var response = await Delete(session, owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var rows = await Rows(owner);
        Assert.NotNull(rows.Single(a => a.Id == row.Id).DeletedAt);
        Assert.Null(rows.Single(a => a.Id == keep.Id).DeletedAt);
        Assert.DoesNotContain(row.ObjectKey, Store.Objects.Keys);
        Assert.Contains(keep.ObjectKey, Store.Objects.Keys);
        await using var core = database.Core();
        var audit = await core.AuditLog.AsNoTracking().SingleAsync(a => a.EntityId == row.Id.ToString("D"));
        Assert.Equal("attachment-remove", audit.Action);
        Assert.Equal("attachment", audit.EntityType);
        Assert.Equal(Site.Lan, audit.Site);
        Assert.Equal(email, audit.Actor);
        Assert.DoesNotContain("private-name", audit.Data);
        var data = JsonDocument.Parse(audit.Data).RootElement;
        Assert.Equal("Invoice", data.GetProperty("ownerType").GetString());
        Assert.Equal(owner.Ref, data.GetProperty("owner").GetString());
        Assert.Equal("application/pdf", data.GetProperty("contentType").GetString());

        using var list = await session.Get(owner.Path);
        Assert.Equal(1, (await Ok(list)).GetProperty("items").GetArrayLength());
        using var again = await Delete(session, owner.ItemPath(row.Id.ToString("D")));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [DbFact]
    public async Task A_removal_whose_object_cannot_be_deleted_still_succeeds_and_keeps_the_key_for_a_sweep()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner);
        Store.FailDelete = true;

        using var response = await Delete(session, owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var kept = Assert.Single(await Rows(owner));
        Assert.NotNull(kept.DeletedAt);
        Assert.Equal(row.ObjectKey, kept.ObjectKey);
        Assert.Contains(row.ObjectKey, Store.Objects.Keys);
        Assert.Contains(host.Forms.Logs.Lines, entry => entry.Message.Contains(row.Id.ToString("D"), StringComparison.Ordinal));
    }

    [DbFact]
    public async Task A_removal_is_open_to_any_admin_and_needs_the_antiforgery_header()
    {
        var (session, _) = await SignedIn();
        var owner = await SeedOwner(Site.Lan, AttachmentOwner.Quote);
        var row = await SeedAttachment(owner);

        using var noToken = await Delete(session, owner.ItemPath(row.Id.ToString("D")), withToken: false);
        using var anonymous = await Delete(host.NewSession(), owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Null(Assert.Single(await Rows(owner)).DeletedAt);
        Assert.Contains(row.ObjectKey, Store.Objects.Keys);
    }

    [DbFact]
    public async Task Removing_a_file_never_touches_the_owners_version()
    {
        var (session, _) = await SignedIn();
        var quote = await SeedQuote(Site.Lan, Token());
        var owner = new Owner(Site.Lan, AttachmentOwner.Quote, quote.Number, quote.Id);
        var row = await SeedAttachment(owner);

        using var response = await Delete(session, owner.ItemPath(row.Id.ToString("D")));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = database.Lan();
        Assert.Equal(quote.UpdatedAt, (await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quote.Id)).UpdatedAt);
    }
}
