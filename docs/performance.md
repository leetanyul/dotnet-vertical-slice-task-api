# 10만 건 업무 조회 실험

## 질문

진행 중인 업무의 최신 25건과 담당자 표시명을 보여줄 때 지연이 어디서 발생하는가. [측정 코드](../tests/TaskApi.Tests/QueryBenchmarks.cs)는 10만 건이 있는 North / Atlas에서 `InProgress` 1만 건을 대상으로 한다. 다음 페이지 존재 여부를 위해 한 건을 더 읽는다. 모든 단계에서 반환한 DTO 26개가 동일한지 검증한다.

Windows x64, .NET 10.0.16 Release, PostgreSQL 17.12 루프백에서 측정했다. `dotnet test -c Release --no-build --filter Category=Performance --logger "console;verbosity=detailed"`를 [전용 환경](testing.md)에서 실행하면 측정값과 `EXPLAIN (ANALYZE, BUFFERS)`가 출력된다. 커버리지 수집은 끈다.

### EF Core 조회만 측정

각 방식별 예열 3회 뒤 순차 30회 측정했다. 정렬된 표본 중 15번째와 29번째 시간을 사용했다. `DbCommandInterceptor`에서 읽기 명령을 센다. DB 접속은 유지하고 인증·인가와 HTTP 직렬화 시간은 제외했다.

| 방식 | SQL 실행 횟수 | p50 | p95 | 업무 테이블 접근 |
|---|---:|---:|---:|---|
| 엔티티 로드 후 행마다 담당자 조회 | 27 | 30.571ms | 34.532ms | 순차 스캔과 상위 N건 정렬 |
| 단일 DTO 프로젝션 | 1 | 15.729ms | 18.360ms | 순차 스캔과 상위 N건 정렬 |
| 프로젝션과 복합 인덱스 | 1 | 0.923ms | 1.327ms | 역방향 인덱스 스캔 |

기준선은 테스트에서만 구성한 N+1 예시다. 같은 세션의 임시 테이블에 업무 데이터를 복사하고 `ANALYZE`를 실행한다. 처음 두 단계에는 인덱스가 없다. 마지막 단계에서 실제 모델과 같은 `(organization_id, project_id, state, created_at, id)` 인덱스를 임시 테이블에 생성한다. 종료 시 전체 트랜잭션을 롤백한다.

### 계획 해석

[실제 계획 원문](query-plans.txt)에서 프로젝션만 적용한 경우 업무 테이블 로컬 버퍼 1,664개를 읽었다. 조건에 맞는 1만 행에서 상위 26건을 정렬했다. 인덱스 추가 후 `Index Scan Backward using ix_work_items_state_page`가 26행에서 멈췄고 로컬 버퍼 8개를 적중했다. 단일 실행의 서버 시간은 14.957ms와 0.088ms였다. 첫 기준선의 계획에는 후속 담당자 SQL 26회의 비용이 포함되지 않는다.

복합 인덱스의 앞 세 컬럼은 동등 조건이고 나머지는 정렬 순서다. 상태 필터가 없는 최신순 페이지에는 별도의 `(organization_id, project_id, created_at, id)` 인덱스를 둔다. 인덱스가 늘어나는 만큼 저장 공간과 쓰기 비용이 증가한다. 제목 부분 검색과 큰 OFFSET은 이 실험의 이득을 그대로 기대할 수 없다.

## HTTP 부하

데모 DB 최초 기동 전에 `DEMO_COUNT=100000`을 설정한다. 기존 볼륨을 지우는 대신 새 Compose 프로젝트 이름과 비어 있는 호스트 포트를 선택할 수 있다. 기본 시연 포트를 사용한다면 [로드 스크립트](../scripts/load.js)를 아래와 같이 실행한다.

```powershell
$env:TASK_TOKEN = dotnet run --file scripts/Login.cs carol
k6 run scripts/load.js
Remove-Item Env:TASK_TOKEN
```

Kestrel 직접 실행, 실제 Keycloak 토큰, PostgreSQL 10만 건에서 예열 요청 1회 후 k6 2.4.0의 가상 사용자 5명이 30초 동안 각 요청 후 50ms 쉬었다. 응답 상태, 25건의 상태 값, 추적 헤더를 검사했다.

| 요청 | 실패 | 초당 처리 | 평균 | 중앙값 | p95 | 최대 |
|---:|---:|---:|---:|---:|---:|---:|
| 2,724 | 0 | 90.71 | 4.49ms | 3.61ms | 5.72ms | 389.24ms |

조회 본문 1회 외에 자격과 프로젝트 확인이 있다. 토큰 발급은 측정 전에 수행했다. 시드 담당자가 한 명이고, 데이터 분포가 규칙적이며, 로컬 네트워크에서 같은 페이지를 반복했다. 표본이 적고 실행 순서와 캐시의 영향을 분리하지 않았다. 최대 처리량, WAN 지연, 혼합 쓰기, 장시간 부하와 컨테이너 성능은 이 수치로 추정하지 않는다.
