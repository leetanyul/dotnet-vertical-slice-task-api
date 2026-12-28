# Elastic APM에서 업무 요청 따라가기

기본값은 꺼짐이다. [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/exporters/)의 OTLP/HTTP Protobuf 방식으로 [Elastic APM Server](https://www.elastic.co/guide/en/observability/8.15/apm-open-telemetry-direct.html)에 트레이스와 지표를 보낸다. 같은 프로세스에 Elastic 에이전트나 자동 계측을 추가하지 않는다.

## 설정과 실행

| 환경변수 | 기본값 | 의미 |
|---|---|---|
| `Apm__Enabled` | `false` | `true`일 때만 제공자와 내보내기 큐 생성 |
| `Apm__Endpoint` | 없음 | 원점 URL. 앱이 `/v1/traces`와 `/v1/metrics`를 붙인다. 경로, 사용자 정보, 쿼리와 조각은 허용하지 않는다. |
| `Apm__Authorization` | 비어 있음 | 수집기가 요구할 때만 비밀 저장소에서 `Bearer` 또는 `ApiKey` 전체 헤더 값 주입 |
| `Apm__ServiceName` | `dotnet-vertical-slice-task-api` | 업무 서비스명 |
| `Apm__Environment` | `local` | Kibana의 환경 필터 |
| `Apm__ServiceVersion` | `1.0.0` | 배포물 버전 |
| `Apm__SampleRate` | `1.0` | 추적 ID 기준 0~1. 0은 전송하지 않고 1은 모든 대상 요청을 선택한다. |

인증이 필요한 외부 수집기에는 HTTPS를 사용한다. HTTP는 루프백과 Development의 무인증 개발 수집기에서만 허용한다. 인증 정보와 사내 주소를 추적 파일이나 셸 이력에 남기지 않는다. 잘못된 설정은 시작할 때 거부한다.

**로컬 프로세스**는 [DB와 Keycloak](troubleshooting.md)을 준비한 뒤 같은 셸에서 실행한다. 아래 주소는 예시다. 실제 값은 비공개 환경에서 주입한다.

```powershell
$env:Apm__Enabled = 'true'
$env:Apm__Endpoint = 'https://apm.example.invalid:8200'
$env:Apm__SampleRate = '1'
dotnet run -c Release --project src/TaskApi --no-launch-profile
```

**Docker Compose**는 [.env.example](../.env.example)을 Git에서 제외된 `.env`로 복사하고 위 항목을 바꾼 뒤 `docker compose up --build -d --wait`를 실행한다. 컨테이너에서 접근 가능한 수집기 주소를 사용한다. `localhost`는 해당 컨테이너 자신이다. 호스트에서 직접 시작한 .NET은 Compose의 `.env`를 자동으로 읽지 않는다. 끄려면 `Apm__Enabled=false`를 설정하고 해당 API를 다시 기동한다. 비밀값이 적용된 `docker compose config` 출력은 공유하지 않는다. 구문 검증에는 `--quiet`를 사용한다.

## 트레이스 찾기

1. [README의 로그인 예시](../README.md)에서 `$headers`와 `$project`를 만든다. 데모 계정으로 아래 목록 요청을 실행한다.
2. Kibana **Observability → APM → Traces**에서 최근 15분, 환경 `local`을 선택한다. 아래에서 출력되는 KQL 한 줄을 검색한다.
3. GET 트랜잭션의 **Trace sample**에서 `Tasks.List` 아래 `PostgreSQL SELECT`를 확인한다. 서비스의 **Transactions** 화면에서는 라우트별 처리량과 응답시간을 본다. 같은 추적 ID가 구조화 로그의 `TraceId`와 오류 응답의 `traceId`에도 남는다.

```powershell
$response = Invoke-WebRequest "$project/tasks?pageSize=5" -Headers $headers
$trace = $response.Headers['X-Trace-Id'][0]
'trace.id : "' + $trace + '"'
```

## 동시성 지표

애플리케이션에서 OTLP/HTTP로 5초마다 델타를 전송한다. `Enabled=false` 또는 `SampleRate=0`이면 전송하지 않는다. 0보다 큰 샘플 비율은 trace에만 적용한다. 중간 수집 실패 시 지표 일부가 빠질 수 있다.

| 지표 | 조회와 해석 |
|---|---|
| `task.lock.duration` | ms 히스토그램의 p95를 `scope`(organization, project)로 비교한다. 잠금 SQL의 전체 시간으로 순수 대기와 왕복을 포함한다. |
| `task.version.conflicts` | `stale_version`만 구간별 합산한다. 이름 중복 등의 다른 409는 포함하지 않는다. |
| `task.access.denied` | 403만 합산한다. 조직 간 존재 여부를 숨기는 404는 포함하지 않는다. |

Kibana Discover에서 `metrics-apm*` 데이터 뷰, 최근 15분, `service.name : "dotnet-vertical-slice-task-api"`로 범위를 좁힌 뒤 위 필드 이름을 검색한다. 같은 기간의 trace는 `X-Trace-Id`로 확인한다. 서버 스팬에는 `task.outcome`의 `denied` 또는 `stale_version`과 잠금에 성공한 경우 `task.lock.duration_ms`가 기록된다. 사용자·조직·업무 ID를 지표 차원에 두지 않는다.

`dotnet test -c Release --filter FullyQualifiedName~ForbiddenAndStaleVersionAreNormalHttpResponses`는 로컬 OTLP 수신 데이터를 역직렬화해 두 카운터가 각각 1, 잠금 관측값이 3인지 검증한다. 별도의 실수집 검증에서 합성 요청에 대한 실제 수집기의 두 엔드포인트가 HTTP 200을 반환하고 전송 내용에 세 지표와 거절·충돌 trace가 있는지 확인했다. 이번에 새로 추가한 지표의 Kibana 인덱싱과 화면 조회는 확인하지 못했다.

## 수집 경계와 재현

- `/api/v1`에 매칭된 경로의 메서드·템플릿, 응답 코드와 시간, 업무 핸들러 이름, EF Core 비동기 DB 명령의 종류와 실행 시간을 보낸다. 자격 검사 SQL은 요청 아래, 업무 SQL은 해당 핸들러 아래에 표시된다. `SAVE`는 SaveChanges 명령을 뜻한다. DB 시간은 명령 실행 구간이며 결과를 모두 읽고 직렬화하는 시간은 상위 스팬에 포함된다.
- URI 원문, 식별자, 사용자 정보, 요청 헤더·본문, SQL과 바인드 값, DB 접속 정보는 스팬에 추가하지 않는다. 수집기 인증값은 전송용 헤더에만 사용한다. 403·409는 HTTP 상태로 남긴다. 서버 예외는 유형과 고정 메시지만 기록한다. 지연과 처리량은 수집된 표본 기준이며 샘플링이나 전송 실패가 있으면 실제 요청 수와 다를 수 있다.
- 전송 큐는 최대 2,048개, 배치는 최대 256개, 전송 제한은 1.5초다. 업무 요청은 수집기 응답을 기다리지 않는다. 장애나 큐 포화 시 스팬이 유실될 수 있다. 상태 검사와 Swagger는 수집하지 않는다.
- [격리 테스트 환경](testing.md)에서 `dotnet test -c Release --filter FullyQualifiedName~ApmTests`를 실행한다. 루프백 모의 수집기가 실제 Protobuf를 읽어 스팬 관계, 민감정보 유출, 비활성화, 샘플링 0, 403·409와 500을 검사한다. 수집기 연결 실패 시 쓰기와 읽기도 확인한다. 테스트 호스트는 공용 수집기를 사용하지 않는다.
- 실제 Elastic 8.15.3에서 전용 DB의 합성 업무 생성·목록·단건·상태 변경과 거부 응답 403·409의 추적 ID 6개를 대조했다. 서버 예외는 로컬 검증에서만 주입했다.
