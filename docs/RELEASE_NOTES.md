**Mac에서도 RAR와 7Z를 정리할 수 있습니다.** The Mac app now handles RAR and 7Z, too.

| | 파일 | 필요한 환경 |
|---|---|---|
| **Mac** | `AfterClean-mac.dmg` | macOS 14 이상, Apple silicon (M 시리즈) |
| **Windows** | `AfterClean-Setup.exe` | Windows 11 x64 |

### 바뀐 점
- **Mac:** ZIP에 더해 RAR와 7Z도 전부 제대로 풀렸는지 확인하고 원본을 옮길지 묻습니다.
- **Mac · Windows:** 특정 손상된 RAR 파일을 만나면 앱이 CPU를 계속 쓰며 멈출 수 있던 문제를 고쳤습니다.
- **Mac · Windows:** 덜 받았거나 손상된 RAR, NTFS 스트림이 든 RAR, 링크가 든 7Z는 묻지 않고 그대로 둡니다. RAR 2 시절의 아주 오래된 파일도 묻지 않습니다.

### 업데이트 방법
쓰고 있는 AfterClean을 종료하고 새 파일로 설치하세요. 설정은 그대로 남습니다.

두 파일 모두 아직 개발자 서명이나 공증이 없어 처음 열 때 경고가 나올 수 있습니다. 여는 방법은 [README](https://github.com/mind0ry/AfterClean#설치)에 있습니다. `SHA256SUMS.txt`로 받은 파일이 맞는지 확인할 수 있습니다.
