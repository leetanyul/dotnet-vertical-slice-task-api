namespace TaskApi.Features.Tasks;

internal static class TaskRules
{
    internal static void RequireVersion(WorkItem item, int version)
    {
        if (item.Version != version) throw new ApiError(409, "stale_version");
    }

    internal static AuditEvent? ChangeState(RequestScope scope, WorkItem item, WorkState state)
    {
        if (item.State == state) return null;
        var change = scope.Audit("task.state-changed", item.Id, item.State, state);
        item.State = state;
        item.Version++;
        return change;
    }

    internal static AuditEvent? Assign(RequestScope scope, WorkItem item, Guid? assignee)
    {
        if (item.AssigneeId == assignee) return null;
        var change = scope.Audit("task.assigned", item.Id, item.AssigneeId, assignee);
        item.AssigneeId = assignee;
        item.Version++;
        return change;
    }
}
