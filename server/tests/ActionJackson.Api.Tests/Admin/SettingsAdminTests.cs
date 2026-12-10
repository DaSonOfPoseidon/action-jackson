using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Core.Validation;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The labor rate of each site, as the admin settings page reads and saves it. A test that changes it puts it back, and the
// classes of the collection run one after the other.
[Collection(CatalogCollection.Name)]
public class SettingsAdminTests(SharedAdminHost shared) : CatalogTestBase(shared)
{
    private static string Path(string site) => $"/api/admin/{site}/settings";

    private static Site Parse(string site) => site == "lan" ? Site.Lan : Site.Car;

    private async Task Reset(string site, string json = """{"laborRate": 50}""")
    {
        await using var core = database.Core();
        var parsed = Parse(site);
        await core.Settings.Where(s => s.Site == parsed).ExecuteUpdateAsync(set => set.SetProperty(s => s.Data, json));
    }

    private async Task<(string Data, DateTimeOffset UpdatedAt)> Stored(string site)
    {
        await using var core = database.Core();
        var parsed = Parse(site);
        var row = await core.Settings.AsNoTracking().SingleAsync(s => s.Site == parsed);
        return (row.Data, row.UpdatedAt);
    }

    private static JsonObject Body(decimal? rate, DateTimeOffset version) => new()
    {
        ["laborRate"] = rate,
        ["expectedUpdatedAt"] = Version(version),
    };

    private static async Task<JsonElement> Read(AdminSession session, string site)
    {
        using var response = await session.Get(Path(site));
        return await Ok(response);
    }

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task The_settings_say_the_rate_and_the_version_of_each_site(string site)
    {
        var session = await SignedIn();

        var view = await Read(session, site);

        Assert.Equal(site, view.GetProperty("site").GetString());
        Assert.Equal(50m, view.GetProperty("laborRate").GetDecimal());
        Assert.Equal((await Stored(site)).UpdatedAt, view.GetProperty("updatedAt").GetDateTimeOffset());
    }

    [DbTheory]
    [InlineData("main")]
    [InlineData("LAN")]
    [InlineData("dev")]
    [InlineData("lan%20")]
    public async Task A_site_that_is_not_lan_or_car_is_a_404_for_the_read_and_the_save(string site)
    {
        var session = await SignedIn();

        using var read = await session.Get(Path(site));
        using var save = await session.Send(HttpMethod.Put, Path(site), Body(60m, DateTimeOffset.UtcNow), true);

        await FormsHost.AssertProblem(read, HttpStatusCode.NotFound);
        await FormsHost.AssertProblem(save, HttpStatusCode.NotFound);
    }

    [DbFact]
    public async Task Signed_out_the_settings_are_a_401()
    {
        using var response = await host.NewSession().Get(Path("lan"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [DbFact]
    public async Task A_save_without_the_antiforgery_token_is_refused_and_writes_nothing()
    {
        var session = await SignedIn();
        var before = await Read(session, "lan");

        using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(61m, before.GetProperty("updatedAt").GetDateTimeOffset()), withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(50m, (await Read(session, "lan")).GetProperty("laborRate").GetDecimal());
    }

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task An_admin_saves_a_rate_and_the_version_moves(string site)
    {
        var session = await SignedIn();
        var before = await Read(session, site);
        var version = before.GetProperty("updatedAt").GetDateTimeOffset();
        try
        {
            using var response = await session.Send(HttpMethod.Put, Path(site), Body(47.33m, version), true);

            var view = await Ok(response);
            Assert.Equal(47.33m, view.GetProperty("laborRate").GetDecimal());
            Assert.True(view.GetProperty("updatedAt").GetDateTimeOffset() > version);
            Assert.Equal(47.33m, LaborRate.FromSettings((await Stored(site)).Data));
        }
        finally
        {
            await Reset(site);
        }
    }

    [DbFact]
    public async Task A_save_keeps_every_other_key_of_the_row()
    {
        var session = await SignedIn();
        await Reset("lan", """{"laborRate": 50, "future": {"a": [1, 2]}, "name": "x"}""");
        try
        {
            var version = (await Read(session, "lan")).GetProperty("updatedAt").GetDateTimeOffset();

            using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(55m, version), true);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = JsonDocument.Parse((await Stored("lan")).Data).RootElement;
            Assert.Equal(55m, data.GetProperty("laborRate").GetDecimal());
            Assert.Equal("x", data.GetProperty("name").GetString());
            Assert.Equal(2, data.GetProperty("future").GetProperty("a")[1].GetInt32());
        }
        finally
        {
            await Reset("lan");
        }
    }

    [DbFact]
    public async Task A_save_writes_one_audit_row_with_the_old_and_the_new_rate()
    {
        var session = await SignedIn();
        var version = (await Read(session, "car")).GetProperty("updatedAt").GetDateTimeOffset();
        await using var before = database.Core();
        var rowsBefore = await before.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car);
        try
        {
            using var response = await session.Send(HttpMethod.Put, Path("car"), Body(52.5m, version), true);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            await using var core = database.Core();
            var rows = await core.AuditLog.Where(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car).OrderBy(row => row.Id).ToListAsync();
            Assert.Equal(rowsBefore + 1, rows.Count);
            var row = rows[^1];
            Assert.Equal(AuditActions.SettingsEntity, row.EntityType);
            Assert.Equal(AuditActions.LaborRateId, row.EntityId);
            Assert.Equal(session.Client, row.Ip);
            var data = JsonDocument.Parse(row.Data).RootElement;
            Assert.Equal(50m, data.GetProperty("fromLaborRate").GetDecimal());
            Assert.Equal(52.5m, data.GetProperty("toLaborRate").GetDecimal());
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task A_rate_equal_to_the_stored_one_is_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        var before = await Stored("lan");
        await using var core = database.Core();
        var rowsBefore = await core.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Lan);

        using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(50.00m, before.UpdatedAt), true);

        var view = await Ok(response);
        Assert.Equal(50m, view.GetProperty("laborRate").GetDecimal());
        Assert.Equal(before.UpdatedAt, view.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(before, await Stored("lan"));
        Assert.Equal(rowsBefore, await core.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Lan));
    }

    [DbFact]
    public async Task A_save_from_an_old_version_is_a_409_and_changes_nothing()
    {
        var session = await SignedIn();
        var version = (await Read(session, "lan")).GetProperty("updatedAt").GetDateTimeOffset();
        try
        {
            using var first = await session.Send(HttpMethod.Put, Path("lan"), Body(51m, version), true);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using var second = await session.Send(HttpMethod.Put, Path("lan"), Body(52m, version), true);

            var detail = await DetailOf(second, HttpStatusCode.Conflict);
            Assert.Contains("reload", detail, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(51m, LaborRate.FromSettings((await Stored("lan")).Data));
        }
        finally
        {
            await Reset("lan");
        }
    }

    [DbFact]
    public async Task Two_saves_from_one_version_leave_one_winner_and_a_409()
    {
        var session = await SignedIn();
        var other = await SignedIn();
        var version = (await Read(session, "lan")).GetProperty("updatedAt").GetDateTimeOffset();
        try
        {
            var calls = await Task.WhenAll(
                session.Send(HttpMethod.Put, Path("lan"), Body(61m, version), true),
                other.Send(HttpMethod.Put, Path("lan"), Body(62m, version), true));

            Assert.Equal(
                [HttpStatusCode.OK, HttpStatusCode.Conflict],
                calls.Select(call => call.StatusCode).Order().ToArray());
            var stored = LaborRate.FromSettings((await Stored("lan")).Data);
            Assert.Contains(stored, new decimal?[] { 61m, 62m });
        }
        finally
        {
            await Reset("lan");
        }
    }

    [DbTheory]
    [InlineData("0.01")]
    [InlineData("9999.99")]
    [InlineData("1")]
    public async Task The_edges_of_the_range_are_saved(string text)
    {
        var session = await SignedIn();
        var version = (await Read(session, "lan")).GetProperty("updatedAt").GetDateTimeOffset();
        var rate = decimal.Parse(text, CultureInfo.InvariantCulture);
        try
        {
            using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(rate, version), true);

            Assert.Equal(rate, (await Ok(response)).GetProperty("laborRate").GetDecimal());
        }
        finally
        {
            await Reset("lan");
        }
    }

    [DbTheory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("10000")]
    [InlineData("47.333")]
    public async Task A_rate_outside_the_range_is_a_400_on_the_field_and_nothing_is_written(string text)
    {
        var session = await SignedIn();
        var before = await Stored("lan");

        using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(decimal.Parse(text, CultureInfo.InvariantCulture), before.UpdatedAt), true);

        Assert.Single(await ErrorsOf(response, "laborRate"));
        Assert.Equal(before, await Stored("lan"));
    }

    [DbFact]
    public async Task A_body_with_nothing_in_it_names_both_fields()
    {
        var session = await SignedIn();

        using var response = await session.Send(HttpMethod.Put, Path("lan"), new JsonObject(), true);

        Assert.Equal(["laborRate", "expectedUpdatedAt"], await ErrorKeys(response));
    }

    [DbFact]
    public async Task A_rate_sent_as_text_is_a_400()
    {
        var session = await SignedIn();
        var before = await Stored("lan");

        using var response = await session.Send(
            HttpMethod.Put,
            Path("lan"),
            new JsonObject { ["laborRate"] = "60", ["expectedUpdatedAt"] = Version(before.UpdatedAt) },
            true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await Stored("lan"));
    }

    [DbFact]
    public async Task A_stored_rate_that_is_not_usable_reads_as_none_and_a_save_repairs_it()
    {
        var session = await SignedIn();
        await Reset("lan", """{"laborRate": "abc"}""");
        try
        {
            var broken = await Read(session, "lan");
            Assert.Equal(JsonValueKind.Null, broken.GetProperty("laborRate").ValueKind);

            using var response = await session.Send(HttpMethod.Put, Path("lan"), Body(50m, broken.GetProperty("updatedAt").GetDateTimeOffset()), true);

            Assert.Equal(50m, (await Ok(response)).GetProperty("laborRate").GetDecimal());
        }
        finally
        {
            await Reset("lan");
        }
    }

    [DbFact]
    public async Task The_quote_builder_uses_the_rate_at_once()
    {
        var session = await SignedIn();
        var version = (await Read(session, "lan")).GetProperty("updatedAt").GetDateTimeOffset();
        try
        {
            using var save = await session.Send(HttpMethod.Put, Path("lan"), Body(64.25m, version), true);
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);

            using var builder = await session.Get("/api/admin/lan/quotes/builder");

            Assert.Equal(64.25m, (await Ok(builder)).GetProperty("laborRate").GetDecimal());
        }
        finally
        {
            await Reset("lan");
        }
    }

    private static JsonObject CarBody(decimal rate, DateTimeOffset version, JsonObject? times) => new()
    {
        ["laborRate"] = rate,
        ["expectedUpdatedAt"] = Version(version),
        ["installMinutes"] = times,
    };

    private async Task<DateTimeOffset> CarVersion(AdminSession session) =>
        (await Read(session, "car")).GetProperty("updatedAt").GetDateTimeOffset();

    private static readonly string[] ContractServices = ["car-audio", "remote-start", "security", "lighting"];

    [DbFact]
    public async Task The_car_settings_list_every_service_time_in_contract_order_and_the_lan_ones_have_none()
    {
        var session = await SignedIn();
        await Reset("car", """{"laborRate": 50, "installMinutes": {"security": 45, "lighting": 100, "remote-start": "x", "gone": 15}}""");
        try
        {
            var car = await Read(session, "car");
            var times = car.GetProperty("installMinutes");

            Assert.Equal(ContractServices, times.EnumerateObject().Select(member => member.Name));
            Assert.Equal([120, 120, 45, 120], times.EnumerateObject().Select(member => member.Value.GetInt32()));
            Assert.False((await Read(session, "lan")).TryGetProperty("installMinutes", out _));
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task A_save_writes_the_times_it_changes_keeps_the_others_and_audits_the_services()
    {
        var session = await SignedIn();
        await Reset("car", """{"laborRate": 50, "keep": 1, "installMinutes": {"security": 45, "gone": 15}}""");
        await using var before = database.Core();
        var rowsBefore = await before.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car);
        try
        {
            var version = await CarVersion(session);

            using var response = await session.Send(
                HttpMethod.Put,
                Path("car"),
                CarBody(50m, version, new JsonObject { ["car-audio"] = 90, ["security"] = 45, ["lighting"] = 0 }),
                true);

            var view = await Ok(response);
            Assert.True(view.GetProperty("updatedAt").GetDateTimeOffset() > version);
            Assert.Equal([90, 120, 45, 0], view.GetProperty("installMinutes").EnumerateObject().Select(member => member.Value.GetInt32()));
            var data = JsonDocument.Parse((await Stored("car")).Data).RootElement;
            Assert.Equal(50m, data.GetProperty("laborRate").GetDecimal());
            Assert.Equal(1, data.GetProperty("keep").GetInt32());
            var stored = data.GetProperty("installMinutes");
            Assert.Equal(90, stored.GetProperty("car-audio").GetInt32());
            Assert.Equal(45, stored.GetProperty("security").GetInt32());
            Assert.Equal(0, stored.GetProperty("lighting").GetInt32());
            Assert.Equal(15, stored.GetProperty("gone").GetInt32());
            Assert.False(stored.TryGetProperty("remote-start", out _));

            await using var core = database.Core();
            var rows = await core.AuditLog.Where(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car).OrderBy(row => row.Id).ToListAsync();
            Assert.Equal(rowsBefore + 1, rows.Count);
            var audit = JsonDocument.Parse(rows[^1].Data).RootElement;
            Assert.Equal(["car-audio", "lighting"], audit.GetProperty("installMinutesChanged").EnumerateArray().Select(item => item.GetString()));
            Assert.Equal(50m, audit.GetProperty("toLaborRate").GetDecimal());
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task A_save_with_no_times_leaves_the_stored_times_alone()
    {
        var session = await SignedIn();
        await Reset("car", """{"laborRate": 50, "installMinutes": {"security": 45}}""");
        try
        {
            var version = await CarVersion(session);

            using var response = await session.Send(HttpMethod.Put, Path("car"), CarBody(61m, version, null), true);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = JsonDocument.Parse((await Stored("car")).Data).RootElement;
            Assert.Equal(61m, data.GetProperty("laborRate").GetDecimal());
            Assert.Equal(45, data.GetProperty("installMinutes").GetProperty("security").GetInt32());
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task A_time_alone_changing_is_a_write_with_the_rate_unchanged_in_the_audit()
    {
        var session = await SignedIn();
        try
        {
            var version = await CarVersion(session);

            using var response = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, version, new JsonObject { ["lighting"] = 15 }), true);

            var view = await Ok(response);
            Assert.True(view.GetProperty("updatedAt").GetDateTimeOffset() > version);
            Assert.Equal(15, view.GetProperty("installMinutes").GetProperty("lighting").GetInt32());
            await using var core = database.Core();
            var last = await core.AuditLog.Where(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car).OrderByDescending(row => row.Id).FirstAsync();
            var audit = JsonDocument.Parse(last.Data).RootElement;
            Assert.Equal(audit.GetProperty("fromLaborRate").GetDecimal(), audit.GetProperty("toLaborRate").GetDecimal());
            Assert.Equal("lighting", Assert.Single(audit.GetProperty("installMinutesChanged").EnumerateArray()).GetString());
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task The_same_rate_and_the_same_times_are_a_200_with_no_write_and_no_audit_row()
    {
        var session = await SignedIn();
        await Reset("car", """{"laborRate": 50, "installMinutes": {"security": 45}}""");
        try
        {
            var before = await Stored("car");
            await using var core = database.Core();
            var rowsBefore = await core.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car);

            // security is as stored, and car-audio is the default it already has: nothing changes.
            using var response = await session.Send(
                HttpMethod.Put,
                Path("car"),
                CarBody(50m, before.UpdatedAt, new JsonObject { ["security"] = 45, ["car-audio"] = 120 }),
                true);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(before, await Stored("car"));
            Assert.Equal(rowsBefore, await core.AuditLog.CountAsync(row => row.Action == AuditActions.SettingsUpdate && row.Site == Site.Car));
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbFact]
    public async Task A_stored_times_value_that_is_not_an_object_is_replaced_by_a_save()
    {
        var session = await SignedIn();
        await Reset("car", """{"laborRate": 50, "installMinutes": 7}""");
        try
        {
            var version = await CarVersion(session);

            using var response = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, version, new JsonObject { ["security"] = 30 }), true);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = JsonDocument.Parse((await Stored("car")).Data).RootElement;
            Assert.Equal(30, data.GetProperty("installMinutes").GetProperty("security").GetInt32());
        }
        finally
        {
            await Reset("car");
        }
    }

    [DbTheory]
    [InlineData("-15")]
    [InlineData("7")]
    [InlineData("100")]
    [InlineData("495")]
    [InlineData("90.5")]
    public async Task A_time_that_is_not_whole_steps_in_range_is_a_400_on_its_service_and_nothing_is_written(string minutes)
    {
        var session = await SignedIn();
        var before = await Stored("car");
        var times = JsonNode.Parse($$"""{"security": {{minutes}}, "lighting": 30}""")!.AsObject();

        using var response = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, before.UpdatedAt, times), true);

        Assert.Equal(["installMinutes.security"], await ErrorKeys(response));
        Assert.Equal(before, await Stored("car"));
    }

    [DbFact]
    public async Task An_unknown_service_or_a_time_sent_as_text_is_a_400_and_lan_takes_no_times()
    {
        var session = await SignedIn();
        var car = await Stored("car");
        var lan = await Stored("lan");

        using var unknown = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, car.UpdatedAt, new JsonObject { ["boats"] = 60 }), true);
        using var text = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, car.UpdatedAt, new JsonObject { ["security"] = "60" }), true);
        using var onLan = await session.Send(HttpMethod.Put, Path("lan"), CarBody(50m, lan.UpdatedAt, new JsonObject()), true);

        Assert.Equal(["installMinutes"], await ErrorKeys(unknown));
        Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);
        Assert.Equal(["installMinutes"], await ErrorKeys(onLan));
        Assert.Equal(car, await Stored("car"));
        Assert.Equal(lan, await Stored("lan"));
    }

    [DbFact]
    public async Task A_times_save_from_an_old_version_is_a_409_and_changes_nothing()
    {
        var session = await SignedIn();
        try
        {
            var version = await CarVersion(session);
            using var first = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, version, new JsonObject { ["security"] = 30 }), true);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using var second = await session.Send(HttpMethod.Put, Path("car"), CarBody(50m, version, new JsonObject { ["security"] = 60 }), true);

            await DetailOf(second, HttpStatusCode.Conflict);
            var data = JsonDocument.Parse((await Stored("car")).Data).RootElement;
            Assert.Equal(30, data.GetProperty("installMinutes").GetProperty("security").GetInt32());
        }
        finally
        {
            await Reset("car");
        }
    }
}
