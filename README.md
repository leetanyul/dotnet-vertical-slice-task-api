# 조직별 업무 관리 API

한 사람이 여러 조직에 속할 때 **어떤 프로젝트의 업무를 읽고 바꿀 수 있는가**를 다루는 ASP.NET Core 예제다. Keycloak이 로그인한 사용자를 식별한다. API는 매 요청에서 현재 구성원 자격을 조회하고, 권한 회수와 업무 변경을 같은 조직 잠금으로 조정한다.

.NET 10 · C# · EF Core 10 · PostgreSQL 17 · Keycloak 26 · FluentValidation · xUnit · k6

## 1. 바로 실행하기

Docker Engine과 Compose v2 이상이 있는 환경에서 저장소 루트에서 실행한다. 기본 개발값으로 실행되므로 `.env`는 선택 사항이다.

```sh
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

## 2. 실제 토큰으로 업무 생성부터 이력까지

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

## 3. 구조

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

## 4. 검증 결과

Windows 로컬 전용 PostgreSQL 17.12와 Keycloak 26.8.4를 실행해 확인했다. .NET Release 빌드와 게시, 포맷, 모델 변경 검사, 의존성 취약점 검사를 수행했다. **xUnit 49/49**, 실행 코드 줄 91.08%, 분기 73.38%다. EF 생성 파일과 설계용 팩터리는 제외했다.

- 10만 건 중 진행 중인 업무 최신순 25건을 비교했다. 담당자 조회를 합치고 복합 인덱스를 적용하자 SQL 실행 횟수는 27회에서 1회, 조회 p95는 34.532ms에서 1.327ms로 줄었다.
- Kestrel과 실제 토큰으로 k6 5명, 30초를 실행했다. 2,724건 모두 성공했고 HTTP p95는 5.72ms였다. [측정 방법, 실행 계획과 한계](docs/performance.md)
- 이 PC에 Docker Engine이 없어 두 Compose 구성의 `config --quiet` 검증까지 진행했다. 이미지 빌드와 컨테이너 기동, GitHub Actions 실행, 브라우저 조작은 미검증이다. [CI](.github/workflows/ci.yml)에는 컨테이너 기동과 HTTP 검사를 포함했다.

[개발 참여](CONTRIBUTING.md) · [문제 해결](docs/troubleshooting.md) · [보안 경계](docs/security.md)
