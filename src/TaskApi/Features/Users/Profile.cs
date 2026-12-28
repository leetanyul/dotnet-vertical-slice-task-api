using System.Security.Claims;

namespace TaskApi.Features.Users;

public sealed record ProfileCommand(string DisplayName);
public sealed record ProfileView(Guid Id, string DisplayName);

public sealed class ProfileValidator : AbstractValidator<ProfileCommand>
{
    public ProfileValidator() => RuleFor(c => c.DisplayName).NotEmpty().MaximumLength(60).Must(ValidationExtensions.IsDatabaseText);
}

internal static class Profile
{
    public static void MapProfile(this RouteGroupBuilder api)
    {
        api.MapGet("/users/me", GetAsync).WithTags("Users").Produces<ProfileView>();
        api.MapPut("/users/me", SaveAsync).WithTags("Users").Validate<ProfileCommand>().Produces<ProfileView>();
    }

    private static async Task<ProfileView> GetAsync(ClaimsPrincipal actor, TaskDb db, CancellationToken ct)
    {
        var subject = actor.FindFirst("sub")!.Value;
        return await db.Users.Where(u => u.Subject == subject).Select(u => new ProfileView(u.Id, u.DisplayName))
            .SingleOrDefaultAsync(ct) ?? throw ApiError.Missing();
    }

    private static async Task<ProfileView> SaveAsync(ProfileCommand command, ClaimsPrincipal actor, TaskDb db, CancellationToken ct)
    {
        var subject = actor.FindFirst("sub")!.Value;
        var user = await db.Users.SingleOrDefaultAsync(u => u.Subject == subject, ct);
        if (user is null)
        {
            user = new User { Subject = subject, DisplayName = command.DisplayName.Trim() };
            db.Users.Add(user);
        }
        else user.DisplayName = command.DisplayName.Trim();
        await db.SaveChangesAsync(ct);
        return new ProfileView(user.Id, user.DisplayName);
    }
}
