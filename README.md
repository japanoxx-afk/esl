# esl · 임진록2+ 조선의 반격 ESL 런처

`[ESL]Syw2plus.exe`용 Windows 런처입니다. 게임 파일은 포함하지 않습니다.

[최신 런처 다운로드](https://github.com/japanoxx-afk/esl/releases/latest/download/ESLLauncher.exe)

## 실행

`ESLLauncher.exe`를 실행하면 업데이트를 확인한 뒤 `[ESL]Syw2plus.exe`를 실행합니다. 게임 폴더는 저장된 경로, 런처 폴더, 런처 상위 폴더, `다운로드\[ESL]Syw2plus` 순서로 찾고, 없으면 선택 창을 띄웁니다.

런처로 실행한 게임의 **메인 메뉴에 9번째 버튼 '리플레이'**가 나타납니다(첫째 줄 카톡오픈방 오른쪽). 누르면 리플레이 목록 창이 게임 위에 열립니다. 게임 실행 파일을 직접 실행하면 원래 메뉴 그대로입니다.

런처는 창 없이 알림 영역 아이콘으로 동작하며(리플레이 목록, 게임 실행, 게임 폴더 변경, 업데이트 확인, 런처 종료), 게임을 닫으면 함께 종료됩니다. 설정과 로그는 `%LOCALAPPDATA%\ESL\`에 저장합니다.

### 메뉴 버튼 구현

`native/esl_menu.c` (x86 DLL, 런처에 포함). 런처가 게임 실행 직후 주입하며, 게임 파일은 바꾸지 않고 실행 중인 메모리만 수정합니다.

- 메인 메뉴 준비 `494880`(상태 8)이 버튼 8개를 만들고, 매 프레임 `494BC0`(상태 9)이 사용 가능 설정(`403C70`), 클릭 확인(`404C20`), 버튼 그림(`404070`), 글자(`404560`)를 버튼마다 호출합니다.
- DLL은 카톡오픈방 버튼(`1050D18`)에 대한 이 네 호출(`494C7C`, `494D76`, `494E7A`, `494F51`)과 메뉴 준비 호출(`4248A7`)을 감싸서, 같은 버튼 객체를 복사해 (473,488)에 '리플레이' 글자로 다시 초기화(`403B20`)한 버튼을 함께 처리합니다. 그림·글꼴·마우스 반응은 게임 자신의 버튼 코드가 그립니다.
- 각 호출 위치의 원래 바이트를 확인하고 하나라도 다르면 아무것도 바꾸지 않습니다(`%LOCALAPPDATA%\ESL\menu-hook.log`).
- 클릭은 이벤트 `Local\ESL.Launcher.OpenReplays.<게임 pid>`로 런처에 전달됩니다.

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
