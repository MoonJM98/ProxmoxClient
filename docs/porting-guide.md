# WPF → Avalonia 이식 가이드

WPF 앱(`ProxmoxClient.App`)의 화면을 `ProxmoxClient.UI` 로 옮길 때 따르는 규칙. 공용 틀(표·입력 폼·탭 탐색)은
WPF 와 **같은 클래스 이름·같은 생성자**로 이미 옮겨 두었으므로, 대부분의 파일은 아래 치환만으로 옮겨진다.

## 위치와 네임스페이스

| WPF | Avalonia |
|---|---|
| `ProxmoxClient.App/Views/<영역>/X.cs` | `ProxmoxClient.UI/Views/<영역>/X.cs` |
| `namespace ProxmoxClient.App.Views.<영역>` | `namespace ProxmoxClient.UI.Views.<영역>` |
| `ProxmoxClient.App.Views.Shared` | `ProxmoxClient.UI.Views.Shared` |
| `ProxmoxClient.App.Localization` (Loc.T) | `ProxmoxClient.UI.Localization` (Loc.T 그대로 동작, WPF 문구 2,805개가 `Localization/App.resx` 에 있음) |
| `ProxmoxClient.App` (ByteFormatter · ComboChoices · GraphSeries · GraphAxis · GraphValueUnit) | `ProxmoxClient.UI` (같은 이름) |
| `ProxmoxClient.App.Controls.GraphLine` | `ProxmoxClient.UI.Views.Controls.GraphLine` (같은 속성) |

## 형식·API 치환

| WPF | Avalonia |
|---|---|
| `using System.Windows*` | 지우고 `using Avalonia.Controls;` 등 |
| `Window? owner` (작업·열기 콜백 인자) | `Control? owner` |
| `UIElement` / `FrameworkElement` | `Control` |
| `Visibility.Visible/Collapsed` | `IsVisible = true/false` |
| `new FormDialog(t, fields, v, target){Owner=o}.ShowDialog()` + `.Result` | `await FormDialog.ShowAsync(t, fields, v, target)` (취소면 null) |
| `ThemedMessageBox.Show(..., YesNo, ...) == Yes` | `await Ask.ConfirmAsync(text, title)` |
| `ThemedMessageBox.Show(... OK ...)` | `await Ask.InfoAsync(text, title)` / `Ask.ErrorAsync(text)` |
| `Clipboard.SetText(x)` | `await ClipboardHelper.SetTextAsync(x)` (`ProxmoxClient.UI.Views`) |
| `OpenFileDialog` / `SaveFileDialog` | `TopLevel.GetTopLevel(control)!.StorageProvider.OpenFilePickerAsync / SaveFilePickerAsync` |
| `Dispatcher.Invoke/BeginInvoke` | `Avalonia.Threading.Dispatcher.UIThread.Post / InvokeAsync` |
| `TableWindow.ShowModal(owner, title, content)` · `TextViewWindow.ShowModal(...)` | 같은 이름(새 페이지로 연다) |
| `TaskLogViewer.Show(api, task, owner)` | 같은 이름 |
| `new NavWindow(...).Show()` | 같은 이름(앱 화면 스택에 연다) |
| `DataGrid` | `TableTab`(표) 또는 `ItemsControl` + 카드 |
| `.xaml` 화면 | `.axaml`(Avalonia 문법) 또는 코드로 만든 `UserControl`. 스타일 클래스: `card` `title` `subtle` `section` `label` `row` `icon` `chip` `usage` `accent` `danger` |

공용 틀: `TableTab` `TableColumn` `TableAction` `TableRow` `TableFormats` `FormField` `FormFieldKind` `FormDialog`
`ActionHelpers` `ActionBar` `ActionRunner` `Ask` `NavTab` `NavTabList` `NavWindow` `SubTab` `SubTabsView`
`TextEditTab` `TableWindow` `TextViewWindow` `TaskLogViewer` — 모두 `ProxmoxClient.UI.Views.Shared`.

## 반드시 지킬 것

1. **서버 상태를 바꾸는 작업은 확인 없이 실행하지 않는다.** 통신 계층(`WriteConfirmation`)이 확인 없는 쓰기를 막으므로
   보통은 따로 할 일이 없다. 절대로 `WriteGuard` 를 바꾸거나 우회하지 말 것.
   `WriteConfirmation.Begin(이름, confirmed: true)` 는 바로 앞에서 `Ask.ConfirmAsync` 가 true 를 돌려준 경우나,
   창의 단추가 곧 확인인 경우([cross-platform.md](cross-platform.md)의 안전 규칙에 적은 창)에만 쓴다.
2. 데스크톱·모바일 모두에서 동작해야 한다(같은 코드). 화면 폭이 412px 여도 잘리지 않게(가로 고정 폭 피하기, WrapPanel 사용).
3. `ProxmoxClient.Core`, `Views/Shared`, `Services`, `App.axaml`, 다른 영역 폴더는 고치지 않는다.
   부족한 공용 기능은 자기 영역 안에 작은 도우미로 만들고 보고에 적는다.
4. 새 문구는 자기 영역 파일 `Localization/<영역>.resx`(한국어) + `<영역>.en.resx`(영어)에 넣는다(다른 resx 는 고치지 않음).
   WPF 에서 쓰던 키는 이미 있으므로 그대로 쓴다.
5. 진입점·검증 등록은 `Views/<영역>/<영역>Module.cs` 의 `[ModuleInitializer]` 에서
   `FeatureRegistry`(실제 진입점) 또는 `PreviewRegistry.Add("<영역>", new PreviewTab(...))`(검증용)로 한다.

## 검증(전환마다)

```bash
export PATH=$HOME/.dotnet:$PATH
dotnet build ProxmoxClient.Desktop -c Debug          # 오류 0, 새 경고 0
python3 -I tools/FakePve/fake_pve.py <포트> &         # 가짜 PVE 서버(포트는 작업마다 다르게)
dotnet run --project tools/UiSnapshot -- --port <포트> --out <폴더> --mode desktop --target preview:<영역>
dotnet run --project tools/UiSnapshot -- --port <포트> --out <폴더> --mode mobile  --target preview:<영역>
```

- 출력의 `FAIL` · `EXCEPTION` 줄이 없어야 한다. 캡처 몇 장은 직접 열어 보고(표가 비었거나 잘리지 않았는지) 확인한다.
- 기능을 바꾸면 그 영역의 검사(`tools/UiSnapshot/Checks/<영역>Checks.cs`)도 고친다 — 단추를 누르고 폼을 채운 뒤 서버로 간 요청까지 본다.
  `tools/UiSnapshot/run-checks.sh desktop [영역…]` 처럼 돌리고, CI 는 데스크톱·태블릿·휴대폰 배치로 전부 돌린다.
- 서버 로그의 `UNHANDLED GET ...` 은 그 화면이 부르는 API 의 예시 응답이 없다는 뜻 — `tools/FakePve/routes/<영역>.py` 에
  예시 데이터를 추가해 표에 내용이 보이게 한다(README 참고).

## 화면 모양은 WPF 와 같게(필수)

- 테마: `Themes/WpfTheme.axaml` — WPF DarkTheme 과 같은 색·이름(`BrushBg` `BrushPanel` `BrushControl` `BrushBorder`
  `BrushAccent` `BrushText` `BrushDim` `BrushOk` `BrushWarn` `BrushErr` `BrushSelection` `BrushHover`).
- WPF `Style="{StaticResource X}"` → `Classes="X"` (같은 이름): `AccentButton` `DangerButton` `DialogButton`
  `DialogPrimaryButton` `KeyToggle` `FormPanel` `DialogFooter` `FormSection` `SectionHeader`
  `FieldLabel` `DialogStatus` `NavListBox` `NavListBoxItem` `SubTabs`(ListBox) / `SubTabItem` `PaneSplitterH` `PaneSplitterV`.
- `ic:IconAssist.Icon` · `ic:IconAssist.Dropdown` · `ic:IconLabel` · `ic:FormRow` → `xmlns:c="using:ProxmoxClient.UI.Views.Controls"` 의 같은 이름.
- WPF 의 `DataGrid` 는 Avalonia `DataGrid`(같은 열·같은 폭·같은 머리글)로 옮긴다 — 카드 목록으로 바꾸지 않는다.
  모바일에서만 카드가 필요하면 `PlatformInfo.IsDesktop` 으로 나눈다(데스크톱은 반드시 WPF 와 같은 표).
- 배치(Grid 행·열, 여백, 버튼 순서·이름·아이콘)는 WPF XAML 그대로. `DataTrigger` 는 `IsVisible="{Binding ...}"` 등 바인딩으로.
- WPF 에서 하던 규칙(버튼 사용 조건, 확인 문구, 상태별 표시)은 그대로 옮긴다 — 임의로 바꾸지 않는다.

## 화면 형태(데스크톱 · 태블릿 · 휴대폰)

- `PlatformInfo.IsDesktop` = PC 형 배치(DataGrid 표, 왼쪽 탭 + 내용, 메인 창) — **데스크톱과 태블릿**(짧은 변 600dp 이상, 글자를 키우면 더 넓어야 한다 — `PlatformInfo.LayoutFor`).
- `PlatformInfo.IsTouch` = 손가락 크기(버튼·행·입력칸을 크게) — 휴대폰과 태블릿.
- 휴대폰(`!IsDesktop`): 표는 테두리 있는 카드(`ListBox Classes="cards"`), 입력칸은 화면 폭을 꽉 채우고(칸 안 돋보기·지우기),
  새로고침은 목록을 당겨서, 도구 모음은 폭 600dp 미만이면 아이콘만(`CompactButton`, 길게 누르면 이름 알림).
  버튼 이름을 나중에 바꿀 때는 `button.Content = ...` 대신 `CompactButton.SetLabel(button, ...)`.
- 휴대폰 규칙(검사 도구가 확인):
  - 단추 줄은 **한 줄** — 넘치면 가로로 밀어 보는 줄(`ScrollViewer` 가로 + `StackPanel` 가로). `WrapPanel` 로 두 줄로 꺾지 않는다
    (콘솔·터미널 특수 키 막대). 선택지가 많으면 칩 대신 목록(`ComboBox`).
  - 입력 칸은 **오른쪽 끝까지** — PC 고정 폭은 `.WidthOnPc(폭)`·`HardwareInput.PcAlign`(휴대폰이면 남은 폭), 숫자 칸은
    `HardwareInput.Numeric` 이 휴대폰에서 폭을 무시한다.
  - 단추 글자는 한 줄 — 좁으면 아이콘만(`CompactButton`).
  - 다만 창·시트의 단추와 상태 칩은 글자를 키워 자리가 모자라면 줄을 바꾼다 — 잘리거나 다른 단추를 덮지 않게.
    눕힌 화면에 키보드가 뜨는 창은 `LowScreenScroll` 로 감싼다.
  - 검사: `AUDIT=1 dotnet tools/UiSnapshot/... --mode mobile --target <화면>` → `AUDIT` 줄(두 줄 글자·잘림·화면 밖·
    두 줄 단추 줄·좁은 입력)이 없어야 한다.
- 데스크톱 표는 WPF TableTab 과 같이 행 사이 가로선.
- 서버에서 읽는 화면은 `LoadState`(`Views/Shared`) — 처음 읽거나 [다시 시도]를 누른 때만 진행 막대를 보이고(주기로 읽을 때마다 깜빡이지 않게),
  못 읽으면 까닭과 [다시 시도]를 보인다. 못 읽은 것을 읽은 것으로 치지 않는다 — 탭을 다시 열면 또 읽는다.
- 오류처럼 옮겨 적게 되는 글은 `SelectableTextBlock` — 길게 누르거나 오른쪽 단추로 누르면 [복사]가 뜬다(앱 전체에 `TextCopyMenu` 하나).
  Tab 이 멈추지 않게 `KeyboardNavigation.IsTabStop="False"` 를 붙인다(`DialogStatus` 는 스타일이 한다). 웹 주소를 찾고 여는 것은 `WebLink` 를 쓴다.

## 글자 크기와 폭

- 글자 크기를 숫자로 박지 않는다 — XAML 은 `{DynamicResource Font13}`, 코드는 `[!TextBlock.FontSizeProperty] = TextScale.Font(13)`.
  글자와 함께 커져야 하는 폭·높이·아이콘은 `{DynamicResource Size88}`·`TextScale.Size(88)`. 13·88 은 배율이 1일 때의 크기이고,
  배율이 바뀌면(설정·모니터 이동·폴더블) 열려 있는 화면이 따라간다. 터치 기기의 글자는 12px 보다 작아지지 않는다.
- `DataTemplate`·`ControlTemplate` 안에서는 `{v:Font 12}`·`{v:Size 14}`(`Views/Controls/ScaleExtensions.cs`) — 틀 안의
  `DynamicResource` 는 스타일(`TextBlock.subtle` 등)이 정한 크기에 져서 듣지 않는다.
- 걸 수 없는 것(표의 열, 직접 그리는 그래프)은 `TextScale.Of(…)` 로 구하고 `TextScale.Watch(컨트롤, 비율 => …)` 로 따라간다.
  표의 줄은 `RowHeight`, 입력 칸은 `InputHeight`(터치 기기에서는 누를 만한 크기보다 작아지지 않는다).
- 보조 글은 `subtle`·`dim` — 바탕과 4.5:1 이상인 색이다. `Opacity` 로 글을 흐리게 하지 않는다(꺼진 단추·입력 칸은 예외).
- 휴대폰 배치의 본문에는 `Classes="body"` — 넓은 화면(펼친 폴더블·가로)에서 가운데 720px 까지만 쓴다(`Themes/Phone.axaml`).
  스크롤 막대는 화면 끝에 남게 `ScrollViewer` 가 아니라 그 안의 것에 붙인다. 화면의 주 단추는 `Button.wide`(400px 까지).
  글을 줄 바꿈 없이 보는 화면(로그·모니터·그래프)은 끝까지 쓴다.
- PC·태블릿의 입력 화면은 `LeftColumn` 으로 왼쪽에 모은다 — 넓은 창에서 칸이 늘어지지 않는다. 좁으면 `FormRow` 가 이름을 칸 위로 올린다.
- 창의 폭으로 배치를 가를 때도 `TextScale.Of(960)` 과 견준다 — 작은 태블릿(짧은 변 600)과 글자를 키운 PC 는 자리가 똑같이 모자란다.
  폭을 정해 둔 칸이 늘어선 줄은 `FitWrapPanel` — 줄을 바꾸고, 칸 하나가 창보다 넓어지지 않는다.
- 눕힌 휴대폰은 높이가 360 남짓이다 — 목록 위에 단추나 안내를 두는 화면은 `LowScreen.Watch` 로 그것을 목록 안에 넣는다
  (`TableTab` 은 스스로 한다).
- 글의 길이(언어·글자 크기)에 따라 넘칠 수 있는 줄은 `FitPanel` 로 감싼다 — 다 들어가지 않으면 `cramped` 가 붙어 스타일이 아이콘을 빼거나
  줄을 나눈다. 단추를 늘어놓은 줄은 `WrapPanel`.
- 검사: `AUDIT=1` 은 화면마다 `넓음`(글 폭의 3배이면서 240px 보다 넓은 단추, 520px 보다 넓은 한 줄 입력 칸 — 배율이 1일 때의 폭)·`작은 글자`·`대비`·
  `박힌 글자`(배율을 바꿔도 그대로인 글자)도 적는다. `--size 884x1104`·`--text 150` 으로 창 크기와 배율을 바꿔 보고, 설정·단축키는
  `--target check:display`.
