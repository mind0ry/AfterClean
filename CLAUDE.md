# AfterClean — project instructions

## Mission
사용자가 직접 실행해 성공적으로 설치한 다운로드 설치 파일과, 사용자가 직접 압축을 풀어 전체가 정상 해제된 다운로드 압축 파일만 대상으로 휴지통 이동을 제안하는 Windows 트레이 앱을 만든다. 설치나 압축 해제를 대신 수행하지 않는다. 한국어·영어 UI, Windows 11 x64, .NET 10 LTS, WinForms, xUnit. 로컬 전용, 표준 사용자, 저자원 우선.

## Read first
작업 전 `docs/PRODUCT.md`, `docs/ARCHITECTURE.md`, `docs/DETECTION.md`, `docs/SAFETY.md`, `docs/TEST_PLAN.md`, `docs/RELEASE.md`, `state/TASKS.md`, `state/PROGRESS.md`를 읽는다. 불일치 시 SAFETY > DETECTION > PRODUCT > 기타. 설계 변경은 `state/DECISIONS.md`에 근거를 남긴다.

## Non-negotiable
- 파일명, 확장자, 프로세스 종료, 종료코드 0, 시간 근접성만으로 성공 확정 금지. EXE는 감시 폴더의 그 파일이 실행되는 동안 `설치된 앱` 목록에 맞는 항목이 새로 생기거나 버전이 바뀌고, 설치 프로세스가 모두 끝났고, 종료코드·재시작 대기·동시 설치에 모순이 없을 때만 `설치된 것으로 보임`으로 제안하며 완료라고 쓰지 않는다. 서로 다른 앱이나 다른 사용자의 설치와 잘못 연결하지 않는다.
- 실패, 취소, 재부팅 필요, 포터블, 출처·신원·설치 연계 불확실, 접근 거부는 보존한다. 증거 부족은 정상적인 Unknown 상태다.
- 압축 파일은 목록의 모든 항목이 해제 경로에 같은 크기와 CRC로 존재함을 확인한 경우에만 성공이다. 실패, 취소, 부분 해제, 암호화 목록, 분할 압축, 해제 경로 불명은 보존한다.
- 설치 감지와 압축 감지는 서로 참조하지 않는 별도 모듈이다. 후보 상태, 알림, 승인, 휴지통 이동은 공용 모듈 하나만 쓴다.
- 사용자 클릭 전 삭제/이동 없음. 클릭 후에도 동일 파일인지 다시 검증한다. 휴지통 API가 실패하면 보존하고 알림; 영구 삭제 대체 금지.
- 압축 파일과 해제 경로는 감시 폴더(기본 다운로드·바탕 화면·문서, 사용자가 추가 가능) 안만, MSI는 내장 고정 NTFS 드라이브의 어느 위치든 대상으로 한다. 감시 폴더 밖의 MSI는 사용자가 탐색기에서 직접 연 경우만 인정한다. 드라이브 전체 감시 금지. Windows·프로그램·앱 데이터 폴더, 설치 캐시, 다른 사용자 폴더, 링크·reparse point 경로, UNC/USB/지원되지 않는 볼륨은 제외한다. 다른 사용자 프로세스나 파일 감시 금지.
- 실제 PC의 설치·삭제·레지스트리 변경, 자동 시작 등록, 외부 다운로드 설치 실행을 테스트 목적으로 자동 수행하지 않는다. 테스트는 가짜 어댑터와 임시 디렉터리 사용. 실제 Windows 수동 검증은 사용자 승인 필요.
- EXE 감지를 위해 현재 세션의 프로세스 번호와 시작 시각을 주기적으로 보고, 새 프로세스의 실행 파일 경로만 확인한다. 감시 폴더의 EXE와 그 하위 프로세스가 아니면 저장하지 않는다.
- `Win32_Product` 조회, 전체 프로세스 명령줄 지속 수집, 관리자 권한 요청, 비밀정보/원격 텔레메트리 금지. 프로젝트 범위 밖 수정 금지.
- 무조건 성공 처리, 테스트 삭제/약화, 실패 무시, 허위 로그, 검증 스크립트 우회 금지.

## macOS version
사용자 요청(2026-12-31)으로 추가했다. 압축 파일(ZIP, RAR, 7Z)만 다루고 설치 파일(DMG, PKG 포함)은 다루지 않는다. 판단·승인·상태는 Core를 그대로 쓰고 `src/AfterClean.Mac`에 맥 어댑터와 화면만 둔다. 위 원칙은 그대로 적용하며, 맥에서만 다른 점은 `docs/DETECTION.md`와 `docs/SAFETY.md`의 macOS 절을 따른다. 자동 검증은 `scripts/verify-mac.sh`, 산출물은 `scripts/publish-mac.sh`. Core를 바꾸면 Windows의 `scripts/verify.ps1`도 다시 통과해야 한다.

## Engineering loop
한 번에 하나의 작은 작업. Plan → 구현/테스트 → `scripts/verify.ps1` → 실패 원인 수정 → 독립 리뷰(안전 경계 변경 시) → 상태 기록 → 다음 작업. 초기 부트스트랩 이전에는 검증 실패가 예상되므로 T01에서 해결한다. 동일 실패 3회, 전체 20턴, 권한/Windows 환경 부족, 사용자의 중단 요청 중 하나면 중단한다. 테스트 통과를 위해 요구사항을 완화하지 않는다. 기존 작업을 덮어쓰거나 자동 커밋하지 않는다.

## Repository contract
- `AfterClean.sln` (고전 .sln 형식), `src/AfterClean.Core`, `src/AfterClean.Windows`, `src/AfterClean.App`, `tests/AfterClean.Core.Tests`
- Core는 net10.0, Windows/App은 net10.0-windows. Core에 Windows API 참조 금지.
- 맥: `src/AfterClean.Mac`(net10.0, 화면은 Swift), `tests/AfterClean.Mac.Tests`. `AfterClean.sln`에는 넣지 않는다.
- `dotnet build` Release, `dotnet test` 및 실제 테스트 수 > 0. `scripts/verify.ps1`을 정식 자동 검증 엔트리로 사용한다.
- `.claude/skills`와 agents는 개발 지원용이며 앱 런타임에 포함하지 않는다.

## Done means
state/TASKS.md의 모든 작업(T01~T08, Z01~Z03) 구현 완료 및 검증 증거, 실제 빌드/테스트 성공, 안전 리뷰 critical/high 0, 사용자 문서 완성. 자동 검증과 Windows 수동 검증을 구별한다. 수동 검증 미실행이면 `release candidate / manual pending`까지만 선언할 수 있다. 환경 부족이면 성공 주장 대신 blocker를 기록한다.
