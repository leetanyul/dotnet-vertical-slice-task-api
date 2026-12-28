# 기여 절차

1. `dotnet tool restore`와 `dotnet restore --locked-mode`로 시작한다. 패키지를 바꾸는 경우에만 `dotnet restore --force-evaluate`로 잠금 파일을 갱신하고 변경 내역과 보안 경고를 검토한다.
2. [아키텍처](docs/architecture.md)와 [코딩·API·DB 규칙](docs/conventions.md)을 확인하고 재현 가능한 실패 사례를 먼저 추가한다.
3. DB 변경은 `dotnet ef migrations add <이름> -p src/TaskApi -o Data/Migrations`로 생성한다. SQL, 외래 키, 되돌리기 비용, 기존 데이터에 미칠 영향을 검토한다.
4. `dotnet format --no-restore --exclude src/TaskApi/Data/Migrations` 후 [검증 절차](docs/testing.md)를 수행한다. 성능 변경에는 동일 데이터의 전후 계획과 측정 조건을 붙인다.
5. `feat: 프로젝트 담당자 변경 이력 추가`처럼 변경 이유가 드러나는 단위로 커밋한다. PR에는 영향 범위, 테스트 결과, 호환성, 미검증 사항을 남긴다. 실제 토큰과 요청 본문은 첨부하지 않는다.

## 커밋 메시지

`init`, `feat`, `fix`, `chore`, `docs` 중 하나를 고르고 변경 내용을 한글로 짧게 적는다. 예시는 `docs: 실행 방법 정리`다.
