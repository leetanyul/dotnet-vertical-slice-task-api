using System.Data;
using Microsoft.AspNetCore.Authorization;

namespace TaskApi.Infrastructure;

public enum Permission { Read, Write, Manage, DeleteOrganization }

public sealed record Access(Guid UserId, Role OrganizationRole, Role? ProjectRole, bool IsProject)
{
    public bool IsManager => OrganizationRole >= Role.Admin;
    public bool Allows(Permission permission) => permission switch
    {
        Permission.DeleteOrganization => OrganizationRole == Role.Owner,
        Permission.Manage => IsManager,
        Permission.Write => IsManager || (OrganizationRole == Role.Member && (!IsProject || ProjectRole == Role.Member)),
        Permission.Read => IsManager || !IsProject || ProjectRole.HasValue,
        _ => false
    };
}

public sealed record RequiredAccess(Permission Permission) : IAuthorizationRequirement;

public sealed class AccessHandler : AuthorizationHandler<RequiredAccess, Access>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RequiredAccess requirement, Access resource)
    {
        if (resource.Allows(requirement.Permission)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

public sealed class RequestScope
{
    public Access Actor { get; internal set; } = null!;
    public Guid OrganizationId { get; internal set; }
    public Guid? ProjectId { get; internal set; }

    public AuditEvent Audit(string action, Guid targetId, object? oldValue = null, object? newValue = null) =>
        new()
        {
            ActorId = Actor.UserId,
            OrganizationId = OrganizationId,
            ProjectId = ProjectId,
            Action = action,
            TargetId = targetId,
            OldValue = oldValue?.ToString(),
            NewValue = newValue?.ToString()
        };
}

public sealed class ScopeFilter(TaskDb db, RequestScope scope, IAuthorizationService authorization) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var ct = http.RequestAborted;
        var permission = http.GetEndpoint()?.Metadata.GetMetadata<RequiredAccess>() ?? throw ApiError.Denied();
        var organizationId = Guid.Parse((string)http.Request.RouteValues["organizationId"]!);
        var projectId = Guid.TryParse(http.Request.RouteValues["projectId"] as string, out var id) ? id : (Guid?)null;
        var subject = http.User.FindFirst("sub")!.Value;
        var read = HttpMethods.IsGet(http.Request.Method);

        // 읽기는 같은 스냅샷을 사용한다. 변경은 조직 행을 먼저 잠가 권한 회수와 직렬화한다.
        await using var transaction = await db.Database.BeginTransactionAsync(
            read ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, ct);
        if (!read)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM organizations WHERE id = {organizationId} AND NOT is_deleted FOR UPDATE", ct);

        var actor = await db.Memberships
            .Where(m => m.OrganizationId == organizationId && m.User.Subject == subject && !m.Organization.IsDeleted)
            .Select(m => new Access(m.UserId, m.Role,
                db.ProjectMembers.Where(g => g.OrganizationId == organizationId && g.ProjectId == projectId && g.UserId == m.UserId)
                    .Select(g => (Role?)g.Role).FirstOrDefault(), projectId.HasValue))
            .SingleOrDefaultAsync(ct) ?? throw ApiError.Missing();

        if (!actor.Allows(Permission.Read) || (projectId.HasValue && !await db.Projects.AnyAsync(
                p => p.OrganizationId == organizationId && p.Id == projectId && !p.IsArchived, ct)))
            throw ApiError.Missing();
        if (!(await authorization.AuthorizeAsync(http.User, actor, permission)).Succeeded) throw ApiError.Denied();

        scope.Actor = actor;
        scope.OrganizationId = organizationId;
        scope.ProjectId = projectId;
        var response = await next(context);
        await transaction.CommitAsync(ct);
        return response;
    }
}

public static class ScopeExtensions
{
    public static RouteHandlerBuilder Needs(this RouteHandlerBuilder route, Permission permission) =>
        route.WithMetadata(new RequiredAccess(permission));
}
