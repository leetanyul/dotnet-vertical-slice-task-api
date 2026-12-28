namespace TaskApi.Features.Tasks;

public sealed record TaskQuery(string? Search = null, WorkState? State = null, Guid? AssigneeId = null,
    string Sort = "newest", int Page = 1, int PageSize = 25);

public sealed class TaskQueryValidator : AbstractValidator<TaskQuery>
{
    public TaskQueryValidator()
    {
        RuleFor(q => q.Search).MaximumLength(80).Must(ValidationExtensions.IsDatabaseText);
        RuleFor(q => q.State).IsInEnum();
        RuleFor(q => q.AssigneeId).NotEqual(Guid.Empty);
        RuleFor(q => q.Sort).Must(s => s is "newest" or "oldest" or "title");
        RuleFor(q => q.Page).InclusiveBetween(1, 10000);
        RuleFor(q => q.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed record TaskView(Guid Id, string Title, WorkState State, Guid? AssigneeId, string? AssigneeName,
    int Version, DateTime CreatedAt, DateTime UpdatedAt);
public sealed record TaskPage(List<TaskView> Items, int Page, int PageSize, bool HasMore);
public sealed record StateCount(WorkState State, int Count);

internal static class TaskQueries
{
    public static void MapTaskQueries(this RouteGroupBuilder project)
    {
        project.MapGet("/tasks", ListAsync).Needs(Permission.Read).WithTags("Tasks").Validate<TaskQuery>().TraceSlice("Tasks.List");
        project.MapGet("/tasks/{taskId:guid}", GetAsync).Needs(Permission.Read).WithTags("Tasks").TraceSlice("Tasks.Get");
        project.MapGet("/statistics", StatisticsAsync).Needs(Permission.Read).WithTags("Tasks").TraceSlice("Tasks.Statistics");
    }

    private static IQueryable<WorkItem> InProject(TaskDb db, RequestScope scope) =>
        db.WorkItems.AsNoTracking().Where(t => t.OrganizationId == scope.OrganizationId && t.ProjectId == scope.ProjectId);

    private static IQueryable<TaskView> ProjectView(IQueryable<WorkItem> tasks) =>
        tasks.Select(t => new TaskView(t.Id, t.Title, t.State, t.AssigneeId,
            t.Assignee == null ? null : t.Assignee.Membership.User.DisplayName, t.Version, t.CreatedAt, t.UpdatedAt));

    internal static IQueryable<TaskView> PageQuery(TaskDb db, RequestScope scope, TaskQuery query)
    {
        var tasks = InProject(db, scope);
        if (query.State is { } state) tasks = tasks.Where(t => t.State == state);
        if (query.AssigneeId is { } userId) tasks = tasks.Where(t => t.AssigneeId == userId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            tasks = tasks.Where(t => t.Title.ToLower().Contains(term));
        }
        var sorted = query.Sort switch
        {
            "title" => tasks.OrderBy(t => t.Title).ThenBy(t => t.Id),
            "oldest" => tasks.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id),
            _ => tasks.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
        };
        // 전체 건수를 따로 세지 않고 다음 페이지가 있는지 확인하려고 한 건 더 읽는다.
        return ProjectView(sorted.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize + 1));
    }

    private static async Task<TaskPage> ListAsync([AsParameters] TaskQuery query, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var items = await PageQuery(db, scope, query).ToListAsync(ct);
        var more = items.Count > query.PageSize;
        if (more) items.RemoveAt(query.PageSize);
        return new TaskPage(items, query.Page, query.PageSize, more);
    }

    private static async Task<TaskView> GetAsync(Guid taskId, RequestScope scope, TaskDb db, CancellationToken ct) =>
        await ProjectView(InProject(db, scope).Where(t => t.Id == taskId)).SingleOrDefaultAsync(ct) ?? throw ApiError.Missing();

    private static Task<List<StateCount>> StatisticsAsync(RequestScope scope, TaskDb db, CancellationToken ct) =>
        InProject(db, scope).GroupBy(t => t.State).OrderBy(g => g.Key)
            .Select(g => new StateCount(g.Key, g.Count())).ToListAsync(ct);
}
