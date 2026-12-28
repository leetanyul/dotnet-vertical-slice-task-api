# 문제 해결

| 증상 | 확인할 항목 |
|---|---|
| 기동이 오래 걸림 | 최초 Keycloak 초기화는 수십 초가 걸릴 수 있다. `docker compose ps`와 `docker compose logs --tail 50 keycloak`으로 확인한다. 원본 로그를 공유하기 전 식별자와 로그인 정보를 가린다. |
| Swagger가 로그인 후 돌아오지 않음 | `localhost` 주소와 `API_PORT`, 정확한 `/swagger/oauth2-redirect.html` 리디렉션, 브라우저 팝업 설정을 확인한다. 포트나 realm 설정을 바꾸면 `docker compose up -d --force-recreate keycloak api`로 일회성 Keycloak을 다시 만든다. |
| 401 | 토큰 유효기간 5분, 발급자 호스트·포트, `task-api` audience, access token 사용 여부와 시스템 시각을 확인한다. JWT 문자열은 로그에 남기지 않는다. |
| 403 / 404 | `guest`는 API 권한이 없다. 먼저 `GET /users/me`와 `GET /organizations`로 본인과 소속을 확인하고 조직 아래의 프로젝트 목록에서 ID를 다시 선택한다. |
| 409 | 업무를 재조회해 현재 버전을 확인한다. `already_exists`인 경우 같은 조직의 프로젝트 이름이 겹치는지 확인한다. |
| DB가 준비되지 않음 | `/health/ready`와 `docker compose ps db`를 확인한다. 초기화 SQL과 `DEMO_COUNT`는 빈 DB에만 적용된다. 기존 DB의 암호는 환경변수를 바꿔도 자동 변경되지 않는다. |
| 테스트 연결 거절 | [테스트 오버라이드](testing.md)를 적용했는지, 로컬 테스트 DB 이름이 정확한지 확인한다. 개발용 DB를 테스트 대상으로 바꾸지 않는다. |
| 개발 PC에 Docker Engine 없음 | 별도의 PostgreSQL 17과 Keycloak 26을 루프백으로 실행한다. Keycloak `data/import`에 `infra/tasks-realm.json`을 복사하고 `TASK_API_PORT=18083`, `TASK_DEMO_PASSWORD=demo-local-only`, `KC_HOSTNAME=http://localhost:18183`를 지정해 `start-dev --http-port=18183 --import-realm`으로 시작한다. 전용 DB와 역할을 준비하고 API에 `ASPNETCORE_ENVIRONMENT=Development`, `ASPNETCORE_URLS=http://127.0.0.1:18083`, `ConnectionStrings__Tasks`, `Auth__Issuer=http://localhost:18183/realms/tasks`, `Database__Migrate=true`, `Demo__Seed=true`를 지정한 뒤 `dotnet run --project src/TaskApi --no-launch-profile`를 실행한다. |
