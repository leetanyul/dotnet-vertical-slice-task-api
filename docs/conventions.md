# 코딩, API 및 DB 규칙

## C#

Microsoft C# 관례, 파일 범위 네임스페이스, 4칸 들여쓰기, nullable을 적용한다. 공개 멤버는 PascalCase, 지역 변수와 매개변수는 camelCase, private 필드는 `_camelCase`, 인터페이스는 `I` 접두사를 사용한다. 메서드 매개변수와 생성자로 의존성을 전달하고 HTTP 취소 토큰을 DB까지 전달한다. 기능 간 참조는 아키텍처 테스트로 검사한다. 별도 반환 모델로 영속성 객체와 HTTP 계약을 분리한다.

## HTTP 계약

`/api/v1` 아래 복수형 리소스와 kebab-case 경로를 사용한다. 요청과 응답은 camelCase JSON, 시간은 UTC ISO 8601, 역할과 상태는 문자열이다. 알 수 없는 JSON 필드와 숫자 enum은 거부한다. 아래 표에서 `O`는 `/organizations/{organizationId}`, `P`는 `O/projects/{projectId}`다.

| 경로 | 동작 | 접근 조건 |
|---|---|---|
| `/users/me` | GET, PUT `displayName` 1~60자 | 로그인한 본인 |
| `/organizations` | GET 소속 목록, POST `name` 1~100자 | 등록 사용자, 생성자는 Owner |
| `O` | GET, PUT 이름 변경, DELETE 논리 삭제 | 소속 / 관리자 / Owner |
| `O/members`, `O/members/{userId}` | GET 목록, PUT `role`, DELETE | Owner 또는 Admin |
| `O/projects` | GET 접근 가능한 목록, POST `name` | 소속 / 관리자 |
| `P` | GET, PUT 이름 변경, DELETE 보관 | 읽기 / 관리자 / 관리자 |
| `P/members`, `P/members/{userId}` | GET 명시적 자격, PUT `role`, DELETE | 읽기 / 관리자 / 관리자 |
| `P/tasks`, `P/tasks/{taskId}` | GET 목록·단건, POST 목록에 `title` 1~160자 | 읽기 / 쓰기 |
| `P/tasks/{taskId}/assignee` | PUT `assigneeId`와 `version`, 명시적으로 null이면 해제 | 쓰기 |
| `P/tasks/{taskId}/state` | PUT `state`와 `version` | 쓰기 |
| `P/statistics` | GET 상태별 건수, 존재하는 상태만 반환 | 읽기 |
| `P/tasks/{taskId}/history` | GET 업무 이력, 최신순 50건씩 | 읽기 |
| `O/audit-events` | GET 조직 감사 로그, 최신순 50건씩 | 관리자 |

목록 조건은 `search` 80자 이내 부분 일치, `assigneeId`, `state`(Todo, InProgress, Done), `sort`(newest, oldest, title), `page`(1~10000), `pageSize`(1~100, 기본 25)다. 상태 변경은 세 상태 사이에서 자유롭다. 같은 상태나 담당자를 같은 버전으로 다시 제출하면 버전과 이력이 유지된다. 상태 변경과 배정은 최신 버전을 사용한다.

생성은 201과 Location, 업무 변경은 200과 새 버전, 본문이 없는 변경은 204다. 입력 문제는 400, 인증 실패는 401, 권한 부족은 403, 범위 밖 리소스는 404, 중복 이름과 구버전은 409, DB 연결 실패는 503이다. `application/problem+json`의 `code`로 분기하고 `traceId`를 응답 헤더 `X-Trace-Id` 및 요청 로그와 연결한다.

```json
{
  "type": "urn:task-api:error:stale_version",
  "title": "Conflict",
  "status": 409,
  "code": "stale_version",
  "traceId": "sample-request",
  "fields": []
}
```

### 입력과 오류 응답

제목, 조직명, 프로젝트명, 표시명과 검색어에서 NUL(U+0000)을 거부한다. 예를 들어 `{"title":"a\u0000b"}`는 400, `code=validation_failed`, `fields=["title"]`이다. 입력값과 SQL 원문을 반송하지 않는다. 이름 변경은 권한 확인 후 앞뒤 공백을 제거해 비교한다. 같으면 204를 반환하고 감사 이벤트와 `updatedAt`을 유지한다. 다른 값이면 이름과 한 건의 이력을 같은 트랜잭션에서 커밋한다.

- 400은 `validation_failed`, `invalid_request`, `invalid_page`, `invalid_project_role`을 구분한다. 필드를 특정할 수 없으면 `fields`는 빈 배열이다.
- 401 `authentication_required`, 403 `access_denied`, 404 `resource_not_found`로 인증, 허용되지 않은 작업, 보이지 않는 대상을 구분한다.
- 409는 `already_exists`, `resource_in_use`, `profile_required`, `stale_version`이다. 구버전이면 최신 상태를 다시 확인한다. 저장할 수 없는 문자열이나 알려진 CHECK 제약 위반은 400이다. 연결 장애와 시간 초과는 503 `dependency_unavailable`, 분류되지 않은 서버 오류는 500 `internal_error`다.
- 업무 목록은 1부터 시작하고 마지막 정렬 키는 ID다. `hasMore`가 다음 페이지 유무를 나타낸다. 감사·업무 이력은 `page` 1~10000, 기본 1, 고정 50건의 배열이다. 날짜는 UTC ISO 8601이다. 응답 `X-Trace-Id`와 문제 응답 `traceId`를 [APM](apm.md) 및 JSON 로그에서 대조한다.

## 권한 회수 재현

시드 데이터를 유지하려면 Alice로 새 조직과 프로젝트를 만든다. Carol의 `GET /users/me`에서 사용자 ID를 받아 조직과 프로젝트의 `members/{userId}`에 차례로 `{"role":"Member"}`를 PUT한다. Carol의 기존 토큰으로 업무를 생성한다. Alice가 프로젝트 역할을 Viewer로 바꾸면 Carol의 쓰기는 403이고 읽기는 200이다. 자격을 DELETE하면 조회는 404가 된다. `GET O/audit-events`에서 변경 주체와 전후 값을 확인한다. 자동 검사는 `dotnet test -c Release --filter FullyQualifiedName~RoleRevocationUsesSameToken`이다.

## PostgreSQL

모든 업무 테이블에 UUID `id`와 `created_at`, `updated_at`을 둔다. 복수형 snake_case 테이블과 단수형 `<대상>_id` 외래 키를 사용한다. [모델](../src/TaskApi/Data/TaskDb.cs)과 [마이그레이션](../src/TaskApi/Data/Migrations)이 실제 정의다.

- `users.subject`는 단일 발급자 내 고유값이다. `memberships(organization_id,user_id)`로 중복 가입을 막고 부분 고유 인덱스로 조직당 Owner를 최대 한 명으로 제한한다. 애플리케이션에서 생성과 동시에 Owner를 만들고 삭제·강등을 금지한다.
- `project_members`는 조직 구성원과 프로젝트를 모두 복합 키로 참조한다. `work_items`의 담당자 FK는 조직, 프로젝트, 사용자 조합이다. 담당자는 해당 프로젝트의 명시적인 구성원이어야 한다.
- `audit_events`에는 조직, 선택적 프로젝트, 행위자, 대상, 동작, 이전·이후 값이 있다. 업무 제목과 사용자 이름의 변경 전후 원문은 저장하지 않는다. 조직 삭제와 프로젝트 보관은 논리적으로 처리하며 이력을 보존한다.
