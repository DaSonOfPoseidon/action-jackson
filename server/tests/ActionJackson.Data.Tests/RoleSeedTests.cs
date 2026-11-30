using ActionJackson.Core;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

// Its own class, so its own database: it deletes and re-seeds roles.
public class RoleSeedTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [DbFact]
    public async Task The_two_admin_roles_exist_with_normalized_names_and_seeding_again_adds_nothing()
    {
        await database.MigrateAndSeedAsync();
        await database.MigrateAndSeedAsync();

        await using var core = database.Core();
        var roles = await core.Roles.OrderBy(role => role.Name).ToListAsync();

        Assert.Equal(AdminRoles.All.Order(), roles.Select(role => role.Name));
        Assert.All(roles, role => Assert.Equal(role.Name!.ToUpperInvariant(), role.NormalizedName));
    }

    [DbFact]
    public async Task A_missing_role_is_put_back_and_an_existing_one_keeps_its_id()
    {
        Guid adminId;
        await using (var core = database.Core())
        {
            adminId = (await core.Roles.SingleAsync(role => role.Name == AdminRoles.Admin)).Id;
            var superadmin = await core.Roles.SingleAsync(role => role.Name == AdminRoles.SuperAdmin);
            core.Roles.Remove(superadmin);
            await core.SaveChangesAsync();
        }

        await database.MigrateAndSeedAsync();

        await using var read = database.Core();
        Assert.Equal(2, await read.Roles.CountAsync());
        Assert.Equal(adminId, (await read.Roles.SingleAsync(role => role.Name == AdminRoles.Admin)).Id);
    }
}
