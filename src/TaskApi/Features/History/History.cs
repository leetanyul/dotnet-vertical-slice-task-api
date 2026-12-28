namespace TaskApi.Features.History;

public sealed record EventView(Guid Id, Guid ActorId, Guid TargetId, Guid? ProjectId,
    string Action, string? OldValue, string? NewValue, DateTime CreatedAt);

internal static class History
{
    public static void MapHistory(this RouteGroupBuilder organization, RouteGroupBuilder project)
    {
        organization.MapGet("/audit-events", AuditAsync).WithTags("History").Needs(Permission.Manage);
        project.MapGet("/tasks/{taskId:guid}/history", HistoryAsync).WithTags("History").Needs(Permission.Read);
    }

    private static Task<List<EventView>> AuditAsync(RequestScope scope, TaskDb db, CancellationToken ct, int page = 1) =>
        PageAsync(db.AuditEvents.Where(e => e.OrganizationId == scope.OrganizationId), page, ct);

    private static async Task<List<EventView>> HistoryAsync(Guid taskId, RequestScope scope, TaskDb db, CancellationToken ct, int page = 1)
    {
        // 이력이 없는 업무에는 빈 목록을, 이 프로젝트에 없는 업무에는 404를 반환한다.
        if (!await db.WorkItems.AnyAsync(t => t.OrganizationId == scope.OrganizationId && t.ProjectId == scope.ProjectId && t.Id == taskId, ct))
            throw ApiError.Missing();
        return await PageAsync(db.AuditEvents.Where(e => e.OrganizationId == scope.OrganizationId &&
            e.ProjectId == scope.ProjectId && e.TargetId == taskId && e.Action.StartsWith("task.")), page, ct);
    }

    private static Task<List<EventView>> PageAsync(IQueryable<AuditEvent> query, int page, CancellationToken ct)
    {
        if (page is < 1 or > 10000) throw new ApiError(400, "invalid_page");
        return query.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Skip((page - 1) * 50).Take(50)
            .Select(e => new EventView(e.Id, e.ActorId, e.TargetId, e.ProjectId, e.Action, e.OldValue, e.NewValue, e.CreatedAt))
            .ToListAsync(ct);
    }
}
