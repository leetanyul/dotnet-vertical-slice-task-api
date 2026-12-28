namespace TaskApi.Features.Members;

internal static class MemberRules
{
    internal static AuditEvent? Change(RequestScope scope, Guid userId, Role? previous, Role? next)
    {
        if (!scope.Actor.IsManager) throw ApiError.Denied();
        if (scope.ProjectId.HasValue)
        {
            if (next > Role.Member) throw new ApiError(400, "invalid_project_role");
        }
        else CheckRoleChange(scope.Actor, previous, next);

        if (previous == next) return null;
        var target = scope.ProjectId.HasValue ? "project" : "organization";
        var action = next is null ? "member-removed" : "role-changed";
        return scope.Audit($"{target}.{action}", userId, previous, next);
    }

    internal static void CheckRoleChange(Access actor, Role? previous, Role? next)
    {
        // Admin 권한 부여와 회수 모두 Owner만 할 수 있으므로 변경 전후의 역할을 함께 검사한다.
        if (!actor.IsManager || previous == Role.Owner || next == Role.Owner ||
            (actor.OrganizationRole != Role.Owner && (previous == Role.Admin || next == Role.Admin)))
            throw ApiError.Denied();
    }
}
