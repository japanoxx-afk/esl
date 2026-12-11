# esl · 임진록2+ 조선의 반격 ESL 런처

`[ESL]Syw2plus.exe`용 Windows 런처입니다. 게임 파일은 포함하지 않습니다.

[최신 런처 다운로드](https://github.com/japanoxx-afk/esl/releases/latest/download/ESLLauncher.exe)

## 실행

`ESLLauncher.exe`를 게임 폴더(또는 아무 곳)에 두고 실행합니다. 게임 폴더는 저장된 경로, 런처 폴더, 런처 상위 폴더, `다운로드\[ESL]Syw2plus` 순서로 찾고, 없으면 선택 창을 띄웁니다. 오른쪽 아래 **게임 폴더**로 바꿀 수 있습니다.

화면은 게임 폴더의 `yfnt\title.spr`, `yfnt\TitelMainButton_plus.Spr`, `pal\title_plus.PAL`을 실행 시 읽어 원래 메인 메뉴와 같게 그립니다. 그림 파일을 읽지 못하면 기본 그림으로 표시합니다.

| 버튼 | 동작 |
| --- | --- |
| 시나리오 · 사용자변경 · 불러오기 · 서장 · 임의게임 · HQNET | 게임 실행 (게임 메뉴에서 이어서 선택) |
| 카톡오픈방 | 게임에 들어 있는 오픈채팅 주소를 엽니다 |
| **리플레이** | 리플레이 목록 창 |
| 종료하기 | 런처 종료 |

게임이 실행되면 런처는 최소화되고, 게임이 끝나면 다시 나타납니다. 설정과 로그는 `%LOCALAPPDATA%\ESL\`에 저장합니다.

## 리플레이 (개발 중)

목록은 `%LOCALAPPDATA%\ESL\Replays`와 게임 폴더의 `Replays`에서 `.eslreplay` 파일을 찾아 날짜·맵·참가자·길이를 보여 주고, 폴더가 바뀌면 자동으로 갱신합니다. 재생 버튼은 파일 형식, 섹션 무결성, 기록한 게임 EXE의 SHA-256을 검사합니다.

**녹화·재생 엔진은 아직 없습니다.** 천년의신화 런처(1000year)와 같은 방식(네트워크 명령 수신 지점 기록 + 시작 세이브 + 결정론적 재생 + 상태 해시 검사)으로 `[ESL]Syw2plus.exe`를 분석해 구현할 예정입니다. 설계와 진행 상황은 [docs/REPLAY.md](docs/REPLAY.md)를 참고하세요.

## 자동 업데이트

시작할 때 `https://api.github.com/repos/japanoxx-afk/esl/releases/latest`를 확인합니다. 새 정식 릴리스가 있으면 확인 창을 띄우고, `ESLLauncher.exe`와 `ESLLauncher.exe.sha256`을 받아 SHA-256을 검증한 뒤 실행 파일을 교체하고 다시 시작합니다. 교체에 실패하면 원래 파일로 되돌립니다. 인터넷 오류는 게임 실행을 막지 않습니다. 끄려면 `%LOCALAPPDATA%\ESL\settings.json`에서 `"AutoUpdate":false`.

## 빌드·배포

Windows의 .NET Framework 4.x 컴파일러(`csc.exe`)만 필요합니다.

```powershell
./scripts/build.ps1
```

결과는 `dist/`에 생성됩니다. `src/AppInfo.cs`의 `Version`을 올려 `main`에 push하면 GitHub Actions가 빌드 후 `v<Version>` 릴리스에 `ESLLauncher.exe`와 `.sha256`을 올리고, 실행 중인 런처들이 다음 시작 때 업데이트합니다.
