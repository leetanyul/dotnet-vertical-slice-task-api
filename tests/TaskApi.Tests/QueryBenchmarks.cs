using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using TaskApi.Data;
using TaskApi.Features.Tasks;
using TaskApi.Infrastructure;
using Xunit.Abstractions;

namespace TaskApi.Tests;

[Collection("Local stack"), Trait("Category", "Performance")]
public class QueryBenchmarks(StackFixture stack, ITestOutputHelper output)
{
    private sealed class Commands : DbCommandInterceptor
    {
        public int Count { get; set; }
        public NpgsqlCommand? First { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Count++ == 0)
            {
                First?.Dispose();
                First = ((NpgsqlCommand)command).Clone();
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task CompareTaskPages()
    {
        Assert.NotNull(stack.Client);
        var commands = new Commands();
        var options = new DbContextOptionsBuilder<TaskDb>().UseNpgsql(TestSettings.Connection)
            .UseSnakeCaseNamingConvention().AddInterceptors(commands).Options;
        await using var db = new TaskDb(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var scope = new RequestScope { OrganizationId = DemoSeed.Key(3, 1), ProjectId = DemoSeed.Key(4, 1) };
        // HTTP 검증으로 추가한 업무를 측정 표본에서 분리한다. 인덱스 변경은 세션의 임시 테이블에만 적용한다.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            CREATE TEMP TABLE work_items ON COMMIT DROP AS
              SELECT * FROM public.work_items
              WHERE organization_id = {scope.OrganizationId} AND project_id = {scope.ProjectId}
                AND title ~ '^Batch [0-9]+$';
            ANALYZE pg_temp.work_items;
            """);
        var filter = new TaskQuery(State: WorkState.InProgress);
        var rows = await db.WorkItems.CountAsync(t => t.OrganizationId == scope.OrganizationId && t.ProjectId == scope.ProjectId);
        Assert.Equal(100000, rows);

        async Task<List<TaskView>> BaselineAsync()
        {
            var tasks = await db.WorkItems.AsNoTracking().Where(t => t.OrganizationId == scope.OrganizationId &&
                t.ProjectId == scope.ProjectId && t.State == WorkState.InProgress)
                .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(26).ToListAsync();
            var items = new List<TaskView>();
            foreach (var task in tasks)
            {
                var name = await db.ProjectMembers.Where(m => m.OrganizationId == scope.OrganizationId &&
                    m.ProjectId == scope.ProjectId && m.UserId == task.AssigneeId)
                    .Select(m => m.Membership.User.DisplayName).SingleOrDefaultAsync();
                items.Add(new TaskView(task.Id, task.Title, task.State, task.AssigneeId, name,
                    task.Version, task.CreatedAt, task.UpdatedAt));
            }
            return items;
        }

        Task<List<TaskView>> ProjectedAsync() => TaskQueries.PageQuery(db, scope, filter).ToListAsync();
        var reference = await BaselineAsync();
        Assert.Equal(26, reference.Count);

        async Task MeasureAsync(string label, Func<Task<List<TaskView>>> read, int expected)
        {
            for (var i = 0; i < 3; i++) await read();
            var samples = new List<double>();
            for (var i = 0; i < 30; i++)
            {
                commands.Count = 0;
                var start = Stopwatch.GetTimestamp();
                var actual = await read();
                samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Assert.Equal(reference, actual);
                Assert.Equal(expected, commands.Count);
            }
            samples.Sort();
            output.WriteLine($"RESULT {label} queries={expected} p50={samples[14]:F3}ms p95={samples[28]:F3}ms");
            var explain = commands.First!;
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS) " + explain.CommandText;
            await using var reader = await explain.ExecuteReaderAsync();
            while (await reader.ReadAsync()) output.WriteLine(reader.GetString(0));
        }

        await MeasureAsync("baseline", BaselineAsync, 27);
        await MeasureAsync("projection", ProjectedAsync, 1);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE INDEX ix_work_items_state_page ON pg_temp.work_items (organization_id, project_id, state, created_at, id);
            ANALYZE pg_temp.work_items;
            """);
        await MeasureAsync("projection+index", ProjectedAsync, 1);
        commands.First?.Dispose();
        await transaction.RollbackAsync();
    }
}
