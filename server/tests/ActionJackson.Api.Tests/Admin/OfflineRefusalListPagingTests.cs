using System.Net;
using System.Text.Json;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;

namespace ActionJackson.Api.Tests.Admin;

// The refusal list's cursor, on a database of its own so that the list holds exactly the rows a test made.
public class OfflineRefusalListPagingTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static async Task Add(TestDatabase database, Site site, DateTimeOffset receivedAt, string id)
    {
        await using BusinessDbContext db = site == Site.Car ? database.Car() : database.Lan();
        db.OfflineRefusals.Add(new OfflineRefusal
        {
            Id = Guid.Parse($"00000000-0000-7000-8000-{id}"),
            Kind = "consultation",
            ReceivedAt = receivedAt,
            Status = 400,
            Title = "Bad Request",
        });
        await db.SaveChangesAsync();
    }

    private static string Label(JsonElement item) => $"{item.GetProperty("site").GetString()}/{item.GetProperty("id").GetGuid().ToString("N")[^4..]}";

    [DbFact]
    public async Task The_cursor_pages_through_both_sites_without_a_gap_or_a_repeat_even_for_equal_times()
    {
        await using var owned = await OwnDatabase.Create();
        var own = owned.Database;
        using var host = new AdminHost(own);
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using (var signIn = await session.SignIn(user.Email!))
        {
            Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        }

        // Newest received first; at one time the sites in name order (car, lan), and ids high to low. Two pairs share a time: one within
        // a site, one across the two sites. The ids differ in their last digits only, and some start with a letter, so a collation
        // that is not bytewise would put them in another order.
        await Add(own, Site.Lan, Base.AddMinutes(7), "00000000000a");
        await Add(own, Site.Car, Base.AddMinutes(6), "000000000002");
        await Add(own, Site.Lan, Base.AddMinutes(5), "000000000003");
        await Add(own, Site.Lan, Base.AddMinutes(5), "0000000000b4");
        await Add(own, Site.Car, Base.AddMinutes(5), "000000000003");
        await Add(own, Site.Car, Base.AddMinutes(2).AddTicks(10), "000000000006");
        await Add(own, Site.Lan, Base.AddMinutes(2), "000000000007");
        string[] expected = ["lan/000a", "car/0002", "car/0003", "lan/00b4", "lan/0003", "car/0006", "lan/0007"];

        async Task<JsonElement> Page(string query)
        {
            using var response = await session.Get($"/api/admin/offline-refusals?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await AdminSession.Json(response);
        }

        var all = await Page("limit=100");
        Assert.Equal(expected, all.GetProperty("items").EnumerateArray().Select(Label));

        foreach (var size in new[] { 1, 2, 3, 6 })
        {
            var seen = new List<string>();
            string? next = null;
            var pages = 0;
            do
            {
                var page = await Page($"limit={size}" + (next is null ? "" : $"&before={next}"));
                var items = page.GetProperty("items").EnumerateArray().ToList();
                Assert.InRange(items.Count, 1, size);
                seen.AddRange(items.Select(Label));
                next = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                Assert.True(++pages <= 10, "the cursor never ends");
            }
            while (next is not null);

            Assert.Equal(expected, seen);
        }

        var carFirst = await Page("site=car&limit=2");
        var carRest = await Page($"site=car&limit=2&before={carFirst.GetProperty("next").GetString()}");
        Assert.Equal(["car/0002", "car/0003"], carFirst.GetProperty("items").EnumerateArray().Select(Label));
        Assert.Equal(["car/0006"], carRest.GetProperty("items").EnumerateArray().Select(Label));
        Assert.Equal(JsonValueKind.Null, carRest.GetProperty("next").ValueKind);
    }

    [DbFact]
    public async Task A_full_last_page_has_no_next_cursor_and_an_empty_list_is_empty()
    {
        await using var owned = await OwnDatabase.Create();
        var own = owned.Database;
        using var host = new AdminHost(own);
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using (var signIn = await session.SignIn(user.Email!))
        {
            Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        }

        using (var empty = await session.Get("/api/admin/offline-refusals"))
        {
            var none = await AdminSession.Json(empty);
            Assert.Equal(0, none.GetProperty("items").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, none.GetProperty("next").ValueKind);
        }

        await Add(own, Site.Lan, Base.AddMinutes(1), "000000000001");
        await Add(own, Site.Car, Base.AddMinutes(2), "000000000002");
        using var response = await session.Get("/api/admin/offline-refusals?limit=2");
        var page = await AdminSession.Json(response);

        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }
}
