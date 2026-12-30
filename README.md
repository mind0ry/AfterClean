<div align="center">

# AfterClean

**설치가 끝난 설치 파일, 다 푼 압축 파일. 이제 버려도 되는지 AfterClean이 확인하고 물어봅니다.**

![Windows 11](https://img.shields.io/badge/Windows_11-x64-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10_LTS-512BD4)
![언어](https://img.shields.io/badge/언어-한국어_·_English-2E7D32)
![상태](https://img.shields.io/badge/상태-시험판-F9A825)

[설치](#설치) · [동작 방식](#동작-방식) · [지원 범위](#지원-범위) · [사용 설명서](docs/USER_GUIDE.md) · [English guide](docs/USER_GUIDE.en.md)

<br>

<img src="docs/images/card-install.png" alt="설치된 것으로 보입니다. 원본을 정리할까요? 유지 또는 휴지통으로 이동" width="368">

</div>

<br>

macOS는 패키지 설치가 끝나면 설치 파일을 휴지통으로 옮길지 물어봅니다. AfterClean은 그 편리함을 Windows로 가져오고, 압축 파일까지 챙깁니다.

다운로드 폴더에 쌓이는 `setup.exe`와 `.zip`을 하나씩 열어 보며 "이거 지워도 되나?" 고민할 필요가 없습니다. 평소처럼 설치하고 압축을 풀면, 알림 영역에 있던 AfterClean이 결과를 확인한 뒤 한 번 물어봅니다.

## 특징

- **확인한 다음에 묻습니다.** 파일 이름이나 시간만 보고 짐작하지 않습니다. 압축은 모든 파일의 크기와 CRC-32를 원본과 비교합니다.
- **누르기 전에는 아무것도 옮기지 않습니다.** 누른 뒤에도 같은 파일인지 다시 확인하고 휴지통으로만 보냅니다. 영구 삭제 기능은 없습니다.
- **애매하면 그대로 둡니다.** 실패, 취소, 일부만 풀린 압축은 묻지 않습니다. 판단한 이유는 `최근 결과`에 남습니다.
- **PC 안에서만 동작합니다.** 네트워크로 보내는 정보가 없고, 관리자 권한도 필요 없습니다.

## 동작 방식

1. 평소처럼 설치하거나 압축을 풉니다. AfterClean이 대신 설치하거나 풀지 않습니다.
2. AfterClean이 결과를 확인합니다. 보통 몇 초면 끝나고, 큰 파일은 더 걸립니다.
3. 카드가 뜨면 `유지` 또는 `휴지통으로 이동`을 고릅니다.

<div align="center">
<img src="docs/images/card-archive.png" alt="압축 해제가 완료되었습니다. 원본 파일, 용량, 위치와 압축 해제 경로" width="430">
</div>

## 지원 범위

| 종류 | 묻는 조건 |
|---|---|
| **ZIP · RAR · 7Z** | 모든 파일이 풀렸고 내용이 압축 파일과 일치함 |
| **MSI** | Windows의 설치 성공 기록과 설치된 제품이 모두 확인됨 |
| **EXE** | 실행하는 동안 `설치된 앱`에 맞는 프로그램이 새로 생기거나 버전이 바뀜 |

EXE는 설치 성공을 확실히 증명할 방법이 없어서 카드에도 "설치된 **것으로 보입니다**"라고 표시합니다. 포터블 프로그램, 같은 버전 재설치, Microsoft Store 방식의 설치 파일은 묻지 않습니다.

다운로드, 바탕 화면, 문서 폴더를 기본으로 감시하고 다른 폴더를 더할 수 있습니다. PC에 내장된 NTFS 드라이브만 지원합니다. 자세한 조건과 한계는 [사용 설명서](docs/USER_GUIDE.md#지원-범위)에 있습니다.

## 설치

> [!IMPORTANT]
> 아직 시험판입니다. 자동 테스트는 통과했지만 [실제 Windows 확인 항목](docs/MANUAL_TEST.md)은 끝나지 않았습니다. 중요한 파일로 먼저 시험하지 마세요.

첫 배포판은 [Releases](https://github.com/mind0ry/AfterClean/releases)에 올릴 예정입니다. 그전에는 [직접 빌드](#직접-빌드)할 수 있습니다.

1. `AfterClean-Setup.exe`를 실행하고 언어를 고릅니다. 관리자 권한은 필요 없습니다.
2. 첫 화면에서 감시할 폴더를 확인하고 `시작`을 누릅니다.
3. 알림 영역에 아이콘이 나타나면 준비가 끝난 것입니다.

아직 코드 서명이 없어 SmartScreen 경고가 뜰 수 있습니다. 출처와 SHA-256을 확인한 파일만 실행하세요. 제거는 Windows `설정 > 앱 > 설치된 앱`에서 합니다.

<details>
<summary><b>설정 화면 보기</b></summary>
<br>
<img src="docs/images/settings.png" alt="감시할 폴더, 알림 종류, 자동 시작, 언어 설정" width="478">
</details>

## 개인정보

EXE 설치를 알아보려고 실행 중인 프로세스 목록을 1초마다 보지만, 감시할 폴더의 EXE와 관계없는 프로세스는 기록하지 않습니다. 설정과 최근 결과 100개, 로그는 `%LOCALAPPDATA%\AfterClean`에만 저장합니다. 결과와 로그에는 전체 경로 대신 파일 이름만 남깁니다.

## 직접 빌드

.NET 10 SDK가 필요하고, 설치 마법사까지 만들려면 [Inno Setup 6](https://jrsoftware.org/isinfo.php)도 필요합니다.

```powershell
git clone https://github.com/mind0ry/AfterClean.git
cd AfterClean
powershell -NoProfile -File .\scripts\verify.ps1    # 빌드와 테스트
powershell -NoProfile -File .\scripts\publish.ps1   # exe와 설치 마법사 만들기
```

결과물은 `artifacts/publish/win-x64`에 생깁니다.

| 문서 | 내용 |
|---|---|
| [ARCHITECTURE](docs/ARCHITECTURE.md) | 구조와 모듈 |
| [DETECTION](docs/DETECTION.md) | 설치와 압축 해제를 판단하는 기준 |
| [SAFETY](docs/SAFETY.md) | 파일을 지키기 위한 규칙 |
| [DEVELOPMENT](docs/DEVELOPMENT.md) | 개발 절차 |

C#과 WinForms로 만들었고, [Claude Code](https://claude.com/claude-code)와 함께 개발했습니다. 사용한 오픈 소스는 [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES.txt)에 있습니다.
