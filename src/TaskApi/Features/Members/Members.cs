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

    private static async Task<IResult> SetAsync(Guid userId, MemberCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var role = command.Role!.Value;
        var organizationId = scope.OrganizationId;
        var member = await db.Memberships.SingleOrDefaultAsync(m => m.OrganizationId == organizationId && m.UserId == userId, ct);
        if (scope.ProjectId is { } projectId)
        {
            if (member is null) throw ApiError.Missing();
            if (role > Role.Member) throw new ApiError(400, "invalid_project_role");
            var grant = await db.ProjectMembers.SingleOrDefaultAsync(m => m.OrganizationId == organizationId &&
                m.ProjectId == projectId && m.UserId == userId, ct);
            if (grant?.Role == role) return Results.NoContent();
            db.AuditEvents.Add(scope.Audit("project.role-changed", userId, grant?.Role, role));
            if (grant is null)
                db.ProjectMembers.Add(new ProjectMember { OrganizationId = organizationId, ProjectId = projectId, UserId = userId, Role = role });
            else grant.Role = role;
        }
        else
        {
            CheckRoleChange(scope.Actor, member?.Role, role);
            if (member?.Role == role) return Results.NoContent();
            db.AuditEvents.Add(scope.Audit("organization.role-changed", userId, member?.Role, role));
            if (member is null)
            {
                if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) throw ApiError.Missing();
                db.Memberships.Add(new Membership { OrganizationId = organizationId, UserId = userId, Role = role });
            }
            else member.Role = role;
        }
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    internal static void CheckRoleChange(Access actor, Role? previous, Role? next)
    {
        if (!actor.IsManager || previous == Role.Owner || next == Role.Owner ||
            (actor.OrganizationRole != Role.Owner && (previous == Role.Admin || next == Role.Admin)))
            throw ApiError.Denied();
    }

    private static async Task<IResult> RemoveAsync(Guid userId, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var organizationId = scope.OrganizationId;
        if (scope.ProjectId is { } projectId)
        {
            var grant = await db.ProjectMembers.SingleOrDefaultAsync(m => m.OrganizationId == organizationId &&
                m.ProjectId == projectId && m.UserId == userId, ct) ?? throw ApiError.Missing();
            db.ProjectMembers.Remove(grant);
            db.AuditEvents.Add(scope.Audit("project.member-removed", userId, grant.Role));
        }
        else
        {
            var member = await db.Memberships.SingleOrDefaultAsync(m => m.OrganizationId == organizationId &&
                m.UserId == userId, ct) ?? throw ApiError.Missing();
            CheckRoleChange(scope.Actor, member.Role, null);
            db.Memberships.Remove(member);
            db.AuditEvents.Add(scope.Audit("organization.member-removed", userId, member.Role));
        }

        // 보관 프로젝트까지 포함해 기존 배정과 이력을 한 번에 갱신한 뒤 외래 키를 해제한다.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH released AS (
              UPDATE work_items SET assignee_id = NULL, version = version + 1, updated_at = now()
              WHERE organization_id = {organizationId} AND assignee_id = {userId}
                AND ({scope.ProjectId}::uuid IS NULL OR project_id = {scope.ProjectId}::uuid)
              RETURNING id, project_id
            )
            INSERT INTO audit_events (id, organization_id, project_id, actor_id, target_id, action, old_value, created_at, updated_at)
            SELECT gen_random_uuid(), {organizationId}, project_id, {scope.Actor.UserId}, id,
              'task.assigned', {userId.ToString()}, now(), now() FROM released
            """, ct);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
