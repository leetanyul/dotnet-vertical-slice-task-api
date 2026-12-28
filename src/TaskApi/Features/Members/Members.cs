namespace TaskApi.Features.Members;

public sealed record MemberCommand(Role? Role);
public sealed record MemberView(Guid UserId, string DisplayName, Role Role);

public sealed class MemberValidator : AbstractValidator<MemberCommand>
{
    public MemberValidator() => RuleFor(c => c.Role).NotNull().IsInEnum().NotEqual(Role.Owner);
}

internal static class Members
{
    public static void MapMembers(this RouteGroupBuilder organization, RouteGroupBuilder project)
    {
        organization.MapGet("/members", ListAsync).WithTags("Members").Needs(Permission.Manage);
        project.MapGet("/members", ListAsync).WithTags("Members").Needs(Permission.Read);
        foreach (var group in new[] { organization, project })
        {
            group.MapPut("/members/{userId:guid}", SetAsync).WithTags("Members")
                .Needs(Permission.Manage).Validate<MemberCommand>().Produces(204);
            group.MapDelete("/members/{userId:guid}", RemoveAsync).WithTags("Members")
                .Needs(Permission.Manage).Produces(204);
        }
    }

    private static Task<List<MemberView>> ListAsync(RequestScope scope, TaskDb db, CancellationToken ct) =>
        scope.ProjectId is null
        ? db.Memberships.Where(m => m.OrganizationId == scope.OrganizationId).OrderBy(m => m.UserId)
            .Select(m => new MemberView(m.UserId, m.User.DisplayName, m.Role)).ToListAsync(ct)
        : db.ProjectMembers.Where(m => m.OrganizationId == scope.OrganizationId && m.ProjectId == scope.ProjectId)
            .OrderBy(m => m.UserId).Select(m => new MemberView(m.UserId, m.Membership.User.DisplayName, m.Role)).ToListAsync(ct);

    private static async Task<IResult> SetAsync(Guid userId, MemberCommand command, MemberWriter writer, CancellationToken ct)
    {
        await writer.SetAsync(userId, command.Role!.Value, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveAsync(Guid userId, MemberWriter writer, CancellationToken ct)
    {
        await writer.RemoveAsync(userId, ct);
        return Results.NoContent();
    }
}
