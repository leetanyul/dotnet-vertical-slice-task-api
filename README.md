# 조직별 업무 관리 API | ASP.NET Core와 Vertical Slice

[![CI](https://github.com/leetanyul/dotnet-vertical-slice-task-api/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/leetanyul/dotnet-vertical-slice-task-api/actions/workflows/ci.yml)

프로젝트에서 제외된 사용자가 아직 유효한 액세스 토큰으로 업무를 다시 읽을 수 있을까? Keycloak이 사용자를 식별하고 API는 요청마다 현재 조직과 프로젝트의 권한을 조회한다. **권한 회수가 끝난 뒤에는 같은 토큰으로 조회해도 404를 반환한다.**

.NET 10 · C# · EF Core 10 · PostgreSQL 17 · Keycloak 26 · FluentValidation · xUnit · k6

[접근 제어](src/TaskApi/Infrastructure/Access.cs) · [업무 변경](src/TaskApi/Features/Tasks/TaskCommands.cs) · [목록 조회](src/TaskApi/Features/Tasks/TaskQueries.cs) · [쿼리 비교](tests/TaskApi.Tests/QueryBenchmarks.cs)

## 권한과 동시 수정

| 확인할 상황 | 기대 응답 | 적용한 규칙 |
|---|---|---|
| Atlas의 Viewer가 업무를 생성 | 403 | 프로젝트를 볼 수 있어도 쓰기 권한을 따로 검사한다. |
| South 소유자가 North의 업무를 조회 | 404 | 접근 범위를 벗어난 리소스의 존재 여부를 숨긴다. |
| 업무 배정과 권한 회수가 동시에 발생 | 커밋 순서에 따라 처리 | 조직 행을 먼저 잠근 뒤 권한을 다시 확인한다. 회수 시 담당자를 해제하고 이력을 남긴다. |
| 같은 버전으로 두 사용자가 서로 다르게 수정 | 200 한 건, 409 한 건 | 변경마다 `version`을 올리고 이전 버전의 수정을 거절한다. |

## 로컬 실행

Docker Engine과 Compose v2가 필요하다. 기본 개발값으로 실행되므로 `.env`는 선택 사항이다.

```sh
git clone https://github.com/leetanyul/dotnet-vertical-slice-task-api.git
cd dotnet-vertical-slice-task-api
docker compose up --build -d --wait --wait-timeout 300
docker compose ps
curl -f http://localhost:18083/health/ready
```

- [Swagger UI](http://localhost:18083/swagger/index.html)에서 **Authorize → openid → Authorize**를 선택한다. `alice`와 공개 데모 암호 `demo-local-only`를 입력한다. 리디렉션 주소에 맞춰 브라우저에서는 `localhost`를 사용한다.
- `GET /api/v1/users/me`, `GET /api/v1/organizations`부터 호출한다. 아래 ID로 `GET /api/v1/organizations/{organizationId}/projects/{projectId}/tasks`를 실행한다.
- 브라우저의 다른 프로필로 `eve`를 로그인시켜 North 업무와 통계를 조회한다. 두 요청 모두 404다. `dave`는 North의 Atlas 업무를 읽을 수 있고 생성은 403이다.
- 설정을 바꾸려면 [.env.example](.env.example)을 `.env`로 복사한다. `API_PORT`, `KEYCLOAK_PORT`와 데모 암호를 변경했다면 CLI 실행 셸에도 같은 환경변수를 설정한다. `DEMO_COUNT`는 최초 빈 DB에서만 반영된다. 기본 1,000건, 측정용 100,000건이다.
- 종료는 `docker compose down`을 사용한다. PostgreSQL 전용 볼륨은 남는다. 이 구성은 루프백 전용 시연 환경이다. [운영 설정 및 계정 분리](docs/security.md)를 참고한다.

| 조직 / 프로젝트 | organizationId | projectId |
|---|---|---|
| North / Atlas | `30000000-0000-4000-8000-000000000001` | `40000000-0000-4000-8000-000000000001` |
| South / Delta | `30000000-0000-4000-8000-000000000002` | `40000000-0000-4000-8000-000000000002` |
| North / Restricted | North와 동일 | `40000000-0000-4000-8000-000000000003` |

| 계정 | 조직 역할 | 프로젝트 접근 |
|---|---|---|
| alice / bob | North Owner / Admin | North의 모든 프로젝트 |
| carol / dave | North Member / Viewer | Atlas 작성 / 읽기 |
| eve | South Owner | Delta만 |
| guest | API 사용 역할 없음 | 로그인 후 업무 API 403 |

<details>
<summary>PowerShell로 업무 생성, 담당자 지정, 상태 변경과 이력 조회하기</summary>

PowerShell 7과 .NET SDK 10.0.405를 사용한다. [로그인 도우미](scripts/Login.cs)는 로컬 Keycloak 로그인 폼에서 인가 코드와 PKCE 검증값을 교환한다. 토큰은 변수에 담고 출력하지 않는다. 유효기간은 5분이다.

```powershell
$token = dotnet run --file scripts/Login.cs carol
$headers = @{ Authorization = "Bearer $token" }
$api = 'http://localhost:18083/api/v1'
$org = "$api/organizations/30000000-0000-4000-8000-000000000001"
$project = "$org/projects/40000000-0000-4000-8000-000000000001"
$me = Invoke-RestMethod "$api/users/me" -Headers $headers
$task = Invoke-RestMethod "$project/tasks" -Method Post -Headers $headers -ContentType application/json -Body '{"title":"Review permissions"}'
$url = "$project/tasks/$($task.id)"
$body = @{ assigneeId = $me.id; version = $task.version } | ConvertTo-Json
$assigned = Invoke-RestMethod "$url/assignee" -Method Put -Headers $headers -ContentType application/json -Body $body
$body = @{ state = 'InProgress'; version = $assigned.version } | ConvertTo-Json
Invoke-RestMethod "$url/state" -Method Put -Headers $headers -ContentType application/json -Body $body
Invoke-RestMethod "$url/history" -Headers $headers
Invoke-RestMethod "$project/tasks?state=InProgress&sort=newest&page=1&pageSize=25" -Headers $headers
```

`pwsh -File scripts/Smoke.ps1`은 실행 중인 API에 실제 HTTP 요청 7개를 보내 상태 코드와 오류 추적 ID를 검증한다. [API 계약과 권한 회수 재현](docs/conventions.md) · [전체 테스트 실행](docs/testing.md)

</details>

## 기능별 구조와 CQRS

각 기능 폴더에 요청 모델, 검증기, 명령과 조회 처리를 모았다. 동일한 PostgreSQL을 사용하며 변경 시에는 업무와 감사 이력을 한 번에 저장한다. 읽기 요청에는 필요한 필드만 담은 DTO를 반환한다.

```mermaid
flowchart LR
    UI[Swagger / CLI] -->|Authorization Code + PKCE| KC[Keycloak]
    UI -->|Bearer| HTTP[ASP.NET Core]
    HTTP -->|OIDC metadata / JWKS| KC
    HTTP --> Policy[인증 정책과 ScopeFilter]
    Policy --> Slices[Users / Organizations / Members / Projects / Tasks / History]
    Slices -->|명령과 감사 이벤트| DB[(PostgreSQL)]
    Slices -->|조회 DTO / 집계| DB
    Policy -->|현재 권한| DB
```

명령과 조회의 코드 경로를 나누고 같은 DB를 사용한다. [기능별 코드](src/TaskApi/Features)에서 라우트, 요청 모델, 검증기, 핸들러를 함께 찾을 수 있다. [구조와 트랜잭션](docs/architecture.md) · [결정과 대안](docs/adr/0001-design.md)

### 권한을 회수한 직후 같은 토큰으로 재시도

```mermaid
sequenceDiagram
    participant A as Admin
    participant C as Carol
    participant API as API
    participant PG as PostgreSQL
    C->>API: GET tasks (토큰 T)
    API->>PG: 조직·프로젝트 자격과 업무 조회
    API-->>C: 200
    A->>API: DELETE projects/{id}/members/{carolId}
    API->>PG: 조직 잠금, 관리자 권한 재검사
    API->>PG: 담당 해제, 버전 증가, 이력 저장, 권한 삭제, COMMIT
    API-->>A: 204
    C->>API: GET tasks (동일 토큰 T)
    API->>PG: 현재 프로젝트 자격 조회
    API-->>C: 404
```

### ERD

```mermaid
erDiagram
    USERS ||--o{ MEMBERSHIPS : joins
    ORGANIZATIONS ||--|{ MEMBERSHIPS : contains
    ORGANIZATIONS ||--o{ PROJECTS : owns
    MEMBERSHIPS ||--o{ PROJECT_MEMBERS : grants
    PROJECTS ||--o{ PROJECT_MEMBERS : includes
    PROJECTS ||--o{ WORK_ITEMS : tracks
    PROJECT_MEMBERS o|--o{ WORK_ITEMS : assigned
    USERS ||--o{ AUDIT_EVENTS : acts
    ORGANIZATIONS ||--o{ AUDIT_EVENTS : records
    PROJECTS o|--o{ AUDIT_EVENTS : scopes
```

## 업무 10만 건에서 최신 25건 조회하기

진행 중인 업무 1만 건 중 최신 25건과 다음 페이지 판별용 1건을 읽었다. 세 방식에서 담당자 이름을 포함한 결과 26건이 같은지 먼저 검사했다.

| 조회 방식 | SQL 횟수 | 조회 p95 |
|---|---:|---:|
| 업무별 담당자 추가 조회 | 27 | 34.532 ms |
| 단일 DTO 프로젝션 | 1 | 18.360 ms |
| 프로젝션과 복합 인덱스 | 1 | 1.327 ms |

비교용 임시 테이블에서 각 방식별 예열 3회 후 30회 측정한 EF Core 조회 시간이다. HTTP 처리와 권한 조회는 별도로 측정했다. [실행 계획 원문](docs/query-plans.txt)과 [측정 조건](docs/performance.md)에 정렬과 인덱스 선택 근거가 있다.

- 실제 Keycloak과 PostgreSQL을 사용한 Windows 검증에서 xUnit 49건이 통과했다. 라인 커버리지 91.08%, 분기 73.38%다.
- Kestrel에 k6 가상 사용자 5명이 30초 동안 요청했다. 총 2,724건 중 실패 0건, HTTP p95는 5.72ms였다. 동일 조건의 목록 조회를 반복한 결과다.
- 조직 단위 쓰기 잠금은 권한 변경 순서를 명확히 하지만 같은 조직에 쓰기가 몰리면 경합이 늘 수 있다.

[테스트 절차](docs/testing.md) · [API 계약](docs/conventions.md) · [인증과 권한](docs/security.md) · [문제 해결](docs/troubleshooting.md) · [기여 방법](CONTRIBUTING.md)
