using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TaskApi.Data;
using TaskApi.Infrastructure;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Integration")]
public class ApiTests(StackFixture stack)
{
    private static readonly string _north = $"/organizations/{DemoSeed.Key(3, 1)}";
    private static readonly string _south = $"/organizations/{DemoSeed.Key(3, 2)}";
    private static readonly string _atlas = $"{_north}/projects/{DemoSeed.Key(4, 1)}";
    private static readonly string _delta = $"{_south}/projects/{DemoSeed.Key(4, 2)}";
    private static readonly Guid _carol = DemoSeed.Key(2, 3);
    private static Guid Id(JsonElement value) => value.GetProperty("id").GetGuid();

    [Fact]
    public void AllBusinessRoutesRequireAuthorizationAndScope()
    {
        var routes = stack.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        Assert.True(routes.Count >= 25);
        foreach (var route in routes)
        {
            var path = route.RoutePattern.RawText!;
            if (path is "/health/live" or "/health/ready") continue;
            Assert.StartsWith("/api/v1", path);
            Assert.Null(route.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.NotNull(route.Metadata.GetMetadata<IAuthorizeData>());
            if (path.Contains("{organizationId")) Assert.NotNull(route.Metadata.GetMetadata<RequiredAccess>());
        }
    }

    [Fact]
    public async Task PublicDocsUseCodeAndPkce()
    {
        var document = await stack.Client.GetStringAsync("/swagger/v1/swagger.json");
        using var api = JsonDocument.Parse(document);
        foreach (var path in api.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(path.Name, @"\{(\w+)\}"))
                {
                    Assert.Contains(operation.Value.GetProperty("parameters").EnumerateArray(), p =>
                        p.GetProperty("name").GetString() == match.Groups[1].Value &&
                        p.GetProperty("in").GetString() == "path" && p.GetProperty("required").GetBoolean());
                }
            }
        }
        Assert.Contains("authorizationCode", document);
        var list = api.RootElement.GetProperty("paths").EnumerateObject().Single(p => p.Name.EndsWith("/tasks", StringComparison.Ordinal)).Value;
        var success = list.GetProperty("post").GetProperty("responses").GetProperty("201");
        Assert.True(success.GetProperty("headers").TryGetProperty("Location", out _));
        Assert.Equal(1, success.GetProperty("content").GetProperty("application/json").GetProperty("example").GetProperty("version").GetInt32());
        var invalid = list.GetProperty("post").GetProperty("responses").GetProperty("400");
        Assert.True(invalid.GetProperty("headers").TryGetProperty("X-Trace-Id", out _));
        var example = invalid.GetProperty("content").GetProperty("application/problem+json").GetProperty("example");
        Assert.Equal("title", example.GetProperty("fields")[0].GetString());
        Assert.Equal("validation_failed", example.GetProperty("code").GetString());
        var schemas = api.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.Equal(160, schemas.GetProperty("CreateTaskCommand").GetProperty("properties").GetProperty("title").GetProperty("maxLength").GetInt32());
        Assert.Equal(6, schemas.GetProperty("ProblemResponse").GetProperty("required").GetArrayLength());
        foreach (var suffix in new[] { "/state", "/assignee" })
        {
            var update = api.RootElement.GetProperty("paths").EnumerateObject().Single(p => p.Name.EndsWith(suffix, StringComparison.Ordinal));
            var conflict = update.Value.GetProperty("put").GetProperty("responses").GetProperty("409");
            Assert.Equal("stale_version", conflict.GetProperty("content").GetProperty("application/problem+json")
                .GetProperty("example").GetProperty("code").GetString());
        }
        Assert.DoesNotContain("implicitFlow", document);
        var html = await stack.Client.GetStringAsync("/swagger/index.html");
        Assert.Contains("index.js", html);
        var settings = await stack.Client.GetStringAsync("/swagger/index.js");
        Assert.Contains("\"usePkceWithAuthorizationCodeGrant\":true", settings);
        Assert.Contains("\"clientId\":\"task-swagger\"", settings);
        Assert.Equal(HttpStatusCode.OK, (await stack.Client.GetAsync("/swagger/oauth2-redirect.html")).StatusCode);
    }

    [Theory]
    [InlineData("", 401)]
    [InlineData("invalid", 401)]
    [InlineData("guest", 403)]
    public async Task RequiresAuthorizedToken(string user, int status) =>
        await stack.CallAsync(user, "GET", "/users/me", status);

    [Fact]
    public async Task ProfileIsSelfOnly()
    {
        var me = await stack.CallAsync("alice", "PUT", "/users/me", 200, new { displayName = "Alice" });
        Assert.Equal(DemoSeed.Key(2, 1), Id(me));
        await stack.CallAsync("alice", "GET", $"/users/{_carol}", 404);
        await stack.CallAsync("alice", "PUT", "/users/me", 400, new { displayName = "Alice", userId = _carol });
        await stack.CallAsync("alice", "PUT", "/users/me", 400, new { displayName = "  " });
    }

    [Theory]
    [InlineData("/tasks")]
    [InlineData("/statistics")]
    [InlineData("/members")]
    [InlineData("")]
    public async Task OtherOrganizationAndGuessedProjectAreHidden(string suffix)
    {
        await stack.CallAsync("alice", "GET", _delta + suffix, 404);
        await stack.CallAsync("eve", "GET", _atlas + suffix, 404);
        await stack.CallAsync("alice", "GET", _north + "/projects/" + DemoSeed.Key(4, 2) + suffix, 404);
        await stack.CallAsync("carol", "GET", _north + "/projects/" + DemoSeed.Key(4, 3) + suffix, 404);
    }

    [Fact]
    public async Task TenantScopeAppliesToListsUpdatesHistoryAndTotals()
    {
        var orgs = await stack.CallAsync("eve", "GET", "/organizations");
        Assert.All(orgs.EnumerateArray(), o => Assert.NotEqual(DemoSeed.Key(3, 1), Id(o)));
        var list = await stack.CallAsync("eve", "GET", _delta + "/tasks");
        var foreignId = Id(Assert.Single(list.GetProperty("items").EnumerateArray()));
        var url = _atlas + "/tasks/" + foreignId;
        await stack.CallAsync("alice", "GET", url, 404);
        await stack.CallAsync("alice", "GET", url + "/history", 404);
        await stack.CallAsync("alice", "PUT", url + "/state", 404, new { state = "Done", version = 1 });
        await stack.CallAsync("alice", "POST", _delta + "/tasks", 404, new { title = "Denied" });
        await stack.CallAsync("alice", "GET", _south + "/audit-events", 404);
        var totals = await stack.CallAsync("eve", "GET", _delta + "/statistics");
        Assert.Equal(1, totals.EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()));
        var projects = await stack.CallAsync("carol", "GET", _north + "/projects");
        Assert.Single(projects.EnumerateArray());
        var search = await stack.CallAsync("alice", "GET", _atlas + "/tasks?search=Southern");
        Assert.Empty(search.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task LeastPrivilegeAndNoEscalation()
    {
        await stack.CallAsync("dave", "GET", _atlas + "/tasks");
        await stack.CallAsync("dave", "POST", _atlas + "/tasks", 403, new { title = "Denied" });
        await stack.CallAsync("carol", "POST", _north + "/projects", 403, new { name = "Denied" });
        await stack.CallAsync("carol", "GET", _north + "/audit-events", 403);
        await stack.CallAsync("carol", "GET", _north + "/members", 403);
        await stack.CallAsync("bob", "DELETE", _north, 403);
        await stack.CallAsync("bob", "DELETE", _north + "/members/" + DemoSeed.Key(2, 1), 403);
        await stack.CallAsync("bob", "PUT", _north + "/members/" + _carol, 403, new { role = "Admin" });
        await stack.CallAsync("alice", "PUT", _north + "/members/" + _carol, 400, new { role = "Owner" });
        await stack.CallAsync("alice", "PUT", _atlas + "/members/" + DemoSeed.Key(2, 5), 404, new { role = "Member" });
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("sort=unsupported")]
    [InlineData("state=71")]
    [InlineData("page=invalid")]
    public async Task InvalidFiltersFail(string query) => await stack.CallAsync("dave", "GET", _atlas + "/tasks?" + query, 400);

    [Fact]
    public async Task SearchSortAndProjection()
    {
        var result = await stack.CallAsync("dave", "GET", _atlas +
            $"/tasks?state=InProgress&assigneeId={_carol}&pageSize=2&search=batch&sort=oldest&page=2");
        Assert.True(result.GetProperty("hasMore").GetBoolean());
        Assert.Equal("Batch 30", result.GetProperty("items")[0].GetProperty("title").GetString());
        Assert.Equal("Carol", result.GetProperty("items")[1].GetProperty("assigneeName").GetString());
        await stack.CallAsync("alice", "GET", _atlas + "/tasks?sort=title");
        await stack.CallAsync("carol", "POST", _atlas + "/tasks", 400, new { title = " " });
        await stack.CallAsync("carol", "POST", _atlas + "/tasks", 400, new { title = new string('x', 161) });
    }

    [Fact]
    public async Task RoleRevocationUsesSameTokenAndReleasesAssignments()
    {
        var org = "/organizations/" + Id(await stack.CallAsync("alice", "POST", "/organizations", 201, new { name = "Demo" }));
        var project = org + "/projects/" + Id(await stack.CallAsync("alice", "POST", org + "/projects", 201, new { name = "Work" }));
        var member = org + "/members/" + _carol;
        var grant = project + "/members/" + _carol;
        await stack.CallAsync("alice", "PUT", org, 204, new { name = "Team" });
        await stack.CallAsync("alice", "PUT", project, 204, new { name = "Tasks" });
        await stack.CallAsync("alice", "POST", org + "/projects", 409, new { name = "Tasks" });
        await stack.CallAsync("alice", "PUT", member, 204, new { role = "Member" });
        await stack.CallAsync("carol", "GET", project, 404);
        await stack.CallAsync("alice", "PUT", grant, 204, new { role = "Member" });
        var command = new { title = "Review" };
        var task = project + "/tasks/" + Id(await stack.CallAsync("carol", "POST", project + "/tasks", 201, command));
        await stack.CallAsync("carol", "PUT", task + "/assignee", 404, new { version = 1, assigneeId = DemoSeed.Key(2, 5) });
        await stack.CallAsync("carol", "PUT", task + "/assignee", 200, new { version = 1, assigneeId = _carol });
        await stack.CallAsync("carol", "PUT", task + "/state", 409, new { version = 1, state = "Done" });
        var edits = await Task.WhenAll(new[] { "Done", "InProgress" }.Select(state =>
            ChangeConcurrentlyAsync(task, state)));
        Assert.Equal(new[] { 200, 409 }, edits.Order().ToArray());
        await stack.CallAsync("alice", "PUT", grant, 204, new { role = "Viewer" });
        await stack.CallAsync("carol", "POST", project + "/tasks", 403, command);
        await stack.CallAsync("carol", "GET", task);
        await stack.CallAsync("alice", "DELETE", grant, 204);
        await stack.CallAsync("carol", "GET", task, 404);
        var released = await stack.CallAsync("alice", "GET", task);
        Assert.Equal(JsonValueKind.Null, released.GetProperty("assigneeId").ValueKind);
        Assert.Equal(4, released.GetProperty("version").GetInt32());
        var history = await stack.CallAsync("alice", "GET", task + "/history");
        Assert.Equal(4, history.GetArrayLength());
        await stack.CallAsync("alice", "PUT", grant, 204, new { role = "Member" });
        await stack.CallAsync("alice", "PUT", member, 204, new { role = "Viewer" });
        await stack.CallAsync("carol", "POST", project + "/tasks", 403, command);
        await stack.CallAsync("alice", "DELETE", member, 204);
        await stack.CallAsync("carol", "GET", org, 404);
        var audit = await stack.CallAsync("alice", "GET", org + "/audit-events");
        Assert.Contains(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "organization.member-removed");
        await stack.CallAsync("alice", "DELETE", project, 204);
        await stack.CallAsync("alice", "GET", project, 404);
        await stack.CallAsync("alice", "DELETE", org, 204);
        await stack.CallAsync("alice", "GET", org, 404);
    }

    private async Task<int> ChangeConcurrentlyAsync(string task, string state)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + task + "/state");
        request.Headers.Authorization = new("Bearer", stack.Token("carol"));
        request.Content = System.Net.Http.Json.JsonContent.Create(new { state, version = 2 });
        using var response = await stack.Client.SendAsync(request);
        return (int)response.StatusCode;
    }

    [Fact]
    public async Task DatabaseRejectsCrossOrganizationReferences()
    {
        await using var services = stack.Host.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<TaskDb>();
        db.WorkItems.Add(new WorkItem { OrganizationId = DemoSeed.Key(3, 1), ProjectId = DemoSeed.Key(4, 2), Title = "Invalid" });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Fact]
    public async Task DependencyFailureIsRedactedAndLivenessRemainsAvailable()
    {
        await using var host = new TestHost(offline: true);
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("dependency_unavailable", body);
        Assert.DoesNotContain("127.0.0.1", body);
    }
}
