using System.Security.Claims;

namespace TaskApi.Features.Organizations;

public sealed record OrganizationCommand(string Name);
public sealed record OrganizationView(Guid Id, string Name, Role Role);

public sealed class OrganizationValidator : AbstractValidator<OrganizationCommand>
{
    public OrganizationValidator() => RuleFor(c => c.Name).NotEmpty().MaximumLength(100).Must(ValidationExtensions.IsDatabaseText);
}

internal static class Organizations
{
    public static void MapOrganizations(this RouteGroupBuilder api, RouteGroupBuilder organization)
    {
        api.MapGet("/organizations", ListAsync).WithTags("Organizations");
        api.MapPost("/organizations", CreateAsync).WithTags("Organizations").Validate<OrganizationCommand>()
            .Produces<OrganizationView>(201);
        organization.MapGet("", GetAsync).WithTags("Organizations").Needs(Permission.Read);
        organization.MapPut("", RenameAsync).WithTags("Organizations").Needs(Permission.Manage)
            .Validate<OrganizationCommand>().Produces(204);
        organization.MapDelete("", DeleteAsync).WithTags("Organizations").Needs(Permission.DeleteOrganization).Produces(204);
    }

    private static async Task<List<OrganizationView>> ListAsync(ClaimsPrincipal actor, TaskDb db, CancellationToken ct)
    {
        var subject = actor.FindFirst("sub")!.Value;
        return await db.Memberships.Where(m => m.User.Subject == subject && !m.Organization.IsDeleted)
            .OrderBy(m => m.Organization.Name).ThenBy(m => m.OrganizationId)
            .Select(m => new OrganizationView(m.OrganizationId, m.Organization.Name, m.Role)).ToListAsync(ct);
    }

    private static async Task<IResult> CreateAsync(OrganizationCommand command, ClaimsPrincipal actor, TaskDb db, CancellationToken ct)
    {
        var subject = actor.FindFirst("sub")!.Value;
        var userId = await db.Users.Where(u => u.Subject == subject).Select(u => (Guid?)u.Id)
            .SingleOrDefaultAsync(ct) ?? throw new ApiError(409, "profile_required");
        var organization = new Organization { Name = command.Name.Trim() };
        db.Organizations.Add(organization);
        db.Memberships.Add(new Membership { OrganizationId = organization.Id, UserId = userId, Role = Role.Owner });
        db.AuditEvents.Add(new AuditEvent
        {
            OrganizationId = organization.Id,
            ActorId = userId,
            TargetId = organization.Id,
            Action = "organization.created"
        });
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/organizations/{organization.Id}", new OrganizationView(organization.Id, organization.Name, Role.Owner));
    }

    private static async Task<OrganizationView> GetAsync(RequestScope scope, TaskDb db, CancellationToken ct) =>
        await db.Organizations.Where(o => o.Id == scope.OrganizationId)
            .Select(o => new OrganizationView(o.Id, o.Name, scope.Actor.OrganizationRole)).SingleAsync(ct);

    private static async Task<IResult> RenameAsync(OrganizationCommand command, RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var organization = await db.Organizations.SingleAsync(o => o.Id == scope.OrganizationId, ct);
        if (!organization.Rename(command.Name)) return Results.NoContent();
        db.AuditEvents.Add(scope.Audit("organization.renamed", organization.Id));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(RequestScope scope, TaskDb db, CancellationToken ct)
    {
        var organization = await db.Organizations.SingleAsync(o => o.Id == scope.OrganizationId, ct);
        organization.IsDeleted = true;
        db.AuditEvents.Add(scope.Audit("organization.deleted", organization.Id));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
