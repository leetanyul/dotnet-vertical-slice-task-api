namespace TaskApi.Features.Projects;

public sealed record ProjectCommand(string Name);
public sealed record ProjectView(Guid Id, string Name);

public sealed class ProjectValidator : AbstractValidator<ProjectCommand>
{
    public ProjectValidator() => RuleFor(c => c.Name).NotEmpty().MaximumLength(100).Must(ValidationExtensions.IsDatabaseText);
}

internal static class Projects
{
    public static void MapProjects(this RouteGroupBuilder organization, RouteGroupBuilder project)
    {
        organization.MapGet("/projects", ListAsync).WithTags("Projects").Needs(Permission.Read);
        organization.MapPost("/projects", CreateAsync).WithTags("Projects").Needs(Permission.Manage)
            .Validate<ProjectCommand>().Produces<ProjectView>(201);
        project.MapGet("", GetAsync).WithTags("Projects").Needs(Permission.Read);
        project.MapPut("", RenameAsync).WithTags("Projects").Needs(Permission.Manage).Validate<ProjectCommand>().Produces(204);
        project.MapDelete("", ArchiveAsync).WithTags("Projects").Needs(Permission.Manage).Produces(204);
    }

    private static Task<List<ProjectView>> ListAsync(RequestScope scope, TaskDb db, CancellationToken ct) =>
        db.Projects.Where(p => p.OrganizationId == scope.OrganizationId && !p.IsArchived &&
            (scope.Actor.IsManager || db.ProjectMembers.Any(m => m.OrganizationId == scope.OrganizationId &&
                m.ProjectId == p.Id && m.UserId == scope.Actor.UserId)))
            .OrderBy(p => p.Name).Select(p => new ProjectView(p.Id, p.Name)).ToListAsync(ct);

    private static async Task<IResult> CreateAsync(ProjectCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var project = new Project { OrganizationId = scope.OrganizationId, Name = command.Name.Trim() };
        db.Projects.Add(project);
        db.AuditEvents.Add(scope.Audit("project.created", project.Id));
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/organizations/{scope.OrganizationId}/projects/{project.Id}", new ProjectView(project.Id, project.Name));
    }

    private static Task<ProjectView> GetAsync(RequestScope scope, TaskDb db, CancellationToken ct) =>
        db.Projects.Where(p => p.OrganizationId == scope.OrganizationId && p.Id == scope.ProjectId)
            .Select(p => new ProjectView(p.Id, p.Name)).SingleAsync(ct);

    private static async Task<IResult> RenameAsync(ProjectCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var project = await db.Projects.SingleAsync(p => p.OrganizationId == scope.OrganizationId && p.Id == scope.ProjectId, ct);
        if (!project.Rename(command.Name)) return Results.NoContent();
        db.AuditEvents.Add(scope.Audit("project.renamed", project.Id));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ArchiveAsync(RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var project = await db.Projects.SingleAsync(p => p.OrganizationId == scope.OrganizationId && p.Id == scope.ProjectId, ct);
        project.IsArchived = true;
        db.AuditEvents.Add(scope.Audit("project.archived", project.Id));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
