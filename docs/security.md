# 인증, 인가 및 운영 설정

## 로그인 경계

개발용 Keycloak realm `tasks`는 공개 클라이언트 `task-swagger`의 Authorization Code 흐름과 PKCE S256을 사용한다. 비밀번호 그랜트와 implicit 흐름은 비활성화했다. 로그인 도우미는 로컬 realm에서만 폼을 제출하고 state, 리디렉션 경로, 코드 유무를 확인한다. 브라우저와 동일한 클라이언트와 리디렉션 주소를 사용한다. 운영 인증 자동화 용도가 아니다.

API는 Keycloak의 OIDC 메타데이터와 공개키로 RS256 서명, 발급자, audience, 만료 및 유효 시작 시각을 검사한다. 시계 오차는 10초다. `typ=Bearer`, 비어 있지 않은 `sub`와 `task_roles`의 `task-user`가 필요하다. 전체 API에 기본 및 대체 정책을 적용한다. 공개 경로는 `/health/live`, `/health/ready`와 Development의 `/swagger` 하위 UI·정의 파일이다.

Compose에서는 공개 발급자가 `http://localhost:18183/realms/tasks`이고 내부 메타데이터 주소는 `http://keycloak:8080/realms/tasks/.well-known/openid-configuration`이다. Keycloak의 동적 백채널로 내부 JWKS URL을 사용한다. 서명 검증과 발급자 고정은 개발 환경에서도 적용한다.

## 권한 규칙

- Owner는 조직 삭제와 Admin 지정을 할 수 있다. Admin은 Member와 Viewer의 조직 자격을 관리할 수 있다. Owner와 Admin은 모든 소속 프로젝트를 관리한다.
- Member와 Viewer는 별도의 프로젝트 자격이 필요하다. 두 역할이 모두 Member일 때 작성 가능하다. 조직 또는 프로젝트 역할 중 하나라도 Viewer면 읽기만 허용한다.
- 조직·프로젝트 권한은 요청마다 DB에서 읽는다. 자격 회수 후 시작한 요청은 같은 JWT를 제시해도 차단한다. Keycloak 계정 비활성화나 realm 역할 변경은 이미 발급한 JWT의 유효기간 동안 즉시 반영되지 않을 수 있다.
- 조직 밖, 프로젝트 자격 없음, 다른 상위 경로와 조합한 ID는 공통 404로 응답한다. 볼 수 있는 리소스의 금지된 동작은 403이다. 범위 필터와 DB 복합 FK를 함께 사용한다. DB 자체의 행 수준 보안은 적용하지 않았다.

로그에는 경로 템플릿, 메서드, 상태, 소요 시간, 추적 ID와 오류 종류를 남긴다. [APM](apm.md)을 켜면 요청 스팬 ID도 기록한다. 원본 URL, 쿼리, 본문, 토큰과 연결 문자열은 기록하지 않는다. 감사 테이블에는 업무상 필요한 내부 ID가 있으므로 별도 접근 통제와 보존 기한이 필요하다.

## 외부 환경 연결

개발용 Compose와 분리해 게시된 API 프로세스에 아래 값을 환경변수 또는 비밀 저장소로 주입한다. 운영 DB에서 데모 시드와 장애·성능 테스트를 실행하지 않는다.

| 변수 | 설정 |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ConnectionStrings__Tasks` | TLS 인증서 검증을 켜고 DML 권한만 부여한 PostgreSQL 계정 |
| `Auth__Issuer` | 외부 Keycloak realm의 고정 HTTPS URL |
| `Auth__Audience` | 기본 `task-api`, 실제 access token audience와 일치 |
| `Auth__MetadataAddress` | 필요할 때만 신뢰할 수 있는 별도 HTTPS discovery 주소 |
| `Database__Migrate` / `Demo__Seed` | 모두 `false`가 기본값 |

운영자는 마이그레이션 계정으로 사전에 스키마를 적용한다. 개발 환경도 초기화 전용 계정과 스키마를 생성할 수 있는 일반 API 계정을 구분한다. 운영 Keycloak에서는 동일한 권한 매핑을 별도 생성하고 신규 사용자는 `PUT /api/v1/users/me`로 프로필을 등록한다. 발급자 하나에 DB 하나를 대응한다. 발급자를 교체한다면 기존 subject의 소유권을 먼저 검증해 매핑을 이관한다.

참고 자료는 [ASP.NET Core JWT Bearer](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-jwt-bearer-authentication?view=aspnetcore-10.0), [Keycloak 호스트와 백채널](https://www.keycloak.org/server/hostname), [realm import](https://www.keycloak.org/server/importExport), [OAuth 보안 권고 RFC 9700](https://www.rfc-editor.org/rfc/rfc9700.html)이다.
