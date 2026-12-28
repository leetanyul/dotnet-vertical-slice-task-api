using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskApi.Data;
using TaskApi.Features.Members;
using TaskApi.Features.Tasks;
using TaskApi.Infrastructure;

namespace TaskApi.Tests;

public class RulesTests
{
    private static RequestScope Scope(bool project = true, Role actor = Role.Owner) => new()
    {
        OrganizationId = Guid.NewGuid(),
        ProjectId = project ? Guid.NewGuid() : null,
        Actor = new Access(Guid.NewGuid(), actor, null, project)
    };

    private static WorkItem Item(RequestScope scope) => new()
    {
        Title = "Sample",
        OrganizationId = scope.OrganizationId,
        ProjectId = scope.ProjectId!.Value
    };

    [Theory]
    [InlineData(WorkState.Todo, WorkState.InProgress)]
    [InlineData(WorkState.InProgress, WorkState.Done)]
    [InlineData(WorkState.Done, WorkState.Todo)]
    public void StateChangeOnlyAuditsTransitions(WorkState previous, WorkState next)
    {
        var scope = Scope();
        var item = Item(scope);
        item.State = previous;
        var change = TaskRules.ChangeState(scope, item, next)!;
        Assert.Equal((previous.ToString(), next.ToString()), (change.OldValue, change.NewValue));
        Assert.Equal((scope.OrganizationId, scope.ProjectId, item.Id, scope.Actor.UserId),
            (change.OrganizationId, change.ProjectId, change.TargetId, change.ActorId));
        Assert.Equal("task.state-changed", change.Action);
        Assert.Null(TaskRules.ChangeState(scope, item, next));
        Assert.Equal((next, 2), (item.State, item.Version));
        Assert.Equal("stale_version", Assert.Throws<ApiError>(() => TaskRules.RequireVersion(item, 1)).Code);
        TaskRules.RequireVersion(item, 2);
    }

    [Fact]
    public void AssignmentAndReleaseAuditOnlyActualChanges()
    {
        var scope = Scope();
        var item = Item(scope);
        var userId = Guid.NewGuid();
        Assert.Null(TaskRules.Assign(scope, item, null));
        var assigned = TaskRules.Assign(scope, item, userId)!;
        Assert.Equal("task.assigned", assigned.Action);
        Assert.Null(assigned.OldValue);
        Assert.Equal(userId.ToString(), assigned.NewValue);
        Assert.Null(TaskRules.Assign(scope, item, userId));
        var release = TaskRules.Assign(scope, item, null)!;
        Assert.Null(release.NewValue);
        Assert.Equal(userId.ToString(), release.OldValue);
        Assert.Null(TaskRules.Assign(scope, item, null));
        Assert.Null(item.AssigneeId);
        Assert.Equal(3, item.Version);
    }

    [Theory]
    [InlineData(true, "project")]
    [InlineData(false, "organization")]
    public void RoleChangesAndRevocationRespectScope(bool project, string target)
    {
        var scope = Scope(project);
        var userId = Guid.NewGuid();
        Assert.Null(MemberRules.Change(scope, userId, Role.Member, Role.Member));
        var grant = MemberRules.Change(scope, userId, Role.Viewer, Role.Member)!;
        Assert.Equal(target + ".role-changed", grant.Action);
        Assert.Equal("Member", grant.NewValue);
        var revoked = MemberRules.Change(scope, userId, Role.Member, null)!;
        Assert.Equal(target + ".member-removed", revoked.Action);
        Assert.Equal(scope.ProjectId, revoked.ProjectId);
        Assert.Equal(userId, revoked.TargetId);
        Assert.Null(revoked.NewValue);
        Assert.Equal(403, Assert.Throws<ApiError>(() =>
            MemberRules.Change(Scope(project, Role.Member), userId, Role.Viewer, Role.Viewer)).Status);
    }

    [Fact]
    public void CannotAssignManagerRoleToProject() =>
        Assert.Equal("invalid_project_role", Assert.Throws<ApiError>(() =>
            MemberRules.Change(Scope(), Guid.NewGuid(), null, Role.Admin)).Code);

    [Fact]
    public void InactiveResourcesCannotBeRenamed()
    {
        var organization = new Organization { Name = "Old" };
        var project = new Project { Name = "Old", OrganizationId = organization.Id };
        Assert.False(organization.Rename(" Old "));
        Assert.False(project.Rename("Old "));
        Assert.True(organization.Rename(" New"));
        Assert.True(project.Rename(" New "));
        organization.IsDeleted = true;
        project.IsArchived = true;
        Assert.False(organization.Rename("Updated"));
        Assert.False(project.Rename("Updated"));
        Assert.Equal(("New", "New"), (organization.Name, project.Name));
    }

    [Theory]
    [InlineData("23505", 409, "already_exists")]
    [InlineData("23503", 409, "resource_in_use")]
    [InlineData("23514", 400, "invalid_request")]
    [InlineData("22021", 400, "invalid_request")]
    [InlineData("08006", 503, "dependency_unavailable")]
    [InlineData("57014", 503, "dependency_unavailable")]
    [InlineData("42P01", 500, "internal_error")]
    [InlineData("XX000", 500, "internal_error")]
    public void ClassifiesPostgresBySqlState(string state, int status, string code) =>
        Assert.Equal((status, code), ApiError.Classify(new DbUpdateException("hidden",
            new PostgresException("hidden", "ERROR", "ERROR", state))));

    [Fact]
    public void DriverFaultIsNotAutomaticallyAnOutage()
    {
        Assert.Equal((500, "internal_error"), ApiError.Classify(new NpgsqlException("hidden")));
        Assert.Equal((503, "dependency_unavailable"), ApiError.Classify(new NpgsqlException("hidden", new TimeoutException())));
        Assert.Equal((409, "stale_version"), ApiError.Classify(new DbUpdateConcurrencyException()));
    }
}
