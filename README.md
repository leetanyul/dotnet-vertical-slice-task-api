# 조직과 프로젝트별 업무 관리 API

조직 안에서 프로젝트를 만들고 업무를 배정하며, 상태와 담당자가 바뀐 과정을 감사 이력으로 확인하는 ASP.NET Core API다. **프로젝트에서 제외된 사용자가 이전 토큰으로 다시 접근하는 경우**와 **두 사람이 같은 업무를 동시에 수정하는 경우**를 실제 PostgreSQL과 Keycloak으로 검증한다.

[API 사용 가이드](docs/api.md) · [조직과 프로젝트 선택](docs/api.md#처음-호출하기) · [구성원 권한](docs/api.md#구성원) · [업무 생성과 변경](docs/api.md#업무) · [이력과 통계](docs/api.md#이력과-통계)

[![CI](https://github.com/leetanyul/dotnet-vertical-slice-task-api/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/leetanyul/dotnet-vertical-slice-task-api/actions/workflows/ci.yml)

## 로컬 실행

### Docker Compose로 실행

새로 복제한 환경에서는 Docker Engine과 Compose v2로 API, PostgreSQL 17, Keycloak 26을 함께 띄운다. 개인 설정이나 외부 인증 서버가 필요 없다.

```sh
git clone https://github.com/leetanyul/dotnet-vertical-slice-task-api.git
cd dotnet-vertical-slice-task-api
docker compose up --build -d --wait --wait-timeout 300
curl -f http://localhost:18083/health/ready
```

최초 실행 시 빈 DB에 마이그레이션과 데모 데이터를 적용한다. `docker compose down`으로 종료해도 DB 볼륨은 유지된다. 포트를 바꾸려면 [.env.example](.env.example)을 `.env`로 복사해 `API_PORT`와 `KEYCLOAK_PORT`를 조정한다.

### Visual Studio에서 F5로 실행

전용 개발 DB와 Windows 사용자별 DPAPI 설정, 로컬 Keycloak이 준비된 PC에서는 `TaskApi.slnx`를 열고 **Debug → TaskApi → F5**로 실행한다. 기본 프로필은 공용 PostgreSQL의 전용 DB에 연결하며 연결 실패 시 로컬 DB로 전환하지 않는다. [Windows 최초 설정과 독립 데모](docs/visual-studio.md)를 참고한다. Compose와 F5는 기본 포트가 같으므로 한 번에 하나만 실행한다.

### Swagger로 업무 생성과 변경 확인

1. [Swagger UI](http://localhost:18083/swagger/index.html)에서 **Authorize → openid → Authorize**를 선택한다. Compose의 공개 데모 사용자는 `alice`, 암호는 `demo-local-only`다. 별도 구성한 Keycloak은 초기화할 때 지정한 데모 암호를 쓴다.
2. **Try it out → Execute**로 `GET /api/v1/users/me`와 `GET /api/v1/organizations`를 호출한다. North의 `id`로 Projects 목록을 조회하고 Atlas의 `id`를 선택한다.
3. Tasks의 `POST …/tasks`에 두 ID와 `{"title":"환불 내역 확인"}`을 넣는다. `201` 응답의 `id`와 `version`을 보관한다.
4. `PUT …/tasks/{taskId}/state`에 `{"state":"InProgress","version":1}`을 보낸다. 방금 받은 버전을 사용하면 `200`, 변경 전 버전으로 한 번 더 요청하면 `409 stale_version`이다. `GET …/tasks/{taskId}/history`에서 실제 변경만 기록됐는지 확인한다.
5. 다른 브라우저 프로필에서 `dave`로 로그인하면 Atlas를 읽을 수 있지만 업무 생성은 `403`이다. South 소유자 `eve`에게는 North의 업무와 통계 모두 `404`다.

<details>
<summary>PowerShell로 업무 생성, 담당자 지정, 상태 변경과 이력 조회하기</summary>

기본 포트로 실행한 Compose를 기준으로 PowerShell 7과 .NET SDK 10.0.405를 사용한다. [로그인 도우미](scripts/Login.cs)는 로컬 Keycloak 로그인 폼에서 인가 코드와 PKCE 검증값을 교환한다. 토큰은 변수에 담고 출력하지 않는다. 유효기간은 5분이다.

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

## 설계와 구현

| 선택 | 해결하는 문제 | 코드 |
|---|---|---|
| .NET 10 Minimal API와 Vertical Slice | 기능별로 요청 모델과 FluentValidation 검증기, 핸들러를 모았다. 쓰기 규칙을 분리하고 간단한 조회는 직접 처리한다. | [업무 명령](src/TaskApi/Features/Tasks/TaskCommands.cs) · [업무 규칙](src/TaskApi/Features/Tasks/TaskRules.cs) |
| Keycloak과 리소스 기반 인가 | Swagger는 인가 코드와 PKCE로 로그인한다. API는 JWT를 검증하고 현재 소속을 DB에서 읽어 같은 토큰에도 권한 회수를 반영한다. | [인증](src/TaskApi/Infrastructure/Authentication.cs) · [ScopeFilter](src/TaskApi/Infrastructure/Access.cs) |
| PostgreSQL 잠금과 업무 버전 | 조직, 프로젝트 순으로 잠근 뒤 권한을 재검사한다. 회수 시 배정 해제와 이력을 함께 저장한다. 오래된 수정은 `version`으로 거부한다. | [구성원 변경](src/TaskApi/Features/Members/MemberWriter.cs) · [업무 변경](src/TaskApi/Features/Tasks/TaskWriter.cs) |
| EF Core 10과 CQRS | 한 DB에서 명령과 조회를 분리해 변경과 감사를 한 트랜잭션으로 묶는다. 목록은 DTO에 필요한 필드만 조회한다. | [목록 조회](src/TaskApi/Features/Tasks/TaskQueries.cs) · [쿼리 비교](tests/TaskApi.Tests/QueryBenchmarks.cs) |
| OpenTelemetry와 Elastic APM | `X-Trace-Id`로 요청, 핸들러, DB 시간을 연결한다. 잠금 시간과 거절·충돌 지표를 수집하며 기본값은 비활성화다. | [설정과 트레이스 검색](docs/apm.md) |

<details>
<summary>요청 흐름, 권한 회수 시퀀스와 ERD</summary>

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

</details>

## 검증과 측정

.NET SDK 10.0.405에서 다음 명령으로 DB와 Keycloak을 띄우지 않고 빌드와 단위 테스트를 실행한다.

```sh
dotnet tool restore
dotnet restore --locked-mode
dotnet build -c Release --no-restore -warnaserror
dotnet test -c Release --no-build --filter "Category!=Integration&Category!=Performance"
```

- [통합 테스트와 CI](docs/testing.md)는 별도 `sandbox_task_test` DB와 실제 Keycloak을 사용한다. 권한 회수, 동시 수정, 감사 이력, OpenAPI 계약과 모의 OTLP 수집을 검증한다. Windows에서 격리 실행한 Release 테스트 86건이 통과했다. 라인 커버리지는 95.94%, 분기는 84.71%였다.
- [조회 실험](docs/performance.md)에서 합성 업무 10만 건 중 진행 중인 업무 25건과 다음 페이지 확인용 1건을 읽었다. 담당자를 개별 조회할 때 SQL 27회, DTO 프로젝션과 복합 인덱스 적용 후 1회였다. 동일 결과를 확인하고 예열 후 30회 측정한 EF Core 조회 p95는 각각 34.532ms와 1.327ms였다. HTTP와 인가 시간은 제외했다. [실행 계획](docs/query-plans.txt) · [동시 쓰기 비교와 한계](docs/performance.md#프로젝트-동시-쓰기)

[아키텍처](docs/architecture.md) · [기술 선택과 대안](docs/adr/0001-design.md) · [API 계약](docs/conventions.md) · [인증과 권한](docs/security.md) · [문제 해결](docs/troubleshooting.md) · [기여 방법](CONTRIBUTING.md)
