namespace TaskApi.Features.Tasks;

internal sealed class TaskWriter(TaskDb db, RequestScope scope)
{
    public async Task<TaskChange> CreateAsync(CreateTaskCommand command, CancellationToken ct)
    {
        var item = new WorkItem { OrganizationId = scope.OrganizationId, ProjectId = scope.ProjectId!.Value, Title = command.Title.Trim() };
        db.WorkItems.Add(item);
        return await SaveAsync(item, scope.Audit("task.created", item.Id, newValue: item.State), ct);
    }

    public async Task<TaskChange> AssignAsync(Guid taskId, AssignTaskCommand command, CancellationToken ct)
    {
        var item = await LoadAsync(taskId, command.Version, ct);
        // 관리자의 업무 접근권과 배정 자격은 별개다. 담당자는 명시적으로 등록된 프로젝트 구성원이어야 한다.
        if (command.AssigneeId is { } userId && !await db.ProjectMembers.AnyAsync(m => m.OrganizationId == scope.OrganizationId &&
            m.ProjectId == scope.ProjectId && m.UserId == userId, ct)) throw ApiError.Missing();
        return await SaveAsync(item, TaskRules.Assign(scope, item, command.AssigneeId), ct);
    }

    public async Task<TaskChange> ChangeStateAsync(Guid taskId, ChangeStateCommand command, CancellationToken ct)
    {
        var item = await LoadAsync(taskId, command.Version, ct);
        return await SaveAsync(item, TaskRules.ChangeState(scope, item, command.State!.Value), ct);
    }

    private async Task<WorkItem> LoadAsync(Guid taskId, int version, CancellationToken ct)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(t => t.OrganizationId == scope.OrganizationId &&
            t.ProjectId == scope.ProjectId && t.Id == taskId, ct) ?? throw ApiError.Missing();
        // 같은 값의 재요청도 구버전이면 충돌이므로 변경 여부를 판단하기 전에 검사한다.
        TaskRules.RequireVersion(item, version);
        return item;
    }

    private async Task<TaskChange> SaveAsync(WorkItem item, AuditEvent? change, CancellationToken ct)
    {
        if (change is not null)
        {
            db.AuditEvents.Add(change);
            await db.SaveChangesAsync(ct);
        }
        return new TaskChange(item.Id, item.Version);
    }
}
