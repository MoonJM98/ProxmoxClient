# 크로스플랫폼 앱 (Avalonia) — 구조와 이관 계획

기존 WPF 앱(`ProxmoxClient.App`, Windows 전용)을 Avalonia 12 로 옮기는 중이다.
**한 벌의 화면·로직 코드**를 Windows · Linux · macOS · Android 가 함께 쓰고, 운영체제마다 다른 부분만 분기한다.
WPF 앱은 기능이 모두 옮겨질 때까지 그대로 유지한다.

## 프로젝트

| 프로젝트 | 대상 | 역할 |
|---|---|---|
| `ProxmoxClient.Core` | 공용 | 서버 API·로그인·인증서 고정·콘솔 프로토콜 (WPF 와 공유, 수정 없음) |
| `ProxmoxClient.Presentation` | 공용 | 표·입력 폼·작업의 설계(화면 없는 코드) — Avalonia 와 WPF 가 함께 쓰고, 문구도 `ProxmoxClient.UI/Localization` 의 같은 파일을 읽는다 |
| `ProxmoxClient.UI` | 공용 | Avalonia 화면·뷰모델·서비스. OS 분기는 `Platform/` 에만 둔다 |
| `ProxmoxClient.Desktop` | Windows · Linux · macOS | 데스크톱 시작 코드(실행 파일 `ProxmoxClient`) |
| `ProxmoxClient.Android` | Android | 액티비티·키스토어 비밀값 저장소·리소스 |
| `ProxmoxClient.App` | Windows | 기존 WPF 앱 (이관 완료 후 제거) |

솔루션: 데스크톱 WPF 는 `ProxmoxClient.slnx`, Avalonia 는 `ProxmoxClient.CrossPlatform.slnx`
(Windows WPF 빌드에 Android 워크로드가 필요하지 않게 나눴다).

## 운영체제별 분기

| 항목 | Windows | macOS | Linux | Android |
|---|---|---|---|---|
| 비밀값 저장 | 자격 증명 관리자 | 로그인 키체인 | Secret Service (`secret-tool`) | 키스토어 AES-256-GCM |
| 화면 배치 | 메뉴 · 목록 · 상세 분할 | 같음 | 같음 | 짧은 변 600dp 부터 같음(태블릿·펼친 폴더블), 좁으면 탭 + 페이지 스택 |
| 프로필 폴더 | `%APPDATA%\ProxmoxClient\profiles` (WPF 와 같은 곳 — 기존 프로필을 그대로 읽는다) | `~/.config/ProxmoxClient/profiles` | 같음 | 앱 전용 폴더 |

- 비밀값 저장소 선택: `ProxmoxClient.UI/Platform/SecretStores.cs` 한 곳. 저장소를 쓸 수 없으면(예: Linux 에 `secret-tool` 없음)
  메모리에만 두고 "저장" 선택지를 숨긴다.
- 화면 배치: 같은 뷰모델을 `PageFactory` 가 형태(`PlatformInfo.FormFactor`)에 따라 다른 페이지로 보여 준다.
  상세 화면(게스트·노드·작업 로그)은 UserControl 하나를 모바일 페이지와 데스크톱 상세 창이 함께 쓴다.
- 접고 펴기 · 화면 나누기: 터치 기기는 쓰는 중에도 짧은 변이 600 이상이면 태블릿, 560 미만이면 휴대폰 배치로 바꾼다(그 사이는
  지금 것). 글자를 키우면 그만큼 좁은 화면으로 본다 — 짧은 변을 글자 배율(`TextScale.Current`)로 나눈 값이 480 보다 작으면
  휴대폰 배치다(폭 600 은 110%, 800 은 140% 부터). 크기 변화가 0.3초 멈춘 뒤, 서버 목록·로그인·서버 홈이 보이고 시트나 대화상자가 없을 때만 그 화면을 새로 만들어
  끼운다(`Views/AppShell.Layout.cs`). 상세·콘솔·관리 창이 열려 있으면 그대로 두었다가 홈으로 돌아올 때 바꾸고,
  로그인 화면에 적던 것이 있으면 로그인할 때까지 그대로 둔다. 새 홈은 연결과 보던
  목록을 이어받아(`IServerHome.HandOff` → `HomeState`) 로그인·도는 작업·알림·검색어가 그대로다. 짧은 변은 Android 는
  `SmallestScreenWidthDp`(키보드가 창을 줄여도, 화면을 돌려도 같은 값), 그 밖에는 앱 창으로 안다. 화면은 만들 때 `PlatformInfo` 를
  읽으므로 그 값을 `static` 에 담아 두지 않는다. 검사는 `--target check:layout --mode mobile`.
- 태블릿 배치는 폭 600(반으로 나눈 창)에서도 다 쓸 수 있어야 한다: 단추 옆의 설명은 `ActionBar.StackWhenNarrow` 가 아래로 내리고,
  메인의 표는 `Tables.KeepFitted` 가 덜 급한 열을 뺀다. 창이 900 보다 좁으면(세워 든 태블릿·펼친 폴더블) 관리 창은 메뉴를 접어 두고
  보던 메뉴의 이름이 적힌 단추로 내용 위에 연다. 그 안의 표(`TableTab`)는 열 폭을 내용만큼만 주고 덜 급한 열을 오른쪽부터 뺀다 —
  휴대폰에서 상세에만 두는 열, 그다음 요약(`TableColumn.Mobile`). 뺀 열은 표 아래에 적는다. 같은 검사가 폭 600~884 에서 겹치거나
  잘린 것을 찾는다. PC 의 표는 창을 좁혀도 열을 빼지 않고 옆으로 민다.
- 손가락으로는 잘린 글을 올려서 볼 수 없다. 태블릿은 표의 줄을 길게 눌러 여는 메뉴의 [자세히]가 휴대폰의 상세 시트로 모든 값을 보인다.
- 기기의 글자 크기 설정(Android 글꼴 크기, iPhone·iPad 텍스트 크기)은 1.3배까지 따른다 — 헤드가 `TextScale.Device` 에 넣는다.
- 콘솔·터미널: PC 는 새 창(`Views/Console/ConsoleWindows.cs`), 휴대폰·태블릿은 앱 화면 안의 페이지 — 페이지는 하나다.
  대화상자는 마지막으로 쓴 창에 뜨고(`DialogLayer.Windows.cs`), 창 안의 이동은 `Navigator.For(this)` 로 한다.
- PC 의 창은 닫은 크기·자리·최대화로 다시 열린다(`Platform/WindowPlaces.cs`). 콘솔 창은 셸과 게스트 화면마다 크기와 최대화를
  기억하고, 자리는 메인 창에 맞춰 정한다. 기억한 자리가 화면 밖이면(모니터를 뗌, 해상도가 줄음) 보이는 곳으로 옮긴다.
- PC 의 창을 닫을 때 잃는 것이 있으면 한 번에 묻는다(`ConsoleWindows.FollowMain`, `ConsoleWindow.OnClosing`): 올리거나 받는 중인 파일,
  저장하지 않은 글, 연결된 터미널. 파일을 옮기는 화면은 취소를 `FileTransfer` 로 두어야 함께 묻고, 받다 만 파일을 지운 뒤에 닫힌다.
- Tab 은 놓은 차례로 간다. 칸 옆의 단추와 창 아래의 단추 줄은 `DockPanel` 에 먼저 넣지 말고 `Grid` 에 입력 칸 다음으로 놓는다 —
  먼저 넣으면 단추부터 돌고 되돌아온다. 검사는 `--target check:focus`.
- 휴대폰 목록(`TableTab`): 카드에는 한눈에 볼 것만(제목 · 상태 칩 · 요약 한 줄 · ›). 카드를 누르면 아래에서 상세 시트
  (`RowDetailSheet`)가 올라와 표의 모든 열(빈 값은 —)과 표에 없는 서버 필드까지 보이고, 항목 작업(편집·지우기 등)은
  시트의 큰 단추로 한다(지우기는 빨간 글자로 맨 아래). 위 단추 줄에는 항목을 고르지 않는 작업(추가 등)만, 둘을 넘으면
  "더 보기" 메뉴. 열마다 `TableColumn.Mobile`(Title·Status·Chip·Summary·Detail)로 카드 자리를 정하고, 정하지 않으면
  첫 열 = 제목, status·state 열 = 상태 칩, 다음 두 열 = 요약. 카드에는 열 이름이 없으므로 숫자나 서버 값만으로 뜻을
  모르는 열은 `TableColumn.MobileText` 로 풀어 쓴다(`CardText`). 하드웨어는 크기·저장소·브리지만(`HardwareBrief`), 일정은
  고르는 칸의 이름으로(`ScheduleField.NameOf`) 적고, 서버의 글은 상세 시트에 그대로 둔다. 설정 목록·파일 목록처럼 여는 것이 곧 할 일이면
  `TapOpens`(누르면 바로 열고, 길게 누르면 시트).
- 휴대폰 메인 화면(`ClusterPage`)·게스트 상세: 서버 작업은 모두 `GuestTasks` 를 거친다(확인 → 그 게스트에만 진행 표시 →
  결과는 `TaskTracker` 가 알림). 줄을 길게 누르거나 ⋯ 을 누르면 작업 시트(`RowMenu.Command` + `PhoneSheet`). 정렬과 즐겨찾기는
  서버마다 이 기기에만 저장한다(`guest-list.json`). 뒤로 가기는 다른 탭이면 게스트 탭으로 돌아가고, 게스트 탭에서만 로그아웃을 묻는다.
  상세의 목록은 여는 화면('관리')과 게스트에 하는 일('작업')로 나눈다. 템플릿은 콘솔 단추 자리에 [게스트 복제]를 둔다.
  보고 있는 게스트가 다른 곳에서 지워지면 PC 의 머리글처럼 '삭제된 게스트'로 알리고, 게스트에 하는 일은 감춘다(`IsGone`).
  검사는 `--target check:phone --mode mobile`.
- 메인 목록의 자리(휴대폰 탭, PC·태블릿의 게스트·작업 표): 찾는 말·거르기·정렬·묶기를 바꾸면 맨 위부터 보이고, 새로 고칠 때와 열어 보고
  돌아올 때는 보던 자리를 지킨다. 휴대폰의 긴 목록은 `CardListPanel` 로 — 줄마다 높이가 달라 자리를 어림하면 밀린다.
  검사는 `--target check:home`.
- 답이 늦는 서버: 첫 화면의 읽기가 1초를 넘긴 동안만 휴대폰은 제목 줄의 새로고침 그림이 돌고 계정 줄에, PC·태블릿은 '연결됨' 자리에
  '응답을 기다리는 중…'이 보인다(`Services/SlowRead.cs`). 빨리 끝나면 아무것도 깜빡이지 않는다.
- 꺼진 노드의 게스트: 서버는 번호와 상태만 준다. 이름과 템플릿인지는 접속해 있는 동안 알던 것을 지키고(`ProxmoxApiClient`), 처음부터 모르면
  'VM-번호'다. 상태를 모르는 게스트는 멈춘 것과 섞지 않고 '알 수 없음 N'으로 센다(`ClusterTotals` — 첫 화면과 데이터센터 요약이 함께 쓴다).
- 실패한 작업(휴대폰 배너, PC 작업 칩과 요약의 문제)은 아직 보지 않은 것만 알린다. 작업 탭·목록에 들어가고 나올 때 거기 보인 실패와
  로그를 연 작업은 본 것으로 치고 서버마다 이 기기에 기억한다(`RecentTasks.MarkSeen`, `guest-list.json`). 켜 둔 화면에 저절로 뜬 것은
  본 것으로 치지 않는다 — 자리를 비운 사이의 실패를 놓친다.
- 하위 화면과 입력 창의 제목은 '기능 · 대상'(`스냅숏 · 100 web-01`, `요약 · pve1`, `저장소 편집 · local`) — 좁은 화면에서 잘려도 어느 화면인지는
  남는다. 제목 글(`…Title`)이 이 꼴인지는 `WordingTests` 가 본다.
- 두 칸 이상 적은 입력 창을 뒤로 가기·Esc 로 닫으면 버릴지 묻는다(긴 글은 한 칸이어도). [취소]는 묻지 않는다. 창이 스스로 채운 값은 세지
  않는다(`FormInput.IsEdited`). 화면은 그 화면이나 뷰모델이 `IUnsavedChanges` 면 `Navigator` 가 묻는다.
- PC 관리 창(`NavWindow`)은 대상의 이름을 위 제목에만 둔다. 메뉴 위에는 다른 대상을 고르는 단추(`NavTargets`)가 있다.
- 결과를 알리는 글은 `StatusText.Show(글, 뜻)` 으로 — 잘됨·주의·실패는 색으로 나누고, 하는 중과 안내는 흐린 글자.
- 실패의 까닭은 `ErrorText` 를 거쳐 보인다(예외는 `Describe`, 작업의 상태 글은 `Explain`) — 흔한 것은 앞줄에 쉬운 말로 적고 서버의 글은
  그 아래에 남긴다. 한 줄 자리(작업 표, PC 의 아래 상태 줄)는 앞줄만 보이고 나머지는 툴팁에 있다.
- 같은 것은 어느 화면에서나 같은 말과 같은 그림으로 — 쓰지 않는 말은 `WordingTests`, 없는 그림 이름은 `IconTests` 가 잡는다.
- 권한이 모자란 작업: 볼 수 있는 화면은 보이고, 바꾸는 단추만 끈다. 표의 작업은 `TableAction.Lacks`(모자란 권한의 이름),
  그 밖의 단추·칸은 `DisableWithout` — 이름은 툴팁에, 손가락 화면에서는 글로 보인다. 게스트의 무엇에 어떤 권한이 드는지는
  `Presentation/Guest/GuestPrivileges.cs` 한 곳에 있다.
- 닫을 때까지 남는 알림(작업 실패 등): 데스크톱은 오른쪽 아래에 겹쳐 보이고, 휴대폰은 맨 아래에 하나씩 자리를 내어 화면을
  그만큼 줄인다(아래쪽 입력 칸을 가리지 않게). 키보드가 떠 있는 동안은 감춘다(`DialogLayer.PlaceNotices`).
- 글자 크기(`Services/TextScale.cs`): 배율 = 화면(터치 기기는 앱 창의 짧은 변 1.08·1.15·1.2, PC 는 모니터의 짧은 변 1·1.08·1.15·1.35)
  × 설정의 [글자 크기] × 기기의 글자 크기(Android·iOS), 1.8 까지. 키보드가 있으면 Ctrl+= · Ctrl+- · Ctrl+0(맥 ⌘)으로도
  바꾼다(`Views/AppShell.Size.cs`). 터미널의 글자 크기는 따로다. 쓰는 법은 [porting-guide](porting-guide.md)의 '글자 크기와 폭'.
- 휴대폰 배치를 넓게 쓸 때(펼친 폴더블·가로): 본문은 가운데 720px, 하단 탭은 560px, 주 단추는 400px, 전원 타일은 140px 까지(`Themes/Phone.axaml`).
  게스트 상세는 전원·콘솔 단추를 요약 카드 옆에 둔다 — 눕히면 낮아서 아래에 두면 밀어야 보인다.
- 눕힌 휴대폰(높이 480 미만): 목록 위의 단추·안내를 목록 안으로 옮겨 함께 민다(`Views/Controls/LowScreen.cs`) — 그대로 두면
  목록이 한 줄도 보이지 않는다. 첫 화면은 폭이 되면 거르기 칩을 찾기 칸 옆에 두고, 알릴 문제가 있으면 사용자·버전 줄을 뺀다 —
  게스트 한 대는 밀지 않고 다 보인다. 키보드가 떠 남는 높이가 240 이 안 되면 적는 동안 제목 줄과 하단 탭도 감춘다(`AppShell.HideBars`).
  로그는 조건과 찾기 칸을 한 줄에 놓는다(`Views/Shared/LogBar.cs`). 로그와 바깥을 함께 미는 두 겹은 쓰지 않는다 — 최신 줄이 화면 밖에
  남고, 돌리면 읽던 자리를 잃는다. 작업 로그는 상태 카드를 로그 옆에 두고 그 카드만 따로 민다(키보드가 뜬 작은 태블릿도 같다).
- 기기마다 다른 안내: 키 뒤에 `_Mobile`(휴대폰)·`_Mac` 을 붙인 문구가 있으면 `L.T` 가 그것을 먼저 쓴다. 단축키 글은
  XAML 에서 `{l:Keys Ctrl+1}` 로 적는다(맥은 ⌘).
- 키보드가 뜬 태블릿: 남는 높이가 380 이 안 되면 적는 동안 제목 줄과 도구 모음·상태 줄(`.chrome`)을 감춘다(`AppShell.HideBars`).
  게스트를 찾는 동안에는 요약·상세도 접는다(`Views/Main/GuestPanel`) — 그대로 두면 찾기 칸이나 결과가 키보드에 가린다.
- 메인 화면의 상세 높이(`Views/Main/GuestPanel`): 목록이 다 보이면 고르기 전에도 그 높이를 비워 두어, 게스트를 골라도 목록이 밀리지
  않는다. 세로로 긴 화면에서는 목록 아래에 남는 자리만큼 그래프를 키운다. 사용자가 끌어서 정한 높이는 바꾸지 않는다.
- 메모(게스트·노드·데이터센터): 보는 것은 `MarkdownView` 하나(`Presentation/Shared/Markdown.cs` 가 읽는다). 꾸미는 것은 제목·목록·
  굵게·기울임·코드·링크뿐이고 HTML 은 걷어 낸다. 링크는 http·https 만, 주소를 보이고 물은 뒤 브라우저로 연다(주소만 복사해도 된다).
- 브라우저 로그인(OpenID): 앱이 `http://localhost:8766/` 에서 기다리고 브라우저가 그 주소로 돌아온다(`Presentation/OpenIdFlow.cs`).
  주소를 여는 방법만 기기마다 다르다(`Platform/BrowserSignIn.cs`). iPhone·iPad 는 브라우저로 넘어가면 앱이 멈춰 쓸 수 없다.
- 새 OS 전용 기능은 `Platform/` 에 인터페이스 + OS 별 구현으로 넣고, 화면 코드에서 `OperatingSystem.IsXxx()` 를 직접 쓰지 않는다.

## 지연 최소화

| 항목 | Windows | macOS | Linux | Android |
|---|---|---|---|---|
| 화면 렌더링(우선순위) | Direct3D(ANGLE) + 저지연 DXGI 스왑 체인 → Vulkan → 소프트웨어 | Metal → OpenGL → 소프트웨어 | Vulkan → EGL → GLX → 소프트웨어 | OpenGL ES(EGL) → 소프트웨어 |
| 코드 실행 | JIT(.NET) | 같음 | 같음 | 전체 AOT(실행 중 JIT 없음) |
| HTTP | .NET SocketsHttpHandler | 같음 | 같음 | 같음(Android 기본 Java 처리기 대신 — 연결 재사용·인증서 고정·SOCKS5 가 데스크톱과 동일) |

- 렌더링 설정: 데스크톱 `ProxmoxClient.Desktop/Program.cs`, Android `ProxmoxClient.Android/MainApplication.cs`
  (플랫폼 옵션 형식이 헤드 프로젝트에만 있어 각 헤드에 둔다). 앞의 방식을 못 쓰는 기기는 자동으로 다음 방식으로 넘어간다.
- Android 에서 Vulkan 을 쓰지 않는 까닭: Avalonia 12.1.5 는 Vulkan 에 이름을 넘길 때 끝에 0 을 붙이지 않는다. Android(Mono)에서는 그 뒤에
  다른 값이 이어져 장치 만들기가 됐다 안 됐다 하고, 켤 때는 되고 그릴 때 안 되면 화면이 까맣게 멈춘다. 12.1.6 에서 고쳐졌다.
- 네트워크: 로그인 직후 첫 화면 데이터를 버전 확인과 동시에 미리 요청하고, 상세 화면의 사용량·실시간 상태도 동시에 요청한다.
  작업 완료 확인은 0.5초 간격.

### 고속 경로(hot path)

| 경로 | 하는 일 | 위치 |
|---|---|---|
| 원격 화면(VNC/RDP) 수신 | 수신 스레드에서 디코딩(Tight JPEG 은 Skia) → 프레임버퍼에 바로 쓴다. 화면 갱신은 바뀐 사각형만 표시 | `Core/Vnc`, `Views/Console/SkiaImageDecoder.cs` |
| 원격 화면 업로드 | 256×256 타일 비트맵 — 바뀐 타일만 GPU 로 올린다. 큰 갱신은 타일 복사를 병렬로. 타일 경계는 픽셀에 맞춰 확대해도 이음매가 없다 | `Views/Console/TiledFramebuffer.cs` |
| 원격 화면 그리기 | 1.5배 이상 확대는 최근접(글자 선명), 그 아래는 중간 품질 보간. 그리기는 위 표의 GPU 백엔드가 맡는다 | `Views/Console/VncSurface.cs` |
| 입력 | 물리 키는 XT 스캔코드(QEMU 확장 키)로, 터치 제스처는 해석기가 포인터 이벤트로. 포커스를 잃거나 앱이 배경으로 가면 눌린 키를 모두 뗀다 | `Views/Console/GestureInterpreter.cs`, `PhysicalKeys.cs` |
| 터미널 출력 | 수신 스레드에서 VT 해석(화면 스레드 막지 않음) → 다시 그리기는 한 프레임에 한 번으로 모은다 | `Views/Terminal/TerminalView.cs` `Write` |
| 터미널 그리기 | 같은 모양이 이어지는 글자를 GlyphRun 한 번으로, 바탕은 같은 색 구간을 사각형 하나로. 대체 글꼴(한글) 글리프는 캐시. 선·블록 문자는 도형 | `Views/Terminal/TerminalRenderer.cs`, `BoxDrawing.cs` |
| 터미널 크기 | 창 크기를 바꾸는 동안 바뀐 크기를 모아 한 번만 PTY 에 보낸다(같은 크기는 세션이 거른다) | `Views/Terminal/TerminalPage.cs` |
| 터미널 대체 글꼴 | JetBrains Mono → Pretendard(한글) → 이모지는 기기 컬러 이모지 먼저 → DejaVu Sans Mono·Noto Sans Math·Symbols 1/2·Symbols Nerd Font Mono → Noto Sans Mono CJK KR(한자·가나·중국어, 8MB — 쓰는 글자만 남긴 것. 그런 글자가 처음 나올 때 읽음) → 기기 글꼴 → Noto Emoji(흑백) → 네모 | `Views/Terminal/TerminalFonts.cs`, `Assets/TerminalFonts`, `Assets/CjkFonts` |
| 터미널 다시 감기 | 폭이 바뀌면 이어진 줄(자동 줄바꿈)을 다시 감는다 — 좁혔다 넓히면 원래대로. 커서·저장 커서·보던 위치 유지. PTY 크기는 120ms 모아 보냄 | `Views/Terminal/TerminalBuffer.Reflow.cs`, `TerminalPage.cs` |
| 터미널 글자 | 유니코드 16 폭 표(생성: `tools/TerminalTests/gen_width.py`), 결합 문자·NFD 한글·ZWJ 이모지·국기 묶음, 기울임·밑줄 모양(4:n)·밑줄 색(58)·윗줄, 색 OSC 4/10/11/12/104/110~112, 화면 반전 ?5, 깜박임 | `TerminalCell.cs`, `TerminalRenderer.cs`, `BoxDrawing.cs` |
| 터미널 입력 | 키보드 앱 붙여넣기도 괄호 붙여넣기, 고정 Shift(⇧Tab), AltGr, 휠 한 칸=보고 한 번, 마우스 수식키·?1003 움직임·좌표 95 제한, 포커스 보고 ?1004, ?1007, 숫자 키패드는 늘 숫자로, 4KB 씩 나눠 보내기 | `TerminalKeys.cs`, `TerminalView.cs`, `ProxmoxTerminalSession.cs` |
| 화면 키보드(셸·원격 화면) | 키보드는 조합하는 동안 앞 글자를 자꾸 바꾼다 → 입력 칸 대신 맡아 달라진 만큼만 보내고, 이어질 수 있는 마지막 글자는 들고 있다. 커서가 키보드의 짐작과 어긋나면 조합이 끊기므로 친 글을 기억해 둔다 | `Views/Controls/SoftText.cs` |
| 터미널 질의 응답 | 창 크기(CSI 18t)·배경색(OSC 10/11)·터미널 이름(XTGETTCAP)·모드(DECRQM)·커서 위치에 바로 답한다 — systemd 는 콘솔을 열 때 0.33초씩만 기다려, 답이 없거나 늦으면 로그인 칸에 `^[[24;80R` 이 찍힌다 | `Views/Terminal/TerminalBuffer.cs` |
| 터미널 동기화 출력 | DEC 2026(Claude Code·neovim 등이 다시 그릴 때 켜고 끈다) 동안 그리지 않고, 끄는 신호가 0.2초 안에 안 오면 그냥 그린다. 모드 질의(DECRQM)에 답한다 | `Views/Terminal/TerminalView.cs` `Redraw`, `TerminalBuffer.cs` `ReportMode` |
| 터미널 손가락 선택 | 길게 눌러 단어 선택 → 양 끝 손잡이(맨 아랫줄이면 위로)를 끌어 넓히기·줄이기, 끄는 동안 손가락 위 확대경. 프로그램이 마우스를 받으면(Claude Code 전체 화면·htop) 손가락 끌기는 휠로 보낸다 | `Views/Terminal/TerminalView.cs` |
| 목록 새로고침 | 로그인 직후 첫 화면 데이터 미리 요청, gzip 응답, 같은 요청은 동시에 | `ViewModels/ProfilesViewModel.cs`, `Core/Api` |

렌더링 방식은 PC·태블릿의 로그인 화면 아래에 작게 보인다(예: `OpenGL ES (EGL) · Android · Tablet · 1.0.7`, 휴대폰은 디버그 빌드에서만). 데스크톱은
`PROXMOXCLIENT_LOG=1` 로 실행하면 각 GPU 경로를 시도한 결과가 표준 오류에 남는다.
GPU 경로가 초기화는 되는데 창이 검게 나오면 `PROXMOXCLIENT_RENDER=software` 로 CPU 렌더링을 강제한다(모든 데스크톱 OS).

### 실제 연결 오류 처리

| 상황 | 처리 |
|---|---|
| 티켓 만료 | 만료 전(60분) 자동 갱신, 401 이면 한 번 갱신 후 재시도. 갱신까지 거부되면 한 번 알리고 로그인 화면으로 |
| 처음 보는·바뀐 인증서 | 지문 확인(TOFU) — 콘솔 웹소켓도 같은 검증기 |
| 콘솔 끊김 | 1·2·5·10·15초 뒤 저절로 다시 연결(새 티켓, 다섯 번까지, [그만]). RDP 가 정상으로 끝나면(로그오프) [다시 연결]만 |
| 터미널 끊김 | [다시 연결]만 — 새 셸이 열려 하던 작업이 이어진 것처럼 보이면 안 된다 |
| 게스트가 꺼져 있음 | [시작]을 보이고, 켜지면 저절로 연결 |
| IPv6 주소 | `[fe80::1]`·영역 구분자(`%eth0` → `%25`) 처리, IPv6 이면 인증 쿠키를 머리글로 |
| API 토큰 로그인 | 콘솔 티켓이 없다 — 콘솔·터미널을 열려고 하면 까닭을 알린다 |

## 안전 규칙

서버 상태를 바꾸는 작업(전원, 스냅숏 만들기·되돌리기·삭제 등)은 **모두 확인을 받는다.**
작업을 시작하는 창(스냅숏·지금 백업·이전·올리기·VM/CT 만들기·저장소 갱신), 사용자 추가, Ceph 상태 화면의 경고 음소거, 규칙에 든 게스트를 HA 에서 빼기, 이름을 적어 확인하는 창은 그 창의 단추가 확인이라 다시 묻지 않는다.
그 밖에 설정을 바꾸는 창(방화벽 규칙 추가 등)은 무엇이 바뀌는지 한 번 더 보인다.
통신 계층의 `WriteConfirmation` 이 확인받지 않은 쓰기 요청을 보내기 직전에 물으므로 확인 없이 실행되는 경로가 없다.
화면이 먼저 물었으면 `WriteConfirmation.Begin(이름, confirmed: true)` 안에서 보낸다. 자세한 것은 [porting-guide.md](porting-guide.md).

## 이관 현황

| 단계 | 내용 | 상태 |
|---|---|---|
| 1 | 공용 UI·데스크톱/Android 헤드·OS 분기 · 프로필/로그인/인증서 · 게스트·노드·저장소·작업 목록 · 게스트 전원·스냅숏·IP·설정 보기 · 노드 상태 · 작업 로그 | 완료 |
| 2 | 게스트 창: 탭·하드웨어·옵션·백업·방화벽·클라우드 이니트·에이전트 도구, 복제·마이그레이션 | 완료 |
| 3 | 콘솔: VNC(타일 업로드), 터미널(자체 VT 에뮬레이터 — 노드 셸·CT 콘솔·VM 직렬), RDP, SPICE 실행(OS별) | 완료 |
| 4 | 노드: 셸·시스템 로그·디스크·네트워크·서비스·업데이트(업그레이드 셸)·인증서·Ceph(설치 셸) | 완료 |
| 5 | 데이터센터: 권한·사용자·영역·2단계 인증·HA·SDN·알림·백업 작업·옵션·풀 | 완료 |
| 6 | 저장소 탐색·업로드·가져오기, VM/CT 생성 마법사 | 완료 |
| 7 | 게스트 파일(에이전트·SFTP·SMB·FTP), SSH 키, 앱·콘솔 설정, OpenID 로그인, VPN(OpenVPN, 데스크톱) | 완료 |
| 8 | 실기기 확인(Android 기기·Windows·macOS), 설치 관리자 교체, WPF 앱 제거 | 예정 |

## 검증 현황

| 대상 | 방법 | 결과 |
|---|---|---|
| 화면 전체(데스크톱·태블릿·모바일 배치) | UiSnapshot + 가짜 PVE(`tools/FakePve`) | 모든 대상 통과 |
| 기능별 조작(단추·폼 → 서버로 간 요청) | `tools/UiSnapshot/run-checks.sh desktop·tablet·mobile` (`tools/UiSnapshot/Checks`) | 모두 통과 |
| VNC 콘솔 조작(제스처·물리 키·화면 키보드 Shift/두벌식·클립보드) | `--target console` | 모바일·데스크톱 통과 |
| 콘솔 창·전원·다시 연결·터미널 도구(찾기·저장·확대) | `--target check:consolewindow` | 데스크톱·태블릿·모바일 통과 |
| 셸·원격 화면 조작(고르기·복사·붙여넣기·끌기·그림 올리기·화면 키보드의 한글) | `--target check:terminal`·`check:remote`·`check:uploads` | 데스크톱·태블릿·모바일 통과 |
| 화면 크기·글자 크기(접고 펴기, 좁은 창, 글자 배율) | `--target check:layout`·`check:display`·`check:look`·`check:room` | 데스크톱·태블릿·모바일 통과 |
| 창 자리와 초점(닫은 크기로 다시 열기, Tab 차례, 고르기 칸 위의 휠) | `--target check:windowplace`·`check:focus` | 데스크톱·태블릿·모바일 통과. 창 자리는 Linux(X11) 실제 앱에서도 확인, Windows·macOS 는 실물 확인 필요 |
| 해석기·순수 논리 | `dotnet run --project tools/TerminalTests` (터미널 제어열·질의·유니코드·다시 감기·입력 부호, RDP 키, 2단계 인증·보안 키(CTAP2·PIN·U2F, 소프트웨어 키), 관리 입력 검사, 터미널 다시 열기 등) | 모두 통과 |
| Core 단위 검사 | `dotnet test tests/ProxmoxClient.Core.Tests` (RFB 디코딩·VNC 인증·PVE 응답·저장소·UPID) | 모두 통과 |
| RDP 실제 서버 | xrdp·FreeRDP(NLA) + 가짜 PVE rdpproxy(RDCleanPath) + `--target rdp` (IronRDP 2026.10.29), Windows Server 2025(러너 자신, NLA 필수) + `tools/WinRdpE2E` | 연결·CredSSP/NTLM(HYBRID·HYBRID_EX)·로그인 실패 안내·화면·입력·한글 유니코드 키·해상도 맞춤·다시 연결·Windows 클립보드 양방향 통과 |
| 보안 키(USB, Linux) | GitHub 러너의 `/dev/uhid` 가상 FIDO 키(`tools/VirtualFido`) + 실제 `LinuxHidWebAuthnProvider` | CTAP2·PIN v1/v2·U2F·취소·뽑기·로그인 12개 통과. 실제 키·NFC·Windows/macOS 경로는 실물 확인 필요 |
| 로그인 | `--target tfa`·`--target webauthn`(가짜 키)·`--target restore`·`--target check:login`(OpenID, 인증 기관은 흉내) | 통과 — 실제 보안 키와 실제 인증 기관은 미확인 |
| CI | `.github/workflows/ci.yml` (Linux 빌드·검사·화면·RDP, Windows WPF, Android APK, macOS Desktop·iOS) | 모두 통과 |
| 터미널 해석·입력 | `--target terminal` (가짜 셸: + 손잡이 선택·동기화 출력·마우스 보고 중 스크롤) | 모바일 20/20 |
| 터미널 + 실제 프로그램 | `FAKEPVE_REAL_SHELL=1` + `--target realshell` (진짜 bash PTY: stty·vim·top·Ctrl+C·Tab 완성·Tab 후보 목록·최근 명령 기록·5만 줄 출력·크기·키보드로 줄 때 대체 화면 크기·종료) | 18/18 |
| CT 파일(노드 셸 스크립트) | 진짜 bash + pct/lxc-info 심, `preview:files` | 목록·링크 정상 |
| 세션 만료 | `/__fake/expire` + `--target expiry` | 알림 → 로그인 화면 |
| VPN | 실제 OpenVPN 2.6 서버(자체 CA·tun) + 터널 주소에만 묶은 가짜 PVE, `--vpn` | 터널 → 로그인 → 종료 시 정리, 강제 종료 뒤 남은 openvpn 정리 |
| Linux 실제 데스크톱 | 릴리스 빌드를 Xvfb(X11) 에서 실행, xdotool 로 조작 | 인증서 확인·로그인·메인·CT 터미널(vim·top)·VNC 콘솔(물리 키 → 스캔코드) 정상 |
| Linux 렌더링 경로 | 같은 실행에서 `PROXMOXCLIENT_LOG=1` 로 초기화 기록 확인 | GPU 없음: Vulkan(드라이버 없음) → EGL(libEGL 없음) → GLX(llvmpipe 는 Avalonia 가 거부) → 소프트웨어로 정상 전환. Mesa lavapipe 를 깔면 **Vulkan** 으로 그리며 로그인·메인·CT 터미널·VNC(타일 업로드·확대)·휠 입력 정상 |
| Windows 빌드(Wine 9, Xvfb) | win-x64 자체 포함 빌드를 Wine 으로 실행 | Win32 플랫폼으로 시작. ANGLE(D3D11) 은 Wine 의 D3D 변환에서 창이 검게 나옴(Wine 한계 — 실제 Windows 에서는 정상) → `PROXMOXCLIENT_RENDER=software` 로 로그인 화면 정상(라벨 'Software · Windows · Desktop'). 가짜 서버에 Windows 빌드로 접속: 자체 서명 인증서 확인 창 → 신뢰 → 영역 목록 받기 → 틀린 비밀번호는 '사용자 이름·비밀번호·영역이 맞지 않습니다' → 맞는 비밀번호로 메인(게스트 5·노드 2, 자동 새로고침, 상세 그래프) → 더블클릭으로 VNC 콘솔(웹소켓·화면·커서 모양, 클릭 mask=1, 키 a/b → QEMU 스캔코드 0x1e/0x30) |
| Android 실제 동작 | GitHub Actions 에뮬레이터(API 35, x86_64) + 디버그 전용 자동화 고리 + `tools/AndroidE2E/e2e.sh` (`.github/workflows/android-e2e.yml`) | 37개 통과 — 안전 영역(제스처·3버튼), 밀어서 뒤로 가기, 액티비티 재생성 뒤 같은 셸, 연결 유지 서비스·알림·[모두 끊기]·연결 직후 끊김 10회, 마우스 우클릭(uinput)·뒤로 가기, 화면 보호. 알려진 것: 보호한 채 최근 앱에서 돌아온 뒤 끄면 앱을 나갈 때까지 캡처가 검다(시스템 최근 앱 상태 — 앱 밖) |
| Android 화면 키보드 | 가상 기기(Android 14, x86_64) + 실제 Gboard(한국어·영어)와 시험용 키보드 | 셸·원격 화면의 한글 조합·지우기·추천 낱말·고정 Ctrl, 클립보드 그림 올리기 확인. 삼성 키보드·iOS·실기기는 미확인 |
| Android 배포 APK | 서명한 1.0.4 APK(arm64)를 GitHub 의 ARM 러너에서 Android 컨테이너(redroid 13·14·15)에 깔고 가짜 PVE 에 접속 | 설치·로그인·게스트·VNC 화면·노드 셸 통과. x86 에뮬레이터의 ARM 번역으로는 켜지지 않거나 멈춘다(번역기의 한계 — x64 는 `-p:ApkAbi=x64` 로 따로 만든다). 실기기는 미확인 |
| Windows 실제 동작 | 배포 파일을 GitHub 러너(Windows Server 2025)에 깔고, WSL 2 의 가짜 PVE 에 붙여 마우스·키보드로 조작(한국어·영어) | 새 앱(Direct3D 11): 로그인·Ctrl+K·셸(한글·여러 줄 붙여넣기, 복사), 그림 Alt+V·Ctrl+V, 화면 캡처, 탐색기 파일 복사·끌어다 놓기, VNC 창 통과. WPF 앱: 1.0.3 위에 MSI 로 올려 깔기·제거, 로그인·관리 창의 탭 열기 통과. Credential Manager·remote-viewer·openvpn 은 실기기 확인 필요 |
| macOS 실제 동작 | 배포 파일을 GitHub 러너(arm64·x64)에서 풀어 켬 | 첫 화면까지 정상(Metal). 로그인 뒤와 Keychain·remote-viewer·openvpn 은 실기기 확인 필요 |
| 실제 Proxmox 서버 | GitHub 러너의 특권 Docker 안 실제 PVE 9.3.1(KVM·Alpine VM 100·CT 200, TOTP 사용자·API 토큰) + `--real 1 --target real` (`.github/workflows/pve-e2e.yml`, `tools/PveE2E`) | 데스크톱·모바일 통과 — 로그인(비밀번호·TOTP·API 토큰)·인증서 신뢰, 모든 탭, 작업 기록, VNC 콘솔(입력 → poweroff 로 실제 종료), 노드 셸(termproxy, stty 크기), CT 콘솔, digest 편집·충돌 안내(VM·CT·방화벽), 스냅숏, 백업, 복제·삭제, 하나만 고쳐 저장해도 나머지 값이 그대로인지(DNS·브리지·ACME·API 토큰·LDAP 영역), 쓰는 디스크 이미지 보호, 백업 복원(새 번호·덮어쓰기), 노드 셸·CT 에 그림과 3MB 파일 올리기. 여기서 찾아 고친 것: VM digest 문구, 스냅숏 snapname, CT 복제 hostname, PVE 9 SDN, 방화벽 옵션 기본값 |

## 배포 파일

`v*` 태그를 올리면 `.github/workflows/release.yml` 이 iOS 를 뺀 아래 파일을 만들어 초안 릴리스에 붙인다. 손으로 만들려면:

| OS | 만드는 법 | 비고 |
|---|---|---|
| Android | `dotnet publish ProxmoxClient.Android -c Release` | Android 8.0 이상. arm64, 전체 AOT(x64 는 `-p:ApkAbi=x64`). 배포용은 서명 키가 있어야 한다 |
| macOS | `tools/packaging/make-macos-app.sh arm64` (또는 `x64`) — macOS 에서(다른 OS 에서 만들면 묶음 서명이 빠진다) | `Proxmox Client.app` zip, 임시(ad-hoc) 서명. 개발자 ID 서명·공증은 하지 않으므로 받은 사람은 처음 한 번 시스템 설정 → 개인정보 보호 및 보안 → [그래도 열기] |
| Windows · Linux | `dotnet publish ProxmoxClient.Desktop -c Release -r win-x64 --self-contained true` / `linux-x64` (`arm64` 도) | 폴더째 압축. Linux 는 X11 과 `libicu`·`fontconfig` 가 있어야 한다 |
| Windows(WPF 앱) | `dotnet build installer/ProxmoxClient.Installer.wixproj -c Release -p:Platform=x64` (`x86`·`arm64`) — Windows 에서만 | MSI. x86 에는 RDP 콘솔이 없다 |
| iOS · iPadOS | `ProxmoxClient.iOS` (Mac 에서 `ProxmoxClient.Apple.slnx`) — 아래 "iOS 빌드" | iPhone = 휴대폰 배치, iPad = PC 배치, Metal 렌더링, 키체인. 서명·배포 설정은 아직 없음 |

### iOS 빌드(Mac 에서)

1. Xcode 설치 후 `dotnet workload install ios`
2. 시뮬레이터: `dotnet build ProxmoxClient.iOS -t:Run -p:RuntimeIdentifier=iossimulator-arm64`
3. 기기(iPhone·iPad): Xcode 에 Apple 계정을 넣고 `dotnet build ProxmoxClient.iOS -t:Run -p:RuntimeIdentifier=ios-arm64 -p:CodesignKey="Apple Development: ..."`
   — 무료 계정은 7일마다 다시 설치, 개발자 계정이면 TestFlight·App Store 배포 가능
4. CI 의 macOS 러너에서 기기용(ios-arm64)으로 빌드된다. 기기에서 실행해 보지는 않았다(시작·키체인·텍스트 크기 따르기).

## 빌드

필요: .NET 10 SDK. Android 는 추가로 `android` 워크로드, Android SDK(플랫폼 36), JDK 17+.

```bash
# 데스크톱 (현재 OS 용)
dotnet run --project ProxmoxClient.Desktop

# Android
dotnet workload install android
dotnet build ProxmoxClient.Android -c Debug
dotnet publish ProxmoxClient.Android -c Release -f net10.0-android   # 설치용 APK
```

Android SDK 위치를 자동으로 찾지 못하면 `-p:AndroidSdkDirectory=<경로>` 를 붙인다.
