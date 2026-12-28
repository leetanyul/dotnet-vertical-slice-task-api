using System.Text.Json.Serialization;

namespace TaskApi.Features.Tasks;

public sealed record CreateTaskCommand(string Title);
public sealed record AssignTaskCommand([property: JsonRequired] Guid? AssigneeId, int Version);
public sealed record ChangeStateCommand(WorkState? State, int Version);
public sealed record TaskChange(Guid Id, int Version);

public sealed class CreateTaskValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskValidator() => RuleFor(c => c.Title).NotEmpty().MaximumLength(160).Must(ValidationExtensions.IsDatabaseText);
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
            .Validate<CreateTaskCommand>().TraceSlice("Tasks.Create").Produces<TaskChange>(201);
        project.MapPut("/tasks/{taskId:guid}/assignee", AssignAsync).Needs(Permission.Write).WithTags("Tasks")
            .Validate<AssignTaskCommand>().TraceSlice("Tasks.Assign");
        project.MapPut("/tasks/{taskId:guid}/state", ChangeAsync).Needs(Permission.Write).WithTags("Tasks")
            .Validate<ChangeStateCommand>().TraceSlice("Tasks.ChangeState");
    }

    private static async Task<IResult> CreateAsync(CreateTaskCommand command, RequestScope scope, TaskWriter writer, CancellationToken ct)
    {
        var change = await writer.CreateAsync(command, ct);
        return Results.Created($"/api/v1/organizations/{scope.OrganizationId}/projects/{scope.ProjectId}/tasks/{change.Id}", change);
    }

    private static Task<TaskChange> AssignAsync(Guid taskId, AssignTaskCommand command, TaskWriter writer, CancellationToken ct) =>
        writer.AssignAsync(taskId, command, ct);

    private static Task<TaskChange> ChangeAsync(Guid taskId, ChangeStateCommand command, TaskWriter writer, CancellationToken ct) =>
        writer.ChangeStateAsync(taskId, command, ct);
}
