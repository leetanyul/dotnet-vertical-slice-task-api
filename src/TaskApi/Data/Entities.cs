namespace TaskApi.Data;

public enum Role { Viewer, Member, Admin, Owner }
public enum WorkState { Todo, InProgress, Done }

public abstract class Entity
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class User : Entity
{
    public required string Subject { get; init; }
    public required string DisplayName { get; set; }
}

public sealed class Organization : Entity
{
    public required string Name { get; set; }
    public bool IsDeleted { get; set; }

    public bool Rename(string name)
    {
        var normalized = name.Trim();
        if (IsDeleted || Name == normalized) return false;
        Name = normalized;
        return true;
    }
}

public sealed class Membership : Entity
{
    public required Guid OrganizationId { get; init; }
    public required Guid UserId { get; init; }
    public required Role Role { get; set; }
    public User User { get; init; } = null!;
    public Organization Organization { get; init; } = null!;
}

public sealed class Project : Entity
{
    public required Guid OrganizationId { get; init; }
    public required string Name { get; set; }
    public bool IsArchived { get; set; }

    public bool Rename(string name)
    {
        var normalized = name.Trim();
        if (IsArchived || Name == normalized) return false;
        Name = normalized;
        return true;
    }
}

public sealed class ProjectMember : Entity
{
    public required Guid OrganizationId { get; init; }
    public required Guid ProjectId { get; init; }
    public required Guid UserId { get; init; }
    public required Role Role { get; set; }
    public Membership Membership { get; init; } = null!;
}

public sealed class WorkItem : Entity
{
    public required Guid OrganizationId { get; init; }
    public required Guid ProjectId { get; init; }
    public required string Title { get; init; }
    public Guid? AssigneeId { get; set; }
    public ProjectMember? Assignee { get; init; }
    public WorkState State { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class AuditEvent : Entity
{
    public required Guid OrganizationId { get; init; }
    public Guid? ProjectId { get; init; }
    public required Guid ActorId { get; init; }
    public required string Action { get; init; }
    public required Guid TargetId { get; init; }
    public string? OldValue { get; init; }
    public string? NewValue { get; init; }
}
