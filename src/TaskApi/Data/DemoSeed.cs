namespace TaskApi.Data;

internal static class DemoSeed
{
    internal static Guid Key(int kind, int number) => Guid.Parse($"{kind}0000000-0000-4000-8000-{number:D12}");

    public static async Task PopulateAsync(TaskDb db, int count, CancellationToken ct)
    {
        if (count is < 1 or > 500000) throw new ArgumentOutOfRangeException(nameof(count));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(18083)", ct);
        if (await db.Organizations.AnyAsync(ct)) return;
        var names = new[] { "Alice", "Bob", "Carol", "Dave", "Eve" };
        for (var i = 1; i <= names.Length; i++)
            db.Users.Add(new User { Id = Key(2, i), Subject = Key(1, i).ToString(), DisplayName = names[i - 1] });
        foreach (var i in new[] { 1, 2 })
        {
            db.Organizations.Add(new Organization { Id = Key(3, i), Name = i == 1 ? "North" : "South" });
            db.Projects.Add(new Project { Id = Key(4, i), OrganizationId = Key(3, i), Name = i == 1 ? "Atlas" : "Delta" });
        }
        db.Projects.Add(new Project { Id = Key(4, 3), OrganizationId = Key(3, 1), Name = "Restricted" });
        foreach (var (i, role) in new[] { (1, Role.Owner), (2, Role.Admin), (3, Role.Member), (4, Role.Viewer), (5, Role.Owner) })
        {
            var org = i == 5 ? 2 : 1;
            db.Memberships.Add(new Membership { OrganizationId = Key(3, org), UserId = Key(2, i), Role = role });
            db.ProjectMembers.Add(new ProjectMember
            {
                OrganizationId = Key(3, org),
                ProjectId = Key(4, org),
                UserId = Key(2, i),
                Role = role == Role.Viewer ? Role.Viewer : Role.Member
            });
        }
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_items (id, organization_id, project_id, title, state, assignee_id, version, created_at, updated_at)
            SELECT gen_random_uuid(), {Key(3, 1)}, {Key(4, 1)}, 'Batch ' || n,
              CASE WHEN n % 10 = 0 THEN 'InProgress' WHEN n % 3 = 0 THEN 'Done' ELSE 'Todo' END,
              {Key(2, 3)}, 1, timestamp with time zone '2026-01-01 00:00:00Z' + n * interval '1 second', now()
            FROM generate_series(1, {count}) n
            """, ct);
        db.WorkItems.Add(new WorkItem { OrganizationId = Key(3, 2), ProjectId = Key(4, 2), Title = "Southern roadmap" });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
