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

`TestHost`는 실제 Keycloak 발급 토큰과 PostgreSQL을 사용한다. DB 연결은 루프백의 `sandbox_task_test`로 제한한다. 시작 시 마이그레이션과 전용 10만 건 시드를 적용한다. 테스트에서 생성한 조직은 논리 삭제하므로 반복 실행하면 이력이 남는다. 공개용 `sandbox_task`에는 테스트 조직을 만들지 않는다. `Smoke.ps1`은 외부 프로세스로 실행 중인 Kestrel을 읽기 전용으로 검사한다.

| 구분 | 건수 | 핵심 검사 |
|---|---:|---|
| 단위·구조 | 27 | 조직과 프로젝트 역할 조합, 승격 제한, 토큰 발급자·대상·서명·만료·알고리즘, 페이지 경계, 기능 간 참조 |
| 통합 | 21 | 라우트별 인가 메타데이터, 실제 로그인, 401·403·404, 교차 조직 조회·통계·변경·이력 차단, 권한 회수, 배정 해제, 동시 수정, FK, Swagger |
| 성능 | 1 | 동일 결과 확인, 실제 SQL 횟수와 실행 계획, 최적화 전후 비교 |

장애 테스트는 두 번째 테스트 호스트에만 연결 불가능한 로컬 포트를 설정한다. `/health/ready`가 503과 일반 오류를 반환하고 생존 확인은 200을 유지해야 한다. 다른 서버를 중단하지 않는다. 동시성 검사는 같은 버전으로 두 요청을 보내 하나의 200과 하나의 409를 기대한다.

## 로컬 결과

Windows x64, .NET 10.0.16, PostgreSQL 17.12, Keycloak 26.8.4에서 Release 빌드는 경고 0건, 오류 0건이었다. 49건 모두 통과했고 Cobertura에서 줄 613/673, 분기 204/278을 실행했다. `coverage.runsettings`는 API 어셈블리에서 EF 마이그레이션·스냅샷과 설계용 팩터리를 제외한다. 프로덕션 구성 분기와 일부 예외 경로에는 추가 테스트 여지가 있다. [부하와 쿼리 검증](performance.md)은 별도로 수행했다.

실제 서버 HTTP 검사 7건, 의존성 취약점 검사, EF 모델 변경 검사와 Compose 기본·테스트 구성 검사가 통과했다. Docker Engine이 없는 PC에서 별도 설치한 PostgreSQL과 Keycloak으로 검사했다. 컨테이너 기동 및 원격 CI 실행 결과는 확인하지 못했다.
