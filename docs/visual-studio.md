# Visual Studio에서 업무 API 디버깅

.NET 10을 지원하는 Visual Studio에서 `TaskApi.slnx`를 열고 시작 프로젝트 **TaskApi**, 구성 **Debug**, 프로필 **TaskApi**를 선택해 **F5**를 누른다. [Swagger](http://localhost:18083/swagger/index.html)가 열릴 때까지 기다린다. 첫 실행은 Keycloak 초기화로 시간이 걸릴 수 있다. 별도 API 실행 스크립트와 동시에 사용하면 18083 포트가 충돌한다.

**Authorize**에서 `openid`를 선택하고 [데모 사용자](../README.md#swagger로-업무-생성과-변경-확인)와 로컬 realm 초기화 시 지정한 암호로 로그인한다. OAuth 클라이언트는 `task-swagger`이며 PKCE를 사용한다. `GET /api/v1/users/me`와 `GET /api/v1/organizations`를 호출하고 조직과 프로젝트 ID를 얻는다. [TaskQueries.ListAsync](../src/TaskApi/Features/Tasks/TaskQueries.cs#L62)에 중단점을 놓고 해당 프로젝트의 `GET …/tasks`를 실행한다.

## 기본 F5 연결

공용 PostgreSQL의 프로젝트 전용 `sandbox_task_dotnet_dev`를 쓴다. 이 PC는 준비되어 있다. Visual Studio가 실행하는 API는 Windows 사용자별 DPAPI 파일에서 전용 앱 연결만 읽는다. 공용 관리자 자격을 읽거나 PostgreSQL을 시작하지 않는다. 구성 누락이나 연결 실패 시 로컬 DB로 전환하지 않는다. 서버에서 `pg_stat_activity`의 현재 DB와 `application_name = 'TaskApi.VisualStudio'`로 연결을 확인할 수 있다.

다른 PC에서는 아래 도구 준비와 별도로 관리자가 전용 DB에 EF 마이그레이션을 먼저 적용하고 앱 계정에 필요한 데이터 작업만 허용한다. 발급받은 Npgsql 연결 문자열은 해당 Windows 사용자의 `%LOCALAPPDATA%\SandboxDev\task-api-dev-v1.dpapi`에 UTF-8 바이트를 `ProtectedData.Protect`로 암호화해 저장한다(`CurrentUser`, 추가 엔트로피 없음). 서버는 루프백이 아닌 단일 IP로 지정하고 매개변수 로깅, 상세 오류 및 보안 정보 유지는 끈다. 암호화 파일을 다른 사용자나 PC로 복사하지 않는다. 로컬 인증 서버는 `tasks` realm을 사용한다.

## 다른 Windows PC에서 도구와 독립 데모 준비

1. .NET SDK는 `global.json`을 따른다. Windows PowerShell 5.1, PowerShell 7.4 이상과 Python 3.10 이상(`py -3`)을 준비한다. PostgreSQL 17.12, Keycloak 26.8.4, Java 21의 Windows 배포본을 각각 저장소 밖에 압축 해제한다. PostgreSQL과 Keycloak은 새 배포본을 사용한다.
2. 새 체크아웃 루트에서 아래 예시 경로를 배포본 위치로 바꾸고 검사한다. 포트가 이미 사용 중이면 기존 서비스의 소유자를 확인한다. Compose와 F5는 같은 호스트 포트를 함께 쓸 수 없다.
3. `-CheckOnly` 없이 최초 한 번 실행한다. 화면에서 새 데모 암호를 입력하고 첫 로그인에도 사용한다. `.local` 또는 같은 ID의 User Secrets가 이미 있으면 덮어쓰기를 거부한다. 기존 PC는 이 단계를 건너뛴다.

```powershell
$tools = @{
    PostgresRoot = 'D:\tools\pgsql'
    KeycloakRoot = 'D:\tools\keycloak'
    JavaHome = 'D:\tools\java'
}
./scripts/Initialize-Debug.ps1 @tools -CheckOnly
./scripts/Initialize-Debug.ps1 @tools
```

[초기화](../scripts/Initialize-Debug.ps1)는 전용 클러스터와 일반 역할 소유의 `sandbox_task_dev`를 만들고 [realm 실행기](../scripts/Start-DebugRealm.ps1)를 `.local/server.ps1`에 복사한다. 클러스터 관리자 자격과 데모 암호는 Windows 사용자 보호 저장소 형식으로 `.local`에 저장한다. 평문인 .NET User Secrets에는 **독립 데모 전용** DB 연결과 서비스 자동 기동 여부를 기록한다. 여기의 연결 문자열은 기본 F5에서 사용하지 않는다. Visual Studio의 **사용자 암호 관리**에서 다음 키를 확인할 수 있다.

```json
{
  "TaskApiLocal": {
    "ConnectionStrings": { "Tasks": "<전용 개발 DB 연결 문자열>" },
    "ManageServices": true,
    "Apm": { "Enabled": false }
  }
}
```

공용 환경과 분리된 독립 데모를 의도적으로 실행할 때만 다음 명령을 쓴다. 기본 프로필과 같은 포트를 사용하므로 동시에 실행하지 않는다.

```powershell
dotnet run --project src/TaskApi --launch-profile TaskApi -- --TaskApi:IdeLaunch=true --TaskApi:Standalone=true
```

**종료와 재시작**  Shift+F5로 API를 중지한다. 이후 F5는 기존 서비스를 재사용한다. 의존 서비스도 종료하려면 클라이언트를 닫고 `pwsh -NoProfile -File scripts/Stop-DebugServices.ps1`을 실행한다. 실행기가 기록한 PID, 시작 시각과 소유 관계가 맞을 때만 중지한다. 기록이 없는 기존 서비스와 사용 중인 포트는 그대로 둔다. Docker 시연은 [Compose 절차](../README.md#docker-compose로-실행)를 따른다.

로컬 의존 서비스를 별도로 관리하면 `ManageServices`를 `false`로 둔다. APM을 쓰려면 [APM 설정](apm.md)의 `Endpoint` 등 필요한 값을 `TaskApiLocal:Apm` 아래에 넣고 `Enabled`를 켠다. 수집기 응답은 API 준비 조건에 포함되지 않는다.

## 실행 범위와 진단

- `Debug` 빌드에서 `Development`와 프로필 인수 `--TaskApi:IdeLaunch=true`가 함께 지정된 직접 실행에만 적용한다. CLI 재현 명령은 `dotnet run --project src/TaskApi --launch-profile TaskApi`다. 셸 환경변수로 별도 실행하려면 `--no-launch-profile`을 쓴다.
- [시작 스크립트](../scripts/Start-DebugServices.ps1)는 `tasks` realm의 발급자 및 OAuth 주소를 확인한다. 로컬 PostgreSQL은 독립 데모에서만 확인하고 시작한다. API를 중지해도 의존 서비스는 재시작에 쓸 수 있도록 유지한다. 기존 포트를 임의로 해제하거나 DB를 초기화하지 않는다.
- 독립 데모에서만 API가 마이그레이션을 적용한다. 조직이 비어 있을 때만 조직 2개와 업무 1,001건을 넣는다. [준비 상태](http://localhost:18083/health/ready)가 200인지 확인한다. 실행이 안 되면 시작 프로필, DPAPI 파일, 공용 DB 연결, 로컬 포트와 `.local` 파일을 확인한다. 브라우저 주소는 등록된 `localhost`를 사용한다.
