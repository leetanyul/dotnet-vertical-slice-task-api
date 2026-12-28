namespace TaskApi.Features.Members;

internal sealed class MemberWriter(TaskDb db, RequestScope scope)
{
    private Task<Membership?> MembershipAsync(Guid userId, CancellationToken ct) =>
        db.Memberships.SingleOrDefaultAsync(m => m.OrganizationId == scope.OrganizationId && m.UserId == userId, ct);

    private Task<ProjectMember?> GrantAsync(Guid userId, CancellationToken ct) =>
        db.ProjectMembers.SingleOrDefaultAsync(m => m.OrganizationId == scope.OrganizationId &&
            m.ProjectId == scope.ProjectId && m.UserId == userId, ct);

    public async Task SetAsync(Guid userId, Role role, CancellationToken ct)
    {
        var member = await MembershipAsync(userId, ct);
        if (scope.ProjectId is { } projectId)
        {
            if (member is null) throw ApiError.Missing();
            var grant = await GrantAsync(userId, ct);
            var change = MemberRules.Change(scope, userId, grant?.Role, role);
            if (change is null) return;
            db.AuditEvents.Add(change);
            if (grant is null)
                db.ProjectMembers.Add(new ProjectMember { OrganizationId = scope.OrganizationId, ProjectId = projectId, UserId = userId, Role = role });
            else grant.Role = role;
        }
        else
        {
            var change = MemberRules.Change(scope, userId, member?.Role, role);
            if (change is null) return;
            db.AuditEvents.Add(change);
            if (member is null)
            {
                if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) throw ApiError.Missing();
                db.Memberships.Add(new Membership { OrganizationId = scope.OrganizationId, UserId = userId, Role = role });
            }
            else member.Role = role;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveAsync(Guid userId, CancellationToken ct)
    {
        if (scope.ProjectId.HasValue)
        {
            var grant = await GrantAsync(userId, ct) ?? throw ApiError.Missing();
            db.AuditEvents.Add(MemberRules.Change(scope, userId, grant.Role, null)!);
            db.ProjectMembers.Remove(grant);
        }
        else
        {
            var member = await MembershipAsync(userId, ct) ?? throw ApiError.Missing();
            db.AuditEvents.Add(MemberRules.Change(scope, userId, member.Role, null)!);
            db.Memberships.Remove(member);
        }
        // 담당자 외래 키가 구성원 삭제를 막기 전에 배정을 해제한다. 삭제가 실패하면 해제 이력도 함께 롤백된다.
        await ReleaseAssignmentsAsync(userId, ct);
        await db.SaveChangesAsync(ct);
    }

    // 조직 탈퇴 시 보관된 프로젝트까지 포함하고, 실제로 해제된 업무마다 한 건씩 기록한다.
    private Task ReleaseAssignmentsAsync(Guid userId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH released AS (
              UPDATE work_items SET assignee_id = NULL, version = version + 1, updated_at = now()
              WHERE organization_id = {scope.OrganizationId} AND assignee_id = {userId}
                AND ({scope.ProjectId}::uuid IS NULL OR project_id = {scope.ProjectId}::uuid)
              RETURNING id, project_id
            )
            INSERT INTO audit_events (id, organization_id, project_id, actor_id, target_id, action, old_value, created_at, updated_at)
            SELECT gen_random_uuid(), {scope.OrganizationId}, project_id, {scope.Actor.UserId}, id,
              'task.assigned', {userId.ToString()}, now(), now() FROM released
            """, ct);
}
