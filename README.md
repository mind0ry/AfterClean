# AfterClean
Windows에서 설치 성공을 확인한 MSI, 설치된 것으로 보이는 EXE 설치 파일과 전체 해제를 확인한 압축 파일(ZIP/RAR/7Z)에 한해 휴지통 이동을 제안하는 경량 트레이 앱.

상태: `release candidate / manual pending`. 설치와 사용은 `docs/USER_GUIDE.md`, 아직 하지 않은 실제 Windows 확인은 `docs/MANUAL_TEST.md`를 본다.

이 저장소는 Claude Code로 개발한다. Windows 11 x64, C# / .NET 10 LTS / WinForms를 기본으로 선택했다. 서버, AI API, DB, 관리자 권한 상시 실행은 사용하지 않는다.

## 빠른 시작 (Windows PowerShell)
1. ZIP을 풀고 `installer-cleaner` 폴더에서 PowerShell을 연다.
2. `dotnet --list-sdks`로 10.x SDK, `claude --version`으로 Claude Code 설치를 확인한다. 없으면 공식 설치 안내를 따른다. .NET SDK는 https://dotnet.microsoft.com/download/dotnet/10.0 에서 설치할 수 있다.
3. `git init` (선택) 후 `claude` 실행. 작업 폴더 신뢰 및 필요한 명령 승인만 허용한다.
4. Claude 입력창에서 아래 첫 번째 명령을 실행한다.

```text
/goal CLAUDE.md와 docs/를 기준으로 .claude/skills/develop-loop/SKILL.md 절차를 읽고 수행하여 모든 MVP 작업을 구현하고 scripts/verify.ps1의 빌드 및 테스트를 통과시키고 독립 안전성 리뷰를 완료하라. 실제 Windows 수동 검증은 미실행이면 pending으로 명시하라. 최대 20턴 또는 동일 실패 3회 또는 사람 승인이 필요하면 중단하고 state/PROGRESS.md에 근거와 다음 작업을 남겨라.
```

`/goal`이 없는 버전에서는 `/develop-loop`를 직접 호출하고 필요한 경우 다시 호출한다. `/goal clear`로 목표를 해제한다. 일반 권한 승인 절차를 우회하지 않는다. `/loop`는 시간 기반 반복용이므로 이 일회성 개발 목표에는 기본으로 사용하지 않는다.

## 명령
| Claude 명령 | 기능 |
|---|---|
| `/develop-loop` | 다음 미완료 작업 선택 → 구현 → 검증 → 기록 → 반복 |
| `/verify-project` | 실제 빌드 및 자동 테스트, 실패 분석 |
| `/safety-review` | 설치 증거 및 휴지통 경계 독립 검토 |
| `/release-check` | 릴리스 게이트 및 산출물 검토 |

```powershell
powershell -NoProfile -File .\scripts\verify.ps1
powershell -NoProfile -File .\scripts\publish.ps1
```

스크립트 실행이 정책상 차단되면 조직 정책을 따르고 필요한 승인만 받는다. 실행 정책이나 보안 설정을 전역 변경하지 않는다.

## 구성
- `CLAUDE.md`: 프로젝트 전체 규칙 및 완료 조건
- `docs/`: 제품, 아키텍처, 성공 판단, 테스트, 보안, 릴리스 명세
- `.claude/skills/`: 반복 가능한 개발·검증 워크플로
- `.claude/agents/`: 읽기 전용 안전성 및 QA 리뷰
- `state/`: 작업 백로그, 진행, 결정, 검증 기록 (세션 간 복구)
- `scripts/`: 실제 검증 및 배포 명령
- `src/`, `tests/`: 앱과 자동 테스트

기본 ZIP에는 자동 재실행 Stop hook, 무제한 권한, 자동 설치 파일 삭제가 없다. `/goal`과 명시적인 검증 절차를 이용하며 사용자 중단을 존중한다.
