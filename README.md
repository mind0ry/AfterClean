<div align="center">

# AfterClean

**다 푼 압축 파일, 설치가 끝난 설치 파일.<br>이제 버려도 되는지 확인하고 물어봅니다.**

[![Mac용 다운로드](https://img.shields.io/badge/Mac용_다운로드-DMG-000000?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/mind0ry/AfterClean/releases/latest/download/AfterClean-mac.dmg)
[![Windows용 다운로드](https://img.shields.io/badge/Windows용_다운로드-EXE-0078D4?style=for-the-badge)](https://github.com/mind0ry/AfterClean/releases/latest/download/AfterClean-Setup.exe)

macOS 14 이상 (Apple silicon) · Windows 11 (x64) · 한국어 / English · 무료

<br>

<img src="docs/images/card-mac.png" alt="Mac 카드: 압축 해제가 완료되었습니다. 유지 또는 휴지통으로 이동" width="410">

</div>

<br>

다운로드 폴더에 쌓인 `.zip`과 `setup.exe`를 보며 "이거 지워도 되나?" 고민한 적이 있나요?

AfterClean은 평소에는 조용히 있다가, 압축을 다 풀거나 설치를 마치면 결과를 확인하고 한 번 물어봅니다. 버튼 하나로 원본을 휴지통에 보낼 수 있습니다.

## 이런 점이 좋습니다

- **확인한 다음에 묻습니다.** 압축은 모든 파일이 빠짐없이, 원본과 똑같이 풀렸는지 비교합니다.
- **누르기 전에는 아무것도 옮기지 않습니다.** 휴지통으로만 보내고, 영구 삭제 기능은 없습니다.
- **애매하면 그대로 둡니다.** 일부만 풀렸거나 실패한 압축은 묻지 않습니다.
- **밖으로 아무것도 보내지 않습니다.** 네트워크를 쓰지 않고 관리자 권한도 필요 없습니다.
- **가볍습니다.** Mac에서 쟀을 때 평소 메모리 약 41MB, CPU 약 0.4%였습니다.

## 사용 방법

1. 평소처럼 압축을 풀거나 설치합니다. 어떤 프로그램으로 풀어도 됩니다.
2. 몇 초 뒤 화면 구석에 카드가 뜹니다.
3. `유지` 또는 `휴지통으로 이동`을 고릅니다.

`유지`한 파일도 다시 풀면 다시 묻습니다. 묻지 않은 이유는 메뉴의 `최근 결과`에서 볼 수 있습니다.

## 지원하는 파일

| | Mac | Windows | 묻는 조건 |
|---|:---:|:---:|---|
| **ZIP** | ✅ | ✅ | 모든 파일이 풀렸고 내용이 원본과 일치함 |
| **RAR · 7Z** | ✅ | ✅ | 위와 같음 |
| **MSI** | – | ✅ | Windows의 설치 성공 기록과 설치된 제품을 확인함 |
| **EXE** | – | ✅ | `설치된 앱`에 맞는 프로그램이 새로 생기거나 버전이 바뀜 |

> [!NOTE]
> **Mac에서는 설치 파일(DMG 등)을 정리하지 않습니다.** 앱을 설치한 뒤 디스크 이미지를 제거할지 macOS가 직접 물어보기 때문에, 같은 기능을 일부러 넣지 않았습니다.

다운로드, 데스크탑(바탕 화면), 문서 폴더를 기본으로 확인하고 설정에서 바꿀 수 있습니다. 압축 파일과 푼 위치가 모두 이 폴더들 안에 있어야 합니다.

## 설치

### Mac

1. [**AfterClean-mac.dmg**](https://github.com/mind0ry/AfterClean/releases/latest/download/AfterClean-mac.dmg)를 받아 엽니다.
2. `AfterClean`을 `Applications`로 끌어다 놓고, 응용 프로그램 폴더에서 엽니다.
3. 설정에서 `시작`을 누르고, macOS가 폴더 접근을 물으면 허용합니다.
4. 메뉴 막대에 상자 모양 아이콘이 나타나면 준비 완료입니다.

<details>
<summary><b>"열 수 없습니다"라는 경고가 나오면</b></summary>
<br>

아직 Apple 공증을 받지 않아 나오는 경고입니다. 이 페이지에서 받은 파일이 맞다면, 경고를 닫고 `시스템 설정 > 개인정보 보호 및 보안`을 열어 아래쪽의 `그래도 열기`를 누르세요. 처음 한 번만 하면 됩니다.
</details>

### Windows

1. [**AfterClean-Setup.exe**](https://github.com/mind0ry/AfterClean/releases/latest/download/AfterClean-Setup.exe)를 받아 실행하고 언어를 고릅니다.
2. 첫 화면에서 확인할 폴더를 고르고 `시작`을 누릅니다.
3. 알림 영역에 아이콘이 나타나면 준비 완료입니다.

아직 코드 서명이 없어 SmartScreen 경고가 뜰 수 있습니다.

> [!NOTE]
> 초기 버전입니다. 처음에는 중요하지 않은 파일로 써 보세요. 받은 파일이 맞는지는 [Releases](https://github.com/mind0ry/AfterClean/releases/latest)의 `SHA256SUMS.txt`로 확인할 수 있습니다.

## 화면

<div align="center">
<img src="docs/images/card-archive.png" alt="Windows 카드: 압축 해제가 완료되었습니다" width="410">
<img src="docs/images/card-install.png" alt="Windows 카드: 설치된 것으로 보입니다. 원본을 정리할까요?" width="368">
</div>

## 자주 묻는 질문

<details>
<summary><b>카드가 뜨지 않아요</b></summary>
<br>

메뉴의 `최근 결과`에서 이유를 확인해 보세요. 확인하는 폴더 밖에 풀었거나, 암호가 걸린 압축이거나, 똑같은 압축 파일이 두 개 있거나, 푼 파일을 바로 옮긴 경우에는 묻지 않습니다. Windows의 포터블 프로그램과 같은 버전 재설치도 묻지 않습니다.
</details>

<details>
<summary><b>실수로 옮겼어요</b></summary>
<br>

휴지통에서 `되돌려 놓기`(Mac) 또는 `복원`(Windows)을 누르면 됩니다.
</details>

<details>
<summary><b>어떤 정보를 저장하나요?</b></summary>
<br>

설정, 최근 결과 100개, 로그를 내 컴퓨터에만 저장합니다. 결과와 로그에는 전체 경로 대신 파일 이름만 남깁니다. Windows에서는 EXE 설치를 알아보려고 실행 중인 프로세스 목록을 1초마다 보지만, 확인하는 폴더의 EXE와 관계없는 것은 기록하지 않습니다.

위치는 Mac `~/Library/Application Support/AfterClean`, Windows `%LOCALAPPDATA%\AfterClean`입니다.
</details>

<details>
<summary><b>어떻게 삭제하나요?</b></summary>
<br>

설정에서 자동 시작을 켰다면 먼저 끄고 앱을 종료하세요. Mac은 응용 프로그램 폴더의 앱을 휴지통으로 옮기고, Windows는 `설정 > 앱 > 설치된 앱`에서 제거합니다.
</details>

더 자세한 내용: [Mac 설명서](docs/USER_GUIDE.mac.md) · [Windows 설명서](docs/USER_GUIDE.md) · [Windows guide in English](docs/USER_GUIDE.en.md)

문제를 찾았거나 바라는 점이 있으면 [Issues](https://github.com/mind0ry/AfterClean/issues)에 남겨 주세요.

---

<details>
<summary><b>개발자를 위한 정보</b></summary>
<br>

C#(.NET 10)으로 만들었고 화면은 Windows에서 WinForms, Mac에서 AppKit(Swift)을 씁니다. 판단과 안전 규칙은 두 앱이 함께 씁니다.

```powershell
# Windows: .NET 10 SDK, Inno Setup 6
powershell -NoProfile -File .\scripts\publish.ps1
```

```bash
# Mac: .NET 10 SDK, Xcode 명령줄 도구
scripts/publish-mac.sh
```

두 스크립트는 테스트를 먼저 돌리고 결과물을 `artifacts/publish`에 만듭니다. `v0.1.0` 같은 태그를 올리면 GitHub Actions가 빌드해 Releases에 올립니다.

[구조](docs/ARCHITECTURE.md) · [판단 기준](docs/DETECTION.md) · [안전 규칙](docs/SAFETY.md) · [개발 절차](docs/DEVELOPMENT.md) · [사용한 오픈 소스](THIRD_PARTY_NOTICES.txt)

[Claude Code](https://claude.com/claude-code)와 함께 개발했습니다.
</details>
