namespace TaskApi.Data;

public sealed class TaskDb(DbContextOptions<TaskDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var users = model.Entity<User>();
        users.HasIndex(u => u.Subject).IsUnique();
        users.Property(u => u.Subject).HasMaxLength(255);
        users.Property(u => u.DisplayName).HasMaxLength(60);
        model.Entity<Organization>().Property(o => o.Name).HasMaxLength(100);

        var members = model.Entity<Membership>();
        members.HasAlternateKey(m => new { m.OrganizationId, m.UserId });
        members.HasIndex(m => m.OrganizationId).IsUnique().HasFilter("role = 'Owner'");
        members.Property(m => m.Role).HasConversion<string>().HasMaxLength(10);
        members.ToTable(t => t.HasCheckConstraint("ck_memberships_role", "role IN ('Viewer','Member','Admin','Owner')"));

        var projects = model.Entity<Project>();
        projects.HasAlternateKey(p => new { p.OrganizationId, p.Id });
        projects.HasOne<Organization>().WithMany().HasForeignKey(p => p.OrganizationId);
        projects.Property(p => p.Name).HasMaxLength(100);
        projects.HasIndex(p => new { p.OrganizationId, p.Name }).IsUnique().HasFilter("NOT is_archived");

        var grants = model.Entity<ProjectMember>();
        grants.HasAlternateKey(m => new { m.OrganizationId, m.ProjectId, m.UserId });
        grants.HasOne(m => m.Membership).WithMany()
            .HasForeignKey(m => new { m.OrganizationId, m.UserId })
            .HasPrincipalKey(m => new { m.OrganizationId, m.UserId });
        grants.HasOne<Project>().WithMany()
            .HasForeignKey(m => new { m.OrganizationId, m.ProjectId })
            .HasPrincipalKey(p => new { p.OrganizationId, p.Id });
        grants.Property(m => m.Role).HasConversion<string>().HasMaxLength(10);
        grants.ToTable(t => t.HasCheckConstraint("ck_project_members_role", "role IN ('Viewer','Member')"));

        var tasks = model.Entity<WorkItem>();
        tasks.HasOne<Project>().WithMany()
            .HasForeignKey(t => new { t.OrganizationId, t.ProjectId })
            .HasPrincipalKey(p => new { p.OrganizationId, p.Id });
        tasks.HasOne(t => t.Assignee).WithMany()
            .HasForeignKey(t => new { t.OrganizationId, t.ProjectId, t.AssigneeId })
            .HasPrincipalKey(m => new { m.OrganizationId, m.ProjectId, m.UserId })
            .OnDelete(DeleteBehavior.Restrict);
        // EF는 UPDATE 조건에도 기존 버전을 넣어 저장 시점의 충돌을 감지한다.
        tasks.Property(t => t.Version).IsConcurrencyToken();
        tasks.Property(t => t.Title).HasMaxLength(160);
        tasks.Property(t => t.State).HasConversion<string>().HasMaxLength(16);
        tasks.ToTable(t => t.HasCheckConstraint("ck_work_items_state", "state IN ('Todo','InProgress','Done') AND version > 0"));
        tasks.HasIndex(t => new { t.OrganizationId, t.ProjectId, t.State, t.CreatedAt, t.Id })
            .HasDatabaseName("ix_work_items_state_page");
        tasks.HasIndex(t => new { t.OrganizationId, t.ProjectId, t.CreatedAt, t.Id })
            .HasDatabaseName("ix_work_items_page");

        var events = model.Entity<AuditEvent>();
        events.HasOne<Organization>().WithMany().HasForeignKey(a => a.OrganizationId);
        events.HasOne<Project>().WithMany().HasForeignKey(a => new { a.OrganizationId, a.ProjectId })
            .HasPrincipalKey(p => new { p.OrganizationId, p.Id });
        events.HasOne<User>().WithMany().HasForeignKey(a => a.ActorId);
        events.Property(a => a.Action).HasMaxLength(48);
        events.Property(a => a.NewValue).HasMaxLength(50);
        events.Property(a => a.OldValue).HasMaxLength(50);
        events.HasIndex(a => new { a.OrganizationId, a.CreatedAt, a.Id });
        events.HasIndex(a => new { a.OrganizationId, a.ProjectId, a.TargetId, a.CreatedAt });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<Entity>().Where(e => e.State == EntityState.Modified))
            entry.Entity.UpdatedAt = DateTime.UtcNow;
        return base.SaveChangesAsync(cancellationToken);
    }
}
