using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Api.Tests.Admin;

// The settings and catalog test classes share one SharedAdminHost, as one xunit collection (a host is a whole application, and
// Api.Tests builds one per class). The classes of a collection run one after the other, and the tests of a class too, so a test
// that changes a seeded price or the labor rate is alone, and puts it back. A test that is not about a seeded row makes an item
// of its own (a code of its own) and never reads another test's.
[CollectionDefinition(Name)]
public sealed class CatalogCollection : ICollectionFixture<SharedAdminHost>
{
    public const string Name = "catalog-admin";
}

public abstract class CatalogTestBase(SharedAdminHost shared)
{
    internal TestDatabase database => shared.Database;

    internal AdminHost host => shared.Host!;

    // A code of its own: capitals and digits, 13 characters, which no seeded code is.
    internal static string Code() => $"T{Guid.NewGuid():N}"[..13].ToUpperInvariant();

    internal async Task<AdminSession> SignedIn(params string[] roles)
    {
        var user = await host.CreateUserAsync(null, AdminHost.Password, roles);
        var session = host.NewSession();
        using var response = await session.SignIn(user.Email!);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return session;
    }

    internal Task<AdminSession> SignedInSuper() => SignedIn(AdminRoles.SuperAdmin);

    internal BusinessDbContext Open(Site site) => site == Site.Lan ? database.Lan() : database.Car();

    internal static string CatalogPath(string site) => $"/api/admin/{site}/catalog";

    internal static string ItemPath(string site, Guid id) => $"/api/admin/{site}/catalog/{id}";

    internal static string Version(DateTimeOffset at) => at.ToString("O");

    internal sealed record Seeded(Guid Id, string Code, DateTimeOffset UpdatedAt);

    // An item made straight in the database (never through the API), active unless told otherwise.
    internal async Task<Seeded> SeedItem(
        Site site,
        string? code = null,
        decimal price = 10m,
        bool active = true,
        CatalogUnitType unitType = CatalogUnitType.PerUnit,
        string category = "Zz Test",
        string? name = null)
    {
        code ??= Code();
        await using var db = Open(site);
        var item = new CatalogItem
        {
            Code = code,
            Name = name ?? $"Item {code}",
            Description = "",
            Category = category,
            UnitType = unitType,
            UnitLabel = "each",
            Price = price,
            IsActive = active,
            CreatedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
        };
        db.CatalogItems.Add(item);
        await db.SaveChangesAsync();
        return new Seeded(item.Id, code, item.UpdatedAt);
    }

    internal async Task SeedPart(Site site, Guid parent, Guid component, decimal quantity = 1m)
    {
        await using var db = Open(site);
        db.CatalogItemComponents.Add(new CatalogItemComponent { ParentId = parent, ComponentId = component, Quantity = quantity });
        await db.SaveChangesAsync();
    }

    internal async Task<Guid> IdOf(Site site, string code)
    {
        await using var db = Open(site);
        return await db.CatalogItems.Where(item => item.Code == code).Select(item => item.Id).SingleAsync();
    }

    internal async Task<CatalogItem> Stored(Site site, Guid id)
    {
        await using var db = Open(site);
        return await db.CatalogItems.AsNoTracking().SingleAsync(item => item.Id == id);
    }

    internal async Task<List<(Guid Component, decimal Quantity)>> StoredParts(Site site, Guid parent)
    {
        await using var db = Open(site);
        var rows = await db.CatalogItemComponents.AsNoTracking().Where(part => part.ParentId == parent).ToListAsync();
        return [.. rows.OrderBy(part => part.ComponentId).Select(part => (part.ComponentId, part.Quantity))];
    }

    internal async Task<List<AuditLogEntry>> AuditFor(string action, string entityId)
    {
        await using var core = database.Core();
        return await core.AuditLog.Where(row => row.Action == action && row.EntityId == entityId).OrderBy(row => row.Id).ToListAsync();
    }

    internal static JsonElement Data(AuditLogEntry row) => JsonDocument.Parse(row.Data).RootElement;

    // ---- the calls ----

    internal static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        Assert.Equal(status, response.StatusCode);
        return await AdminSession.Json(response);
    }

    internal static async Task<string> DetailOf(HttpResponseMessage response, HttpStatusCode status)
    {
        var problem = await FormsHost.AssertProblem(response, status);
        return problem.GetProperty("detail").GetString()!;
    }

    internal static async Task<string[]> ErrorsOf(HttpResponseMessage response, string key)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        return [.. body.GetProperty("errors").GetProperty(key).EnumerateArray().Select(message => message.GetString()!)];
    }

    internal static async Task<string[]> ErrorKeys(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await AdminSession.Json(response);
        return [.. body.GetProperty("errors").EnumerateObject().Select(property => property.Name)];
    }

    internal static async Task<JsonElement> GetDetail(AdminSession session, string site, Guid id)
    {
        using var response = await session.Get(ItemPath(site, id));
        return await Ok(response);
    }

    internal static async Task<JsonElement> GetList(AdminSession session, string site, string query = "")
    {
        using var response = await session.Get($"{CatalogPath(site)}{query}");
        return await Ok(response);
    }

    internal static JsonElement ItemOf(JsonElement list, string code) =>
        list.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("code").GetString() == code);

    internal static Task<HttpResponseMessage> Create(AdminSession session, string site, JsonNode? body) =>
        session.Send(HttpMethod.Post, CatalogPath(site), body, true);

    internal static Task<HttpResponseMessage> Put(AdminSession session, string site, Guid id, JsonNode? body) =>
        session.Send(HttpMethod.Put, ItemPath(site, id), body, true);

    internal static Task<HttpResponseMessage> SetActive(AdminSession session, string site, Guid id, bool isActive, DateTimeOffset version) =>
        session.Send(
            HttpMethod.Patch,
            $"{ItemPath(site, id)}/active",
            new JsonObject { ["isActive"] = isActive, ["expectedUpdatedAt"] = Version(version) },
            true);

    internal static Task<HttpResponseMessage> PutParts(AdminSession session, string site, Guid id, DateTimeOffset version, params (Guid Item, decimal Quantity)[] parts) =>
        session.Send(HttpMethod.Put, $"{ItemPath(site, id)}/components", PartsBody(version, parts), true);

    internal static JsonObject PartsBody(DateTimeOffset version, params (Guid Item, decimal Quantity)[] parts) => new()
    {
        ["components"] = new JsonArray([.. parts.Select(part => (JsonNode)new JsonObject
        {
            ["componentId"] = part.Item.ToString(),
            ["quantity"] = part.Quantity,
        })]),
        ["expectedUpdatedAt"] = Version(version),
    };

    internal static Task<HttpResponseMessage> Delete(AdminSession session, string site, Guid id, DateTimeOffset version, bool withToken = true) =>
        session.Send(HttpMethod.Delete, ItemPath(site, id), new JsonObject { ["expectedUpdatedAt"] = Version(version) }, withToken);

    // ---- the bodies ----

    internal static JsonObject NewItem(string code, decimal price = 12.5m, string unitType = "PerUnit") => new()
    {
        ["code"] = code,
        ["name"] = $"Item {code}",
        ["description"] = "A test item",
        ["category"] = "Zz Test",
        ["unitType"] = unitType,
        ["unitLabel"] = "each",
        ["price"] = price,
        ["materialCost"] = null,
        ["costUnitType"] = null,
        ["laborHours"] = null,
        ["purchaseUrl"] = null,
        ["sortOrder"] = 0,
    };

    // The edit form as the page sends it: every editable field as the detail has it, with the detail's version.
    internal static JsonObject EditOf(JsonElement detail)
    {
        var body = new JsonObject();
        foreach (var name in new[]
        {
            "name", "description", "category", "unitType", "unitLabel", "price", "thresholdAmount", "materialCost", "costUnitType",
            "laborHours", "purchaseUrl", "sortOrder",
        })
        {
            body[name] = JsonNode.Parse(detail.GetProperty(name).GetRawText());
        }

        body["expectedUpdatedAt"] = detail.GetProperty("updatedAt").GetString();
        return body;
    }

    internal static DateTimeOffset VersionOf(JsonElement detail) => detail.GetProperty("updatedAt").GetDateTimeOffset();
}
