using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Identity;

namespace ActionJackson.Api.Admin;

// Identity has a minimum length and no maximum. The login endpoint reads at most MaxLength characters, so a
// longer password would be one nobody could sign in with. The create-admin command shares this check.
public sealed class MaxLengthPasswordValidator : IPasswordValidator<AppUser>
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    public Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password) =>
        Task.FromResult(password is { Length: > MaxLength }
            ? IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordTooLong",
                Description = $"Passwords must be at most {MaxLength} characters.",
            })
            : IdentityResult.Success);
}
