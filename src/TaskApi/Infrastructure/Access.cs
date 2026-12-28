using System.Data;
using System.Diagnostics;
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
        // 관리자를 제외하면 조직과 프로젝트 양쪽에서 Member여야 업무를 변경할 수 있다.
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

internal sealed class ScopeFilter(TaskDb db, RequestScope scope, IAuthorizationService authorization, ApmTracing tracing) : IEndpointFilter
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

        // 조회 중 권한과 데이터가 서로 다른 시점을 가리키지 않도록 같은 스냅샷에서 읽는다.
        await using var transaction = await db.Database.BeginTransactionAsync(
            read ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, ct);
        if (!read)
        {
            var start = Stopwatch.GetTimestamp();
            if (projectId is { } project)
            {
                // 조직 자격 회수와 충돌하도록 조직을 먼저 잠근다. 서로 다른 프로젝트 쓰기는 이 잠금을 공유한다.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM organizations WHERE id = {organizationId} AND NOT is_deleted FOR SHARE", ct);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM projects WHERE organization_id = {organizationId} AND id = {project} AND NOT is_archived FOR UPDATE", ct);
            }
            else
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM organizations WHERE id = {organizationId} AND NOT is_deleted FOR UPDATE", ct);
            }
            tracing.RecordLock(Stopwatch.GetElapsedTime(start), projectId.HasValue ? "project" : "organization");
        }

        // 잠금을 기다리는 동안 회수가 커밋됐을 수 있으므로 잠금 쿼리와 분리해 최신 자격을 읽는다.
        var actor = await db.Memberships
            .Where(m => m.OrganizationId == organizationId && m.User.Subject == subject && !m.Organization.IsDeleted)
            .Select(m => new Access(m.UserId, m.Role,
                db.ProjectMembers.Where(g => g.OrganizationId == organizationId && g.ProjectId == projectId && g.UserId == m.UserId)
                    .Select(g => (Role?)g.Role).FirstOrDefault(), projectId.HasValue))
            .SingleOrDefaultAsync(ct) ?? throw ApiError.Missing();

        // 볼 수 없는 대상은 404로 숨긴다. 볼 수 있어도 요청한 작업이 허용되지 않으면 403을 반환한다.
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
