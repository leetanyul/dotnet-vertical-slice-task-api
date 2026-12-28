using System.Text.Json.Serialization;

namespace TaskApi.Features.Tasks;

public sealed record CreateTaskCommand(string Title);
public sealed record AssignTaskCommand([property: JsonRequired] Guid? AssigneeId, int Version);
public sealed record ChangeStateCommand(WorkState? State, int Version);
public sealed record TaskChange(Guid Id, int Version);

public sealed class CreateTaskValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskValidator() => RuleFor(c => c.Title).NotEmpty().MaximumLength(160);
}

public sealed class AssignTaskValidator : AbstractValidator<AssignTaskCommand>
{
    public AssignTaskValidator()
    {
        RuleFor(c => c.AssigneeId).NotEqual(Guid.Empty);
        RuleFor(c => c.Version).GreaterThan(0);
    }
}

public sealed class ChangeStateValidator : AbstractValidator<ChangeStateCommand>
{
    public ChangeStateValidator()
    {
        RuleFor(c => c.State).NotNull().IsInEnum();
        RuleFor(c => c.Version).GreaterThan(0);
    }
}

internal static class TaskCommands
{
    public static void MapTaskCommands(this RouteGroupBuilder project)
    {
        project.MapPost("/tasks", CreateAsync).Needs(Permission.Write).WithTags("Tasks")
            .Validate<CreateTaskCommand>().Produces<TaskChange>(201);
        project.MapPut("/tasks/{taskId:guid}/assignee", AssignAsync).Needs(Permission.Write).WithTags("Tasks")
            .Validate<AssignTaskCommand>();
        project.MapPut("/tasks/{taskId:guid}/state", ChangeAsync).Needs(Permission.Write).WithTags("Tasks")
            .Validate<ChangeStateCommand>();
    }

    private static async Task<IResult> CreateAsync(CreateTaskCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var item = new WorkItem { OrganizationId = scope.OrganizationId, ProjectId = scope.ProjectId!.Value, Title = command.Title.Trim() };
        db.WorkItems.Add(item);
        db.AuditEvents.Add(scope.Audit("task.created", item.Id, newValue: item.State));
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/organizations/{scope.OrganizationId}/projects/{scope.ProjectId}/tasks/{item.Id}",
            new TaskChange(item.Id, item.Version));
    }

    private static async Task<TaskChange> AssignAsync(Guid taskId, AssignTaskCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var item = await LoadAsync(db, scope, taskId, command.Version, ct);
        if (command.AssigneeId is { } userId && !await db.ProjectMembers.AnyAsync(m => m.OrganizationId == scope.OrganizationId &&
            m.ProjectId == scope.ProjectId && m.UserId == userId, ct)) throw ApiError.Missing();
        if (item.AssigneeId != command.AssigneeId)
        {
            db.AuditEvents.Add(scope.Audit("task.assigned", taskId, item.AssigneeId, command.AssigneeId));
            item.AssigneeId = command.AssigneeId;
            item.Version++;
            await db.SaveChangesAsync(ct);
        }
        return new TaskChange(item.Id, item.Version);
    }

    private static async Task<TaskChange> ChangeAsync(Guid taskId, ChangeStateCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var item = await LoadAsync(db, scope, taskId, command.Version, ct);
        var state = command.State!.Value;
        if (item.State != state)
        {
            db.AuditEvents.Add(scope.Audit("task.state-changed", taskId, item.State, state));
            item.State = state;
            item.Version++;
            await db.SaveChangesAsync(ct);
        }
        return new TaskChange(item.Id, item.Version);
    }

    private static async Task<WorkItem> LoadAsync(TaskDb db, RequestScope scope, Guid taskId, int version, CancellationToken ct)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(t => t.OrganizationId == scope.OrganizationId &&
            t.ProjectId == scope.ProjectId && t.Id == taskId, ct) ?? throw ApiError.Missing();
        if (item.Version != version) throw new ApiError(409, "stale_version");
        return item;
    }
}
