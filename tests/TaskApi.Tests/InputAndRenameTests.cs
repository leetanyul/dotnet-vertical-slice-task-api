using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskApi.Data;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Integration")]
public class InputAndRenameTests(StackFixture stack)
{
    [Theory]
    [InlineData("title", "POST", "tasks")]
    [InlineData("displayName", "PUT", "profile")]
    [InlineData("name", "POST", "organizations")]
    [InlineData("name", "PUT", "organization")]
    [InlineData("name", "POST", "projects")]
    [InlineData("name", "PUT", "project")]
    [InlineData("search", "GET", "search")]
    public async Task NullCharacterIsAFieldError(string field, string method, string resource)
    {
        var organization = $"/organizations/{DemoSeed.Key(3, 1)}";
        var project = $"{organization}/projects/{DemoSeed.Key(4, 1)}";
        var path = resource switch
        {
            "tasks" => project + "/tasks",
            "profile" => "/users/me",
            "organizations" => "/organizations",
            "organization" => organization,
            "projects" => organization + "/projects",
            "project" => project,
            _ => project + "/tasks?search=invalid%00value"
        };
        var body = method == "GET" ? null : new Dictionary<string, string> { [field] = "invalid\0value" };
        var error = await stack.CallAsync("alice", method, path, 400, body);
        Assert.Equal("validation_failed", error.GetProperty("code").GetString());
        Assert.Equal(field, Assert.Single(error.GetProperty("fields").EnumerateArray()).GetString());
        Assert.DoesNotContain("invalid", error.GetRawText());
    }

    [Fact]
    public async Task RenamesAreIdempotentAndRollbackOnConflict()
    {
        var created = await stack.CallAsync("alice", "POST", "/organizations", 201, new { name = "Original" });
        var organizationId = created.GetProperty("id").GetGuid();
        var organization = $"/organizations/{organizationId}";
        var child = await stack.CallAsync("alice", "POST", organization + "/projects", 201, new { name = "Original" });
        var projectId = child.GetProperty("id").GetGuid();
        var project = $"{organization}/projects/{projectId}";
        await stack.CallAsync("alice", "POST", organization + "/projects", 201, new { name = "Taken" });
        await stack.CallAsync("alice", "PUT", $"{organization}/members/{DemoSeed.Key(2, 4)}", 204, new { role = "Viewer" });
        await using var services = stack.Host.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<TaskDb>();

        async Task<(DateTime Organization, DateTime Project, int Changes)> SnapshotAsync() => (
            await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.UpdatedAt).SingleAsync(),
            await db.Projects.Where(p => p.Id == projectId).Select(p => p.UpdatedAt).SingleAsync(),
            await db.AuditEvents.CountAsync(a => a.OrganizationId == organizationId && a.Action.EndsWith(".renamed")));

        var start = await SnapshotAsync();
        foreach (var target in new[] { organization, project })
        {
            await stack.CallAsync("alice", "PUT", target, 204, new { name = "Original" });
            await stack.CallAsync("alice", "PUT", target, 204, new { name = "  Original " });
        }
        Assert.Equal(start, await SnapshotAsync());
        await stack.CallAsync("dave", "PUT", organization, 403, new { name = "Original" });
        await stack.CallAsync("dave", "PUT", project, 404, new { name = "Original" });
        foreach (var target in new[] { organization, project })
        {
            await stack.CallAsync("alice", "PUT", target, 204, new { name = " Changed " });
            Assert.Equal("Changed", (await stack.CallAsync("alice", "GET", target)).GetProperty("name").GetString());
        }
        var changed = await SnapshotAsync();
        Assert.True(changed.Organization > start.Organization && changed.Project > start.Project);
        Assert.Equal(2, changed.Changes);
        foreach (var target in new[] { organization, project })
            await stack.CallAsync("alice", "PUT", target, 204, new { name = "Changed" });
        var conflict = await stack.CallAsync("alice", "PUT", project, 409, new { name = " Taken " });
        Assert.Equal("already_exists", conflict.GetProperty("code").GetString());
        Assert.Equal("Changed", (await stack.CallAsync("alice", "GET", project)).GetProperty("name").GetString());
        Assert.Equal(changed, await SnapshotAsync());
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.TargetId == projectId && a.Action == "project.renamed"));
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.TargetId == organizationId && a.Action == "organization.renamed"));
    }
}
