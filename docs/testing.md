# 검증 절차

## .NET 도구만 필요한 검사

저장소 루트에서 .NET SDK 10.0.405로 실행한다. 로컬 도구와 NuGet 패키지는 저장소에 고정돼 있다.

```sh
dotnet tool restore
dotnet restore --locked-mode
dotnet format --no-restore --verify-no-changes --exclude src/TaskApi/Data/Migrations
dotnet build -c Release --no-restore -warnaserror
dotnet ef migrations has-pending-model-changes --no-build -c TaskDb --configuration Release -p src/TaskApi
dotnet test -c Release --no-build --filter "Category!=Integration&Category!=Performance"
dotnet publish src/TaskApi -c Release --no-build -o artifacts/publish
dotnet list package --vulnerable --include-transitive
```

## 통합과 E2E

테스트용 Compose 파일은 개발 환경에 로컬 DB 포트만 추가한다. 기본 데모 암호와 빈 테스트 DB를 가정한 PowerShell 7 명령이다. 기존 테스트 DB를 재사용할 때는 `createdb`를 건너뛴다. `.env`를 바꿨다면 같은 값을 셸에도 전달한다.

```powershell
docker compose -f compose.yaml -f infra/compose.test.yaml up -d --build --wait --wait-timeout 300
docker compose exec -T db createdb -U task_bootstrap -O tasks_local sandbox_task_test
$env:TASK_TEST_CONNECTION = 'Host=127.0.0.1;Port=15483;Database=sandbox_task_test;Username=tasks_local;Password=local-db-only'
dotnet test -c Release --no-build --settings coverage.runsettings --results-directory artifacts/results
pwsh -NoProfile -File scripts/Smoke.ps1
```

`TestHost`는 실제 Keycloak 발급 토큰과 PostgreSQL을 사용한다. DB 연결은 루프백의 `sandbox_task_test`로 제한한다. 시작 시 마이그레이션과 전용 10만 건 시드를 적용한다. 테스트용으로 생성한 조직과 이력이 남으므로 격리한 일회용 DB를 사용한다. 공개용 `sandbox_task`에는 테스트 조직을 만들지 않는다. `Smoke.ps1`은 외부 프로세스로 실행 중인 Kestrel을 읽기 전용으로 검사한다.

| 구분 | 건수 | 핵심 검사 |
|---|---:|---|
| 단위·구조 | 44 | 조직과 프로젝트 역할 조합, 승격 제한, 토큰 발급자·대상·서명·만료·알고리즘, 페이지 경계, 기능 간 참조 |
| 통합 | 34 | 라우트별 인가 메타데이터, 실제 로그인, 401·403·404, 교차 조직 조회·통계·변경·이력 차단, 권한 회수, 배정 해제, 동시 수정, FK, Swagger |
| APM 통합 | 6 | 모의 OTLP 수집기에서 HTTP·핸들러·DB 관계, 오류 분류, 비식별화, 비활성화, 샘플링 0, 수집기 장애 확인 |
| 성능 | 2 | 동일 결과 확인, 실제 SQL 횟수와 실행 계획, 최적화 전후 비교 |

장애 테스트는 두 번째 테스트 호스트에만 연결 불가능한 로컬 포트를 설정한다. `/health/ready`가 503과 일반 오류를 반환하고 생존 확인은 200을 유지해야 한다. 다른 서버를 중단하지 않는다. 동시성 검사는 같은 버전으로 두 요청을 보내 하나의 200과 하나의 409를 기대한다.

## CI와 기준선 갱신

Python 3.10 이상을 사용한다. Windows에서는 `python3` 대신 `py -3`을 사용할 수 있다.

```sh
python3 scripts/quality.py secrets
dotnet list package --vulnerable --include-transitive --no-restore --format json > artifacts/packages.json
python3 scripts/quality.py audit artifacts/packages.json
python3 scripts/quality.py contract
python3 scripts/quality.py coverage --base HEAD
```

- 계약 검사는 로컬 Swagger에서 경로, 스키마, 보안 구성과 예제를 읽고 JSON 키를 정렬한다. 로컬 Keycloak 포트 차이는 정규화한다. 최초 기준과 검토를 마친 의도적인 변경에만 `contract --update`를 사용하고 `infra/openapi.sha256.json`에서 바뀐 구역을 검토한다.
- 기존 라인 90.92%, 분기 73.57%와 개선 중 측정한 핵심 영역 95.33%, 변경 영역 96.39%를 바탕으로 최소 기준은 전체 라인 90%, 분기 73%, Features·Infrastructure 90%, 추가·수정된 실행 가능 라인 85%로 둔다. 핵심 및 변경 코드는 파일과 줄 번호의 중복을 합친다. PR은 대상 커밋, push는 직전 커밋과 비교한다. 첫 push는 전체 실행 가능 라인을 기준으로 삼는다. Release에 없는 F5 전용 코드와 실행 줄이 없는 변경은 이 수치에 잡히지 않는다.
- `MigrationTests`는 전용 DB 안에서 매번 다른 스키마를 만들고 빈 상태 및 최초 스키마에 합성 조직이 있는 상태에서 최신 버전 적용과 데이터 보존을 검증한다. 현재는 마이그레이션이 하나라 기존 스키마 검사는 재적용 시 변경이 없다는 검증이다.
- 비밀정보 검사는 추적 파일과 Git 제외 대상이 아닌 파일에서 토큰, 개인키, 장기 암호 형태를 확인하고 경로만 출력한다. 모든 종류의 비밀이나 과거 이력을 식별하지는 않는다. 의존성 보고서는 직접·전이 패키지를 모두 확인한다.

## 로컬 결과

Windows x64에서 .NET 10, PostgreSQL 17.12와 Keycloak 26.8.4를 사용했다. Release 86건과 Debug 단위·구조 52건이 통과했다. Debug에서는 위 표의 44건에 F5 개발 DB 설정 검사 8건이 추가된다. Release 기준 전체 라인 899/937(95.94%), 분기 499/589(84.71%)를 실행했다. 핵심 영역은 95.50%, 검증 시점의 HEAD 대비 변경 영역은 96.57%였다. API 어셈블리의 EF 마이그레이션·스냅샷과 설계용 팩터리는 기존 `coverage.runsettings`에서 제외한다. [잠금 비교](performance.md#프로젝트-동시-쓰기)와 [APM 검증](apm.md)은 개별 절차를 따른다.

Kestrel HTTP 검사 7건과 OpenAPI 16개 경로·40개 계약 구역, 의존성 취약점 검사, EF 모델 일치 검사를 통과했다. Windows 새 환경은 별도 복사본, 대체 포트와 격리한 사용자 설정으로 설치, 재시작, PKCE 로그인 및 종료를 검증했다. 기존 설정이 준비된 Windows PC에서는 Visual Studio F5 실행과 재실행, Swagger PKCE 로그인과 업무 저장 후 재조회를 확인했다. 위 자동 테스트는 별도 로컬 PostgreSQL과 Keycloak에서 실행했으며 Docker와 원격 CI 결과를 포함하지 않는다.
