using Avalonia;
using ProxmoxClient.UI.Views.Console;

/// <summary>VNC 콘솔 — 글자 → 키(미국 배열·두벌식), 막대의 마우스 단추, 화면 배치(Viewport), RDP 해상도 계산.</summary>
public static class ConsoleTests
{
    /// <summary>이벤트를 "↓2a ↓23 ↑23 ↑2a" 처럼(스캔코드만).</summary>
    private static string Codes(List<(int Xt, int Keysym, bool Down)> events) =>
        string.Join(" ", events.Select(e => (e.Down ? "↓" : "↑") + e.Xt.ToString("x2")));

    private static List<(int Xt, int Keysym, bool Down)> Type(string text, bool capsLock = false, List<int>? unsent = null)
    {
        var events = new List<(int Xt, int Keysym, bool Down)>();
        foreach (var rune in text.EnumerateRunes()) SoftKeys.CharEvents(rune.Value, capsLock, events, unsent);
        return events;
    }

    /// <summary>대문자·Shift 기호는 왼쪽 Shift 로 감싼다 — "Hello!" 가 "hello1" 로 가던 문제.</summary>
    public static void ShiftedCharacters(Checker c)
    {
        var ev = Type("Hello!");
        c.Equal("↓2a ↓23 ↑23 ↑2a ↓12 ↑12 ↓26 ↑26 ↓26 ↑26 ↓18 ↑18 ↓2a ↓02 ↑02 ↑2a", Codes(ev), "Hello!");
        c.Equal(0x48, ev[1].Keysym, "H 의 keysym(확장 키를 모르는 서버용)");
        c.Equal("↓2a ↓28 ↑28 ↑2a ↓39 ↑39 ↓2b ↑2b ↓2a ↓0d ↑0d ↑2a", Codes(Type("\" \\+")), "따옴표·공백·역슬래시·더하기");
        c.Equal("↓1c ↑1c ↓0f ↑0f", Codes(Type("\n\t")), "엔터·탭");
        c.Equal(KeySyms.Return, Type("\r")[0].Keysym, "CR 은 Return");
    }

    /// <summary>게스트 CapsLock 이 켜져 있으면 라틴 글자의 Shift 를 뒤집는다(기호는 그대로).</summary>
    public static void CapsLockInvertsLetters(Checker c)
    {
        c.Equal("↓23 ↑23 ↓2a ↓17 ↑17 ↑2a ↓2a ↓02 ↑02 ↑2a", Codes(Type("Hi!", capsLock: true)), "CapsLock 켜짐 Hi!");
    }

    /// <summary>한글 음절 → 두벌식 키 순서(겹받침·겹모음·된소리 포함), 호환 자모도.</summary>
    public static void HangulDubeolsik(Checker c)
    {
        // 한 = ㅎ(g 22) ㅏ(k 25) ㄴ(s 1f), 글 = ㄱ(r 13) ㅡ(m 32) ㄹ(f 21)
        c.Equal("↓22 ↑22 ↓25 ↑25 ↓1f ↑1f ↓13 ↑13 ↓32 ↑32 ↓21 ↑21", Codes(Type("한글")), "한글");
        // 꽉 = ㄲ(Shift+r) ㅘ(h k) ㄱ(r)
        c.Equal("↓2a ↓13 ↑13 ↑2a ↓23 ↑23 ↓25 ↑25 ↓13 ↑13", Codes(Type("꽉")), "꽉");
        // 값 = ㄱ ㅏ ㅄ(q t), 뷁 = ㅂ ㅞ(n p) ㄺ(f r)
        c.Equal("↓13 ↑13 ↓25 ↑25 ↓10 ↑10 ↓14 ↑14", Codes(Type("값")), "값");
        c.Equal("↓10 ↑10 ↓31 ↑31 ↓19 ↑19 ↓21 ↑21 ↓13 ↑13", Codes(Type("뷁")), "뷁");
        // 예 = ㅇ ㅖ(Shift+p)
        c.Equal("↓20 ↑20 ↓2a ↓19 ↑19 ↑2a", Codes(Type("예")), "예");
        // 호환 자모: ㄳ = r t, ㅢ = m l, ㅃ = Shift+q
        c.Equal("↓13 ↑13 ↓14 ↑14 ↓32 ↑32 ↓26 ↑26 ↓2a ↓10 ↑10 ↑2a", Codes(Type("ㄳㅢㅃ")), "호환 자모");
        // 한글 자모는 CapsLock 으로 Shift 를 뒤집지 않는다(ㄱ 이 ㄲ 이 되면 안 됨)
        c.Equal("↓13 ↑13 ↓25 ↑25", Codes(Type("가", capsLock: true)), "CapsLock 켜진 한글");
        // 경계: 가(AC00)·힣(D7A3)
        c.Equal("↓22 ↑22 ↓26 ↑26 ↓22 ↑22", Codes(Type("힣")), "힣");
    }

    /// <summary>키로 못 바꾸는 글자 — keysym 으로만 보내 보고, 알림용으로 모은다.</summary>
    public static void UnmappedCharacters(Checker c)
    {
        var unsent = new List<int>();
        var ev = Type("a€😀", unsent: unsent);
        c.Equal(2, unsent.Count, "못 보낸 글자 수");
        c.Equal(0x20AC, unsent[0], "유로 기호");
        c.Is(ev.Skip(2).All(e => e.Xt == 0), "못 바꾼 글자는 스캔코드 없이 keysym 만");
        c.Equal(0x010020AC, ev[2].Keysym, "유니코드 keysym");
    }

    /// <summary>붙여넣을 글 — 글자마다 한 묶음, 한글과 로마자가 바뀌는 곳에 한/영, 못 치는 글자는 빼고 모은다.</summary>
    public static void PastedText(Checker c)
    {
        var unsent = new List<int>();
        string Letters(string text, bool unicode = false) =>
            string.Join(" | ", SoftKeys.TextEvents(text, false, unicode, unsent, out _).Select(Codes));

        c.Equal("↓1e ↑1e | ↓1c ↑1c | ↓2a ↓30 ↑30 ↑2a", Letters("a\r\nB"), "CRLF 는 Enter 한 번");
        c.Equal("↓f2 ↑f2 ↓13 ↑13 ↓25 ↑25 | ↓39 ↑39 | ↓f2 ↑f2 ↓2d ↑2d", Letters("가 x"), "한글 앞과 로마자 앞에서만 한/영");
        c.Equal("↓1e ↑1e | ↓f2 ↑f2 ↓13 ↑13 ↓25 ↑25 ↓f2 ↑f2", Letters("a가"), "한글로 끝나면 영문으로 되돌린다");
        c.Equal(Letters("가"), Letters("\u1100\u1161"), "자모로 풀린 한글(맥)");
        c.Equal("↓1e ↑1e | ↓39 ↑39 | ↓30 ↑30", Letters("a\u00a0b"), "줄바꿈 없는 빈칸");
        c.Equal("↓1e ↑1e | ↓00 ↑00", Letters("a가", unicode: true), "RDP 는 글자 그대로");
        c.Equal(0, unsent.Count, "여기까지 못 친 글자 없음");
        c.Equal("↓1e ↑1e | ↓30 ↑30", Letters("a€\ud800b"), "못 치는 글자와 짝 없는 글자는 뺀다");
        c.Equal("20ac fffd", string.Join(" ", unsent.Select(u => u.ToString("x4"))), "뺀 글자");
    }

    private sealed class Pointer : IRemotePointer
    {
        public readonly List<(int Buttons, int X, int Y)> Sent = [];

        public void Send(int buttons, int x, int y) => Sent.Add((buttons, x, y));

        /// <summary>단추가 바뀐 때만 "1@10,20" 처럼.</summary>
        public string Take()
        {
            var last = -1;
            var changes = Sent.Where(e => e.Buttons != last && (last = e.Buttons) >= 0).Select(e => $"{e.Buttons}@{e.X},{e.Y}").ToList();
            Sent.Clear();
            return string.Join(" ", changes);
        }
    }

    private static (GestureInterpreter, Pointer, Viewport) Touch(TouchInputMode mode)
    {
        var vp = new Viewport();
        vp.SetSizes(new Size(800, 600), new Size(800, 600));
        var pointer = new Pointer();
        return (new GestureInterpreter(vp, pointer) { Mode = mode }, pointer, vp);
    }

    private static void Drag(GestureInterpreter g, long ms, params Point[] path)
    {
        g.Down(1, path[0], ms);
        foreach (var p in path.Skip(1)) g.Move(1, p, ms += 20);
        g.Up(1, path[^1], ms + 20);
    }

    /// <summary>[끌기 고정]·[가운데 클릭]·[오른쪽 클릭] — 터치 모드는 다음에 누르는 자리에서.</summary>
    public static void BarButtonsInTouchMode(Checker c)
    {
        var (g, sent, vp) = Touch(TouchInputMode.Touch);
        g.UseButton(GestureInterpreter.Left);
        c.Equal(string.Empty, sent.Take(), "아직 누르지 않는다");
        Drag(g, 1000, new Point(100, 100), new Point(150, 100), new Point(200, 100));
        c.Equal("0@100,100 1@100,100", sent.Take(), "처음 닿은 자리에서 누르고 손을 떼도 그대로");
        Drag(g, 1100, new Point(300, 300), new Point(300, 340));
        c.Equal("1@300,340", sent.Take(), "이어서 끌기");
        g.Down(1, new Point(300, 300), 3000);
        g.Down(2, new Point(400, 300), 3010);
        g.Tick(3600);
        g.Up(1, new Point(300, 300), 3700);
        g.Up(2, new Point(400, 300), 3710);
        c.Equal(string.Empty, sent.Take(), "두 손가락·길게 누르기로는 놓지 않는다");
        Drag(g, 5000, new Point(400, 400));
        c.Equal("1@400,400 0@400,400", sent.Take(), "탭한 자리에서 놓기");
        c.Is(!g.IsHolding, "고정 풀림");

        g.UseButton(GestureInterpreter.Right);
        Drag(g, 6000, new Point(50, 60));
        c.Equal("0@50,60 4@50,60 0@50,60", sent.Take(), "오른쪽 클릭 한 번");
        g.UseButton(GestureInterpreter.Middle);
        g.UseButton(GestureInterpreter.Middle);
        c.Is(g.NextButton == 0 && sent.Take().Length == 0, "다시 고르면 거둔다");

        // 확대한 화면 — 가장자리에 머무는 동안 화면이 따라가고 끌기도 이어진다
        vp.ZoomAt(2, new Point(0, 0));
        g.UseButton(GestureInterpreter.Left);
        g.Down(1, new Point(400, 300), 7000);
        g.Move(1, new Point(790, 300), 7020);
        var before = vp.Offset;
        for (var ms = 7040; ms <= 7300; ms += 20) g.Tick(ms);
        c.Is(vp.Offset.X < before.X - 20 && sent.Sent[^1] is { Buttons: 1, X: > 395 }, "가장자리에서 화면이 따라간다", $"{before} → {vp.Offset} · {sent.Sent[^1]}");
        g.Cancel();
        c.Is(sent.Sent[^1].Buttons == 0 && !g.IsHolding, "화면을 떠나면 놓는다");
    }

    /// <summary>마우스 모드는 커서 자리에서 바로.</summary>
    public static void BarButtonsInMouseMode(Checker c)
    {
        var (g, sent, _) = Touch(TouchInputMode.Mouse);
        g.ResetCursor(new Point(200, 200));
        g.UseButton(GestureInterpreter.Left);
        c.Equal("1@200,200", sent.Take(), "커서 자리에서 누른다");
        Drag(g, 1000, new Point(100, 100), new Point(130, 100));
        var moved = sent.Sent[^1];
        c.Is(moved.Buttons == 1 && moved.X > 200, "밀면 누른 채 커서가 움직인다", moved);
        sent.Take();
        Drag(g, 2000, new Point(500, 500));
        c.Equal($"0@{moved.X},{moved.Y}", sent.Take(), "탭하면 커서 자리에서 놓는다");
        g.UseButton(GestureInterpreter.Right);
        c.Equal($"0@{moved.X},{moved.Y} 4@{moved.X},{moved.Y} 0@{moved.X},{moved.Y}", sent.Take(), "오른쪽 클릭");
        g.UseButton(GestureInterpreter.Left);
        g.UseButton(GestureInterpreter.Middle);
        c.Is(!g.IsHolding && sent.Sent[^1].Buttons == 0, "다른 단추를 고르면 끌기를 놓고 클릭", sent.Take());
    }

    /// <summary>탭할 때 손가락은 조금 흔들린다 — 마우스 모드는 커서를 맞춰 둔 자리에서 누른다.</summary>
    public static void ShakyFingers(Checker c)
    {
        var (g, sent, _) = Touch(TouchInputMode.Mouse);
        var at = new Point(100, 100);
        var shaken = new Point(108, 105);
        void Aim()
        {
            g.ResetCursor(new Point(400, 300));
            sent.Sent.Clear();
        }

        Aim();
        Drag(g, 1000, at, shaken);
        c.Equal(new Point(400, 300), g.Cursor, "탭하면 커서가 맞춰 둔 자리로 돌아온다");
        g.Tick(2000);
        c.Equal("0@408,305 1@400,300 0@400,300", sent.Take(), "탭");

        void Hold(long ms)
        {
            g.Down(1, at, ms);
            g.Move(1, shaken, ms + 20);
            g.Tick(ms + 500);
        }

        Aim();
        Hold(3000);
        g.Up(1, shaken, 3600);
        c.Equal("0@408,305 4@400,300 0@400,300", sent.Take(), "길게 눌러 오른쪽 클릭");
        Aim();
        Hold(5000);
        g.Move(1, new Point(150, 100), 5600);
        g.Up(1, new Point(150, 100), 5620);
        c.Is(sent.Sent.First(e => e.Buttons == 1) is { X: 400, Y: 300 }, "길게 누른 뒤 끌기는 맞춰 둔 자리부터", sent.Take());
        Aim();
        g.UseButton(GestureInterpreter.Left);
        Drag(g, 7000, at, shaken);
        c.Equal("1@400,300 0@400,300", sent.Take(), "[끌기 고정]을 놓는 탭");

        Aim();
        g.Down(1, at, 9000);
        g.Move(1, shaken, 9020);
        g.Down(2, new Point(160, 100), 9040);
        g.Up(1, shaken, 9060);
        g.Up(2, new Point(160, 100), 9080);
        c.Equal("0@408,305 4@400,300 0@400,300", sent.Take(), "두 손가락 탭");
        Aim();
        g.Down(1, at, 11000);
        g.Move(1, new Point(150, 100), 11200);
        var moved = sent.Sent[^1];
        g.Down(2, new Point(200, 100), 11220);
        g.Up(2, new Point(200, 100), 11240);
        g.Up(1, new Point(150, 100), 11260);
        c.Is(moved.X > 440 && sent.Sent.First(e => e.Buttons == 4) == (4, moved.X, moved.Y), "커서를 옮기다가 다른 손가락으로 탭하면 옮긴 자리에서", sent.Take());
    }

    /// <summary>여러 손가락을 하나씩 뗄 때 남은 손가락은 아무것도 하지 않는다 — 모두 떼면 마무리한다.</summary>
    public static void LastFingerLeft(Checker c)
    {
        foreach (var mode in new[] { TouchInputMode.Mouse, TouchInputMode.Touch })
        {
            var (g, sent, _) = Touch(mode);
            g.Down(1, new Point(300, 300), 1000);
            g.Down(2, new Point(400, 300), 1010);
            g.Up(1, new Point(300, 300), 1050);
            g.Move(2, new Point(440, 330), 1070);
            c.Equal(0, sent.Sent.Count, $"{mode}: 남은 손가락이 밀려도 끌거나 커서를 옮기지 않는다");
            g.Up(2, new Point(440, 330), 1090);
            var at = mode == TouchInputMode.Touch ? "350,300" : "0,0";
            c.Equal($"0@{at} 4@{at} 0@{at}", sent.Take(), $"{mode}: 두 손가락 가운데(마우스 모드는 커서 자리)에서 오른쪽 클릭 한 번");

            for (var i = 0; i < 3; i++) g.Down(i, new Point(200 + i * 100, 300), 3000 + i);
            g.Up(0, new Point(200, 300), 3050);
            g.Move(1, new Point(301, 300), 3060);
            g.Up(1, new Point(301, 300), 3070);
            g.Up(2, new Point(400, 300), 3080);
            at = mode == TouchInputMode.Touch ? "300,300" : "0,0";
            c.Equal($"0@{at} 2@{at} 0@{at}", sent.Take(), $"{mode}: 세 손가락 탭");
        }
    }

    /// <summary>터치 모드에서 길게 누른 표시는 누른 자리에.</summary>
    public static void LongPressMark(Checker c)
    {
        var (g, _, _) = Touch(TouchInputMode.Touch);
        g.ResetCursor(new Point(700, 500));
        g.Down(1, new Point(200, 150), 1000);
        g.Tick(1500);
        c.Is(g.LongPressArmed && g.Cursor == new Point(200, 150), "손가락 아래", g.Cursor);
    }

    /// <summary>특수키 막대의 keysym → 스캔코드.</summary>
    public static void SpecialKeyScancodes(Checker c)
    {
        c.Equal(0x01, SoftKeys.XtForKeysym(KeySyms.Escape), "Esc");
        c.Equal(0xE048, SoftKeys.XtForKeysym(KeySyms.Up), "↑(확장)");
        c.Equal(0x58, SoftKeys.XtForKeysym(KeySyms.F1 + 11), "F12");
        c.Equal(0x1D, SoftKeys.XtForKeysym(KeySyms.ControlL), "Ctrl");
        c.Equal(0, SoftKeys.XtForKeysym(0x12345), "모르는 keysym");
    }

    /// <summary>1:1 은 원격 1픽셀 = 화면 물리 1픽셀(화면 배율 반영).</summary>
    public static void ViewportActualUsesPixelScale(Checker c)
    {
        var vp = new Viewport { PixelScale = 2 };
        vp.SetSizes(new Size(400, 300), new Size(1600, 1200)); // 맞춤 0.25
        vp.SetMode(ViewMode.Actual);
        c.Is(Math.Abs(vp.Scale * vp.PixelScale - 1) < 1e-9, "1:1 = 물리 1픽셀", vp.Scale);

        vp.PixelScale = 1;
        vp.SetMode(ViewMode.Actual);
        c.Is(Math.Abs(vp.Scale - 1) < 1e-9, "배율 1 이면 논리 1단위", vp.Scale);

        // 원격이 보기보다 작으면 늘리지 않고 가운데에
        vp.SetSizes(new Size(1900, 1000), new Size(800, 600));
        vp.SetMode(ViewMode.Actual);
        c.Is(Math.Abs(vp.Scale - 1) < 1e-9 && vp.Offset == new Point(550, 200), "작은 원격도 1:1", $"{vp.Scale} {vp.Offset}");
        vp.ZoomAt(0.8, new Point(950, 500));
        c.Is(vp.Mode == ViewMode.Actual && Math.Abs(vp.Scale - 1) < 1e-9, "더 줄이려 해도 커지지 않는다", $"{vp.Mode} {vp.Scale}");
        vp.ZoomAt(1.25, new Point(950, 500));
        c.Is(vp.Mode == ViewMode.Fit && vp.Zoom == 1, "키우면 맞춤으로", $"{vp.Mode} {vp.Zoom}");
    }

    /// <summary>보기 크기 변경(회전·키보드)은 채우기·1:1 을 다시 맞추고, 원격 크기 변경은 맞춤으로.</summary>
    public static void ViewportResize(Checker c)
    {
        var vp = new Viewport();
        vp.SetSizes(new Size(400, 800), new Size(800, 600));
        vp.SetMode(ViewMode.Fill);
        c.Is(Math.Abs(vp.Scale - 800.0 / 600) < 1e-9, "세로 화면 채우기 = 높이 맞춤", vp.Scale);

        vp.SetSizes(new Size(800, 400), new Size(800, 600)); // 가로로 돌림
        c.Equal(ViewMode.Fill, vp.Mode, "회전 뒤에도 채우기");
        c.Is(Math.Abs(vp.Scale - 1) < 1e-9, "가로 화면 채우기 = 너비 맞춤", vp.Scale);
        c.Is(vp.Offset.X <= 0 && vp.Offset.X >= 800 - 800 * vp.Scale && vp.Offset.Y <= 0, "빈 곳 없음", vp.Offset);

        vp.SetSizes(new Size(800, 400), new Size(1024, 768)); // 게스트 해상도 바뀜
        c.Equal(ViewMode.Fit, vp.Mode, "원격 크기 바뀌면 맞춤");
        c.Equal(1.0, vp.Zoom, "확대 풀림");

        // 직접 확대 — 보던 가운데가 그대로
        vp.SetSizes(new Size(800, 600), new Size(800, 600));
        vp.ZoomAt(2, new Point(200, 150)); // 원격 (200,150) 둘레
        var before = vp.ToRemote(new Point(400, 300));
        vp.SetSizes(new Size(800, 500), new Size(800, 600)); // 키보드가 올라와 줄어듦
        var after = vp.ToRemote(new Point(400, 250));
        c.Equal(ViewMode.Custom, vp.Mode, "직접 확대 유지");
        c.Is(Math.Abs(before.X - after.X) < 1 && Math.Abs(before.Y - after.Y) < 1, "가운데 유지", $"{before} → {after}");
    }

    /// <summary>위·아래에 막대가 겹친 보기 — 크기는 그대로 두고, 막대에 가린 곳은 밀어서 본다.</summary>
    public static void ViewportCovered(Checker c)
    {
        var vp = new Viewport();
        vp.SetSizes(new Size(400, 500), new Size(800, 600)); // 맞춤 — 100~400
        vp.Covered = new Thickness(0, 50, 0, 140);
        c.Equal(new Point(0, 60), vp.Offset, "막대 사이에 들어가면 비켜서 모두 보인다");
        vp.Covered = new Thickness(0, 50, 0, 200);
        c.Equal(new Point(0, 50), vp.Offset, "넘치면 되도록 가운데로");
        vp.EnsureVisible(new Point(400, 590));
        c.Equal(new Point(0, 0), vp.Offset, "아래쪽을 보면 그만큼 올라온다");
        vp.Covered = default;
        c.Equal(new Point(0, 100), vp.Offset, "막대를 닫으면 가운데로");

        var centered = true;
        for (var height = 300.0; height < 500; height += 0.7) // 높이에 꽉 차는 맞춤 — 반올림에 흔들리지 않는다
        {
            vp.SetSizes(new Size(900, height), new Size(1920, 1080));
            vp.Covered = new Thickness(0, 50, 0, 100);
            vp.EnsureVisible(new Point(900, 1070));
            vp.SetMode(ViewMode.Fit);
            centered &= Math.Abs(vp.Offset.Y) < 0.5;
        }

        c.Is(centered, "맞춤으로 돌아오면 가운데", vp.Offset);
        vp.ZoomAt(2, new Point(450, 200));
        vp.PanBy(new Vector(0, -10000));
        c.Is(Math.Abs(vp.ToView(new Point(0, 1080)).Y - vp.Uncovered.Bottom) < 0.5, "확대해 끝까지 밀면 맨 아래가 막대 위까지", vp.Offset);
        vp.Covered = default;
        c.Is(Math.Abs(vp.ToView(new Point(0, 1080)).Y - vp.View.Height) < 0.5, "막대를 닫으면 빈 곳이 남지 않는다", vp.Offset);
    }

    /// <summary>RDP 해상도 — 보기 × 화면 배율, 짝수, 범위 안. 배치 전 크기는 null.</summary>
    public static void RdpDesktopSize(Checker c)
    {
        c.Equal((1050, 2066), ConsolePage.RdpSizeFor(new Size(400, 787.5), 2.625), "폰 세로");
        c.Equal((1280, 800), ConsolePage.RdpSizeFor(new Size(1280, 800), 1), "데스크톱");
        c.Equal((200, 8192), ConsolePage.RdpSizeFor(new Size(150, 9000), 1), "범위 안으로");
        c.Is(ConsolePage.RdpSizeFor(new Size(0, 0), 1) is null, "배치 전");
    }
}
