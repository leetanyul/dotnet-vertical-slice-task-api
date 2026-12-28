using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TaskApi.Data;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Integration")]
public class LockingTests(StackFixture stack)
{
    private static readonly Guid _user = DemoSeed.Key(2, 3);

    private async Task<(string Organization, string Project, string Item)> SetupAsync()
    {
        static Guid Id(JsonElement value) => value.GetProperty("id").GetGuid();
        var org = "/organizations/" + Id(await stack.CallAsync("alice", "POST", "/organizations", 201, new { name = "Scope" }));
        var project = org + "/projects/" + Id(await stack.CallAsync("alice", "POST", org + "/projects", 201, new { name = "One" }));
        foreach (var target in new[] { org, project })
            await stack.CallAsync("alice", "PUT", $"{target}/members/{_user}", 204, new { role = "Member" });
        var item = project + "/tasks/" + Id(await stack.CallAsync("carol", "POST", project + "/tasks", 201, new { title = "Sample" }));
        await stack.CallAsync("alice", "PUT", item + "/assignee", 200, new { assigneeId = _user, version = 1 });
        return (org, project, item);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriterWaitingForRemovalRechecksMembership(bool removeFromOrganization)
    {
        var (org, project, item) = await SetupAsync();
        var another = await stack.CallAsync("alice", "POST", project + "/tasks", 201, new { title = "New" });
        var assign = $"{project}/tasks/{another.GetProperty("id").GetGuid()}/assignee";
        await using var connection = new NpgsqlConnection(TestSettings.Connection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var blocker = new NpgsqlCommand("SELECT 1 FROM work_items WHERE id=$1 FOR UPDATE", connection, transaction);
        blocker.Parameters.AddWithValue(Guid.Parse(item.Split('/')[^1]));
        await blocker.ExecuteNonQueryAsync();

        var target = removeFromOrganization ? org : project;
        var removal = stack.CallAsync("alice", "DELETE", $"{target}/members/{_user}", 204);
        // 실행 속도에 의존하지 않고 이 세션이 만든 대기열에 회수와 두 쓰기가 들어온 뒤 잠금을 푼다.
        await using var waiting = new NpgsqlCommand("""
            WITH RECURSIVE waiters(pid) AS (
                SELECT pg_backend_pid()
                UNION
                SELECT l.pid FROM pg_locks l JOIN waiters w ON w.pid = ANY(pg_blocking_pids(l.pid))
                WHERE NOT l.granted
            )
            SELECT count(*) - 1 FROM waiters
            """, connection, transaction);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((long)(await waiting.ExecuteScalarAsync(deadline.Token))! < 1) await Task.Delay(20, deadline.Token);
        var lostAccess = stack.CallAsync("carol", "POST", project + "/tasks", 404, new { title = "Late" });
        var lostAssignment = stack.CallAsync("alice", "PUT", assign, 404, new { assigneeId = _user, version = 1 });
        while ((long)(await waiting.ExecuteScalarAsync(deadline.Token))! < 3) await Task.Delay(20, deadline.Token);
        await transaction.CommitAsync();
        await Task.WhenAll(removal, lostAccess, lostAssignment);
        var released = await stack.CallAsync("alice", "GET", item);
        Assert.Equal(3, released.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, released.GetProperty("assigneeId").ValueKind);
        Assert.Equal(3, (await stack.CallAsync("alice", "GET", item + "/history")).GetArrayLength());
    }

    private sealed class FailRemoval : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<ProjectMember>().Any(e => e.State == EntityState.Deleted))
                throw new InvalidOperationException("Synthetic failure");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task ReleaseHistoryAndMembershipRollBackTogether()
    {
        var (_, project, item) = await SetupAsync();
        await using var app = stack.Host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddDbContext<TaskDb>(options => options.AddInterceptors(new FailRemoval()))));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", stack.Token("alice"));
        using var failed = await client.DeleteAsync($"/api/v1{project}/members/{_user}");
        Assert.Equal(500, (int)failed.StatusCode);
        Assert.Equal("internal_error", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var retained = await stack.CallAsync("carol", "GET", item);
        Assert.Equal(2, retained.GetProperty("version").GetInt32());
        Assert.Equal(_user, retained.GetProperty("assigneeId").GetGuid());
        Assert.Equal(2, (await stack.CallAsync("alice", "GET", item + "/history")).GetArrayLength());
    }
}
