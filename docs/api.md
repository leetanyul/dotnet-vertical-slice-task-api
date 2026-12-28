# 조직과 프로젝트의 업무 관리 API

[README](../README.md) · [Swagger 열기](http://localhost:18083/swagger/index.html) · [Visual Studio 실행](visual-studio.md) · [권한 규칙](security.md)

조직은 사람과 권한을 관리하고, 프로젝트는 업무와 담당자를 관리한다. 업무를 변경할 때마다 서버가 현재 권한과 업무 버전을 확인한다.

[처음 호출하기](#처음-호출하기) · [내 프로필](#내-프로필) · [조직](#조직) · [프로젝트](#프로젝트) · [구성원](#구성원) · [업무](#업무) · [이력과 통계](#이력과-통계) · [오류 확인](#오류-확인)

## 처음 호출하기

[Swagger](http://localhost:18083/swagger/index.html)에서 **Authorize → openid → Authorize**를 선택하고 [데모 사용자](../README.md#swagger로-업무-생성과-변경-확인)로 로그인한다. 기본 시드에서 `alice`는 North 조직의 Owner다.

| 순서 | Swagger에서 선택할 작업 | 다음 단계에 쓸 값 |
|---|---|---|
| 1 | Users에서 내 프로필 조회 | `id`는 사용자 ID다. |
| 2 | Organizations에서 조직 목록 조회 | North의 `id`를 `organizationId`에 넣는다. |
| 3 | Projects에서 해당 조직의 프로젝트 목록 조회 | Atlas의 `id`를 `projectId`에 넣는다. |
| 4 | Tasks에서 업무 생성 | 본문에 `{"title":"환불 내역 확인"}`을 넣고 응답의 `id`와 `version`을 보관한다. |
| 5 | Tasks에서 업무 상태 변경 | `taskId`에 업무 ID를 넣고 `{"state":"InProgress","version":1}`의 숫자를 실제 버전으로 바꾼다. |
| 6 | History에서 해당 업무 이력 조회 | 방금 바꾼 상태와 변경한 사용자를 확인한다. |

> 조직 목록 조회에는 ID가 필요 없다. Swagger가 `organizationId`를 요구하면 단건 조회나 조직 하위 경로를 선택했는지 확인한다.

### 경로 읽는 법

아래 표는 `/api/v1` 뒤에 붙는 경로를 표시한다. 긴 주소는 다음 두 부분을 줄여 쓴다. Swagger에서는 중괄호 안의 이름과 같은 입력란에 UUID만 넣는다.

| 표기 | 실제 경로 |
|---|---|
| `O` | `/organizations/{organizationId}` |
| `P` | `/organizations/{organizationId}/projects/{projectId}` |

예를 들어 `GET P/tasks`의 전체 주소는 `GET /api/v1/organizations/{organizationId}/projects/{projectId}/tasks`다.

### 권한 읽는 법

- **관리**는 조직의 `Owner` 또는 `Admin` 권한이다. 두 역할은 소속 프로젝트 전체를 관리한다.
- **읽기**는 관리자 또는 해당 프로젝트에 등록된 구성원에게 허용된다.
- **쓰기**는 관리자 또는 조직과 프로젝트 양쪽 모두 `Member`인 사용자에게 허용된다. 어느 한쪽이라도 `Viewer`이면 업무를 변경할 수 없다.

## 내 프로필

| 메서드와 경로 | 하는 일 | 입력과 결과 |
|---|---|---|
| `GET /users/me` | 로그인한 사용자와 연결된 프로필을 조회한다. | `200` 사용자 ID와 표시 이름. 아직 등록하지 않았으면 `404` |
| `PUT /users/me` | 첫 프로필을 만들거나 표시 이름을 변경한다. | `{"displayName":"개발 담당자"}`, 1~60자 → `200` 프로필 |

## 조직

| 메서드와 경로 | 하는 일 | 권한과 결과 |
|---|---|---|
| `GET /organizations` | 내가 속한 조직과 내 역할을 이름순으로 조회한다. | 로그인 → `200` 조직 배열 |
| `POST /organizations` | 조직을 만들고 요청자를 소유자로 등록한다. | 프로필 등록 후 `{"name":"운영팀"}` → `201` |
| `GET O` | 특정 조직의 이름과 내 역할을 확인한다. | 조직 구성원 → `200` |
| `PUT O` | 조직 이름을 바꾼다. 같은 이름이면 변경 이력을 추가하지 않는다. | 관리, `{"name":"서비스 운영팀"}` → `204` |
| `DELETE O` | 조직을 논리 삭제한다. 이후 일반 목록과 하위 경로에서 접근할 수 없다. | Owner만 → `204` |

## 프로젝트

| 메서드와 경로 | 하는 일 | 권한과 결과 |
|---|---|---|
| `GET O/projects` | 조직 안에서 내가 열람할 수 있는 프로젝트를 찾는다. | 조직 구성원 → `200` ID와 이름 배열 |
| `POST O/projects` | 선택한 조직에 새 프로젝트를 만든다. | 관리, `{"name":"정산 개선"}` → `201` |
| `GET P` | 조직과 프로젝트 ID가 가리키는 프로젝트를 조회한다. | 읽기 → `200` |
| `PUT P` | 프로젝트 이름을 변경한다. 공백 정리 후 같은 이름이면 이력을 남기지 않는다. | 관리, `{"name":"정산 자동화"}` → `204` |
| `DELETE P` | 프로젝트를 보관 처리해 일반 조회 대상에서 제외한다. | 관리 → `204` |

조직명과 프로젝트명은 각각 1~100자다. 생성 응답의 `Location` 헤더로 단건 조회 경로를 확인할 수 있다.

## 구성원

`userId`에는 사용자 프로필의 `id`를 쓴다. 먼저 조직에 등록한 뒤 필요한 프로젝트에 역할을 지정한다.

| 메서드와 경로 | 하는 일 | 권한과 결과 |
|---|---|---|
| `GET O/members` | 조직 구성원의 사용자 ID, 표시 이름, 조직 역할을 조회한다. | 관리 → `200` |
| `PUT O/members/{userId}` | 사용자를 조직에 추가하거나 조직 역할을 바꾼다. | 관리, `{"role":"Member"}` → `204` |
| `DELETE O/members/{userId}` | 조직 자격을 회수하고 조직 내 해당 사용자의 업무 배정을 해제한다. | 관리 → `204` |
| `GET P/members` | 프로젝트에 직접 등록된 사람을 조회한다. 담당자 후보를 찾을 때 사용한다. | 읽기 → `200` |
| `PUT P/members/{userId}` | 기존 조직 구성원에게 프로젝트 역할을 부여하거나 변경한다. | 관리, `Member` 또는 `Viewer` → `204` |
| `DELETE P/members/{userId}` | 이 프로젝트의 역할과 업무 배정을 해제한다. 조직 소속은 유지한다. | 관리 → `204` |

조직 역할은 `Viewer`, `Member`, `Admin`을 지정할 수 있다. Admin 부여와 회수는 Owner만 가능하다. 구성원 API로 Owner를 지정하거나 제거할 수 없다. 역할 변경은 다음 요청부터 반영된다.

## 업무

| 메서드와 경로 | 하는 일 | 권한과 결과 |
|---|---|---|
| `GET P/tasks` | 제목·상태·담당자로 업무를 검색한다. | 읽기 → `200`, `items`와 다음 페이지 여부 `hasMore` |
| `POST P/tasks` | 제목으로 새 업무를 등록한다. | 쓰기, `{"title":"환불 내역 확인"}` 1~160자 → `201`, `id`와 `version` |
| `GET P/tasks/{taskId}` | 제목, 상태, 담당자, 생성·수정 시각과 최신 버전을 조회한다. | 읽기 → `200` |
| `PUT P/tasks/{taskId}/assignee` | 프로젝트 구성원을 배정하거나 기존 담당자를 해제한다. | 쓰기, `assigneeId`와 `version` → `200`, ID와 버전 |
| `PUT P/tasks/{taskId}/state` | 업무를 `Todo`, `InProgress`, `Done` 중 하나로 변경한다. | 쓰기, `state`와 `version` → `200`, ID와 버전 |

**검색 예시**　`?state=InProgress&sort=oldest&page=1&pageSize=25`

`search`는 제목 부분 일치로 최대 80자, `assigneeId`는 사용자 UUID다. `sort`는 `newest`(기본), `oldest`, `title` 중 하나다. `page`는 1~10000, `pageSize`는 1~100이며 기본 25다.

**담당자 해제 예시**　`{"assigneeId":null,"version":2}`

담당자를 해제할 때도 `assigneeId` 필드를 포함한다. 변경할 때마다 직전 응답의 버전을 사용한다. 현재 버전으로 같은 값을 다시 보내면 버전과 이력이 유지된다.

## 이력과 통계

| 메서드와 경로 | 하는 일 | 권한과 결과 |
|---|---|---|
| `GET P/statistics` | 프로젝트 업무를 상태별로 집계한다. 업무가 있는 상태만 반환한다. | 읽기 → `200`, `state`와 `count` 배열 |
| `GET P/tasks/{taskId}/history` | 한 업무의 변경자와 변경 전후 값을 추적한다. | 읽기 → `200`, 이력이 없으면 빈 배열 |
| `GET O/audit-events` | 조직 안에서 발생한 구성원·프로젝트·업무 변경을 함께 감사한다. | 관리 → `200`, 행위자와 대상별 이벤트 |

두 이력 API는 최신순으로 한 페이지에 50건을 반환한다. `page`는 1부터 시작하며 최대 10000이다.

## 오류 확인

| 응답 | 확인할 내용 |
|---|---|
| `400 validation_failed` | `fields`에서 입력 오류를 확인한다. 역할과 상태는 문자열로 보낸다. |
| `401` / `403` | 로그인 상태를 확인한 뒤 조직 역할과 프로젝트 역할을 함께 확인한다. |
| `404 resource_not_found` | 조직·프로젝트·업무가 같은 경로에 속하는지, 현재 사용자에게 보이는지 확인한다. |
| `409 profile_required` | 내 프로필을 먼저 저장한 뒤 조직을 만든다. |
| `409 stale_version` | 업무를 다시 조회하고 다른 사용자의 변경 내용을 검토한 뒤 새 버전으로 요청한다. |

**상태 확인**　인증 없이 `GET /health/live`로 프로세스 응답을, `GET /health/ready`로 DB 조회 가능 여부를 확인한다. 정상 응답은 각각 `200`이다.

[상세 입력 규칙과 오류 코드](conventions.md) · [권한 회수 테스트](testing.md) · [장애 확인](troubleshooting.md)
