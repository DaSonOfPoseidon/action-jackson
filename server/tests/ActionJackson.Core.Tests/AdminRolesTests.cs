namespace ActionJackson.Core.Tests;

public class AdminRolesTests
{
    [Fact]
    public void The_two_roles_have_fixed_lowercase_names()
    {
        Assert.Equal("admin", AdminRoles.Admin);
        Assert.Equal("superadmin", AdminRoles.SuperAdmin);
    }

    [Fact]
    public void All_lists_each_role_once()
    {
        Assert.Equal(["admin", "superadmin"], AdminRoles.All.Order());
    }
}
