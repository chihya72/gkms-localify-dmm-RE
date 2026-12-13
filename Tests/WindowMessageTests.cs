using System.Runtime.InteropServices;
using Gkms.Host;

// Real User32/comctl32 messages on our own hidden window, never the user's game.
internal static class WindowMessageTests
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
    {
        public uint Style; public IntPtr Proc; public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background, Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
    }
    private delegate IntPtr Procedure(IntPtr window, uint message, UIntPtr wparam, IntPtr lparam);
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data);
    private static readonly Procedure procedure = DefWindowProc;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WindowClass value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr window, uint message, UIntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, uint msg, UIntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetStyle(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetStyle(IntPtr window, int index, int value);
    private static void Check(bool value, string message) { if (!value) throw new Exception("Window: " + message); }
    public static void Run(string packages, string work)
    {
        Directory.CreateDirectory(work);
        var monitors = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data) =>
        { var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() }; Check(GetMonitorInfo(monitor, ref info), "read monitor"); monitors.Add(info); return true; }, IntPtr.Zero);
        Check(monitors.Count > 0, "at least one monitor");
        var cls = new WindowClass { Name = "UnityWndClass", Instance = GetModuleHandle(null), Proc = Marshal.GetFunctionPointerForDelegate(procedure) };
        Check(RegisterClass(ref cls) != 0, "register hidden test class");
        var first = monitors[0].Work;
        var window = CreateWindowEx(0, cls.Name, "Localify window regression (hidden)", 0x00cf0000, first.Left+20, first.Top+20, 600, 500, IntPtr.Zero, IntPtr.Zero, cls.Instance, IntPtr.Zero);
        Check(window != IntPtr.Zero, "create hidden window");
        var profile = Path.Combine(work, "profile.json");
        File.WriteAllText(profile, """{"enabled":["window"]}""");
        var logs = new List<string>();
        try
        {
            using var host = new PluginHost(new TestGame(), logs.Add);
            host.Start(packages, profile, work);
            var quality = new Campus.Common.CampusQualityManager(); quality.Update();
            Check(host.Active.Contains("window"), string.Join("\n", logs));
            foreach (var info in monitors)
            {
                SetWindowPos(window, IntPtr.Zero, info.Work.Left+20, info.Work.Top+20, 600, 500, 0x14);
                GetWindowRect(window, out var original);
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out var actual);
                Check(actual.Equals(info.Monitor) && (GetStyle(window, -16) & 0x00c00000) == 0,
                    $"F11 fills the window's own monitor, including secondary/negative origin {info.Monitor.Left},{info.Monitor.Top}");
                SetStyle(window, -16, 0x00cf0000);
                quality.Update(); GetWindowRect(window, out actual);
                Check(actual.Equals(info.Monitor) && (GetStyle(window, -16) & 0x00c00000) == 0, "fullscreen reapplies borderless frame when game restores styles");
                SendMessage(window, 0x100, new UIntPtr(0x7a), new IntPtr(1L << 30)); quality.Update();
                GetWindowRect(window, out actual); Check(actual.Equals(info.Monitor), "held F11 does not oscillate");
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out actual); Check(actual.Equals(original), "F11 restores position and size");
                SendMessage(window, 0x112, new UIntPtr(0xf030), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out actual); Check(actual.Equals(info.Monitor), "maximize routes to fullscreen");
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
            }
            GetWindowRect(window, out var beforeStop);
            SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
            File.WriteAllText(profile, """{"enabled":[]}"""); host.ReloadProfile();
            GetWindowRect(window, out var restored); Check(restored.Equals(beforeStop), "disable restores fullscreen window");
            File.WriteAllText(profile, """{"enabled":["window"],"settings":{"window":{"resizable":false}}}"""); host.ReloadProfile();
            quality.Update();
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var pluginType = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "Gkms.Window")
                .Select(a => a.GetType("Gkms.Plugins.Window.Plugin")!).Single(type => type.GetField("session", flags)!.GetValue(null) != null);
            Check(!(bool)pluginType.GetField("resize", flags)!.GetValue(null)!, "fixed-size profile is applied");
            var poll = pluginType.GetMethod("PollFullscreenKey", flags)!;
            var pending = pluginType.GetField("toggleRequested", flags)!;
            var held = pluginType.GetField("f11Down", flags)!;
            void Poll(bool down, bool foreground) => poll.Invoke(null, new object[] { down, foreground });
            Poll(true, false); Check((int)pending.GetValue(null)! == 0, "background F11 is ignored");
            Poll(true, true); Check((int)pending.GetValue(null)! == 0, "held key on focus return does not toggle");
            Poll(false, true); Poll(true, true);
            Check((int)pending.GetValue(null)! == 1, "poll catches a swallowed keydown");
            pending.SetValue(null, 0); Poll(true, true);
            Check((int)pending.GetValue(null)! == 0, "poll filters held key");
            SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero);
            Check((int)pending.GetValue(null)! == 0, "message following polled press does not toggle twice");
            held.SetValue(null, false);
            GetWindowRect(window, out var beforePoll);
            Poll(true, true); quality.Update();
            Check((bool)pluginType.GetField("fullscreen", flags)!.GetValue(null)!, "poll-only press reaches fullscreen without a window message");
            Poll(false, true); Poll(true, true); quality.Update();
            GetWindowRect(window, out var afterPoll); Check(afterPoll.Equals(beforePoll), "poll-only press restores window");
            foreach (var info in monitors)
            {
                SetWindowPos(window, IntPtr.Zero, info.Work.Left+20, info.Work.Top+20, 600, 500, 0x14);
                GetWindowRect(window, out var original);
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out var actual); Check(actual.Equals(info.Monitor), "F11 works with resizable=false on each monitor");
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out actual); Check(actual.Equals(original), "fixed-size mode restores original bounds");
            }
            foreach (var orientation in new[] { "portrait", "landscape" })
            {
                File.WriteAllText(profile, System.Text.Json.JsonSerializer.Serialize(new { enabled = new[] { "window" }, settings = new { window = new { orientation, resizable = false } } }));
                host.ReloadProfile(); quality.Update();
                Check(host.Active.Contains("window"), "orientation plugin active: " + orientation);
                var controller = new Campus.Common.ScreenOrientationControllerBase();
                controller.InternalSetOrientationAsync(Campus.Common.WindowOrientationFixture.Game, false, default);
                Check((int)controller.LastOrientation == (orientation == "portrait" ? 2 : 3), "orientation hook is exercised before F11");
                GetWindowRect(window, out var original);
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out var actual);
                Check(monitors.Any(info => actual.Equals(info.Monitor)), "F11 overrides forced orientation: " + orientation);
                SendMessage(window, 0x100, new UIntPtr(0x7a), IntPtr.Zero); quality.Update();
                GetWindowRect(window, out actual); Check(actual.Equals(original), "F11 restores forced-orientation window");
            }
            // Framework CI can run against the previous official checkout during an upgrade.
            var installed = Catalog.Discover(packages, logs.Add)["window"].Manifest;
            if (Version.Parse(installed.Version!) >= new Version(1,0,5))
                InputMatrix(host, profile, window, quality, logs, Version.Parse(installed.Version!) >= new Version(1,0,6));
            else Console.WriteLine($"Window {installed.Version}: input matrix requires 1.0.5 or later.");
            Check(!logs.Any(line => line.Contains("Native hook") || line.Contains("无法接入")), string.Join("\n", logs));
            Console.WriteLine($"Window messages PASS: F11, repeat filtering, maximize, disable restore, actual monitor count={monitors.Count}.");
        }
        finally { DestroyWindow(window); GC.KeepAlive(procedure); }
    }

    private static void InputMatrix(PluginHost host, string profile, nint window, Campus.Common.CampusQualityManager quality, List<string> logs, bool uniform)
    {
        var input = new Campus.Common.CampusInputModule();
        var schedule = new Campus.InGame.Schedule.ScheduleScreenStepView();
        var gesture = schedule._dragTraceableArea;
        var camera = new UnityEngine.Camera();
        var hand = new Campus.InGame.Exam.HandPresenter();
        var area = schedule._areaRect;
        var root = hand._view._handListRoot;
        var sheet = new Campus.Common.SheetCommonView();
        var scaler = sheet._canvas._canvasScaler;
        var canvas = scaler.m_Canvas;
        var content = sheet._sheetRoot;
        var handle = new Campus.Common.StandAloneWindow.WindowHandle();
        var controller = new Campus.Common.ScreenOrientationControllerBase();
        var owner = new UnityEngine.GameObject();
        owner.Add(sheet);
        scaler.transform.parent = owner.transform;
        var container = new UnityEngine.GameObject();
        container.Add(sheet._canvas);
        content.parent = container.transform;
        var bounds = new Qua.UI.UIContentArea();
        sheet.Initialize();
        gesture.Caster = new();
        void Configure(string orientation, bool resizable)
        {
            File.WriteAllText(profile, System.Text.Json.JsonSerializer.Serialize(new { enabled = new[] { "window" }, settings = new { window = new { orientation, resizable } } }));
            host.ReloadProfile();
            quality.Update();
            controller.InternalSetOrientationAsync(Campus.Common.WindowOrientationFixture.Game,false,default);
            Check((int)controller.LastOrientation == (orientation=="game"?0:orientation=="portrait"?2:3), "live orientation " + orientation);
        }
        void Toggle()
        {
            SendMessage(window,0x100,new UIntPtr(0x7a),IntPtr.Zero);
            quality.Update();
            SendMessage(window,0x101,new UIntPtr(0x7a),IntPtr.Zero);
        }
        bool Near(float a, float b) => Math.Abs(a-b)<.001f;
        void Sample(bool unlocked, bool full, float scale)
        {
            var unity = unlocked || full;
            int u = input.UnityCalls, d = input.DmmCalls;
            var state = input.GetMousePointerEventData(7);
            Check(state.Id==7 && state.Source==(unity?"Unity":"DMM") && input.UnityCalls==u+(unity?1:0) &&
                input.DmmCalls==d+(unity?0:1), "dispatch exactly once: "+string.Join("\n",logs));
            Check(handle.SetWindowLong(-4,new IntPtr(5))==new IntPtr(unity?0:5),"window procedure follows unlock or F11");
            area.ProjectionCamera = root.ProjectionCamera = gesture.Caster!.eventCamera = full ? camera : null;
            area.Scale = root.Scale = scale;
            area.Origin = root.Origin = new(full?1260:670,220);
            area.rect = new(-240,0,1080,500);
            foreach (float x in new[]{-360,-181,-179,0,179,181,360})
            {
                // Keep the original screen press fixed during F11 and resize.
                float dy = x < 0 ? -135 : 135;
                gesture.DragDelta = new(area.Origin.x+(300+x)*scale-gesture.Position.x,dy*scale);
                schedule.CheckSelectPosition();
                Check(Near(schedule.Hit,x), $"schedule x={x} got {schedule.Hit}: "+string.Join("\n",logs));
                hand.CheckSelectPosition();
                Check(Near(hand.Hit.x,(300+x)*1.25f+540) && Near(hand.Hit.y,dy),"drag across layout changes");
            }
            canvas.renderingDisplaySize = new(1920*scale,1080*scale);
            canvas.pixelRect = new(0,0,1920*scale,960*scale);
            content.anchorMax = new(1,1);
            content.rect = new(0,0,6000,6000);
            content.Preferred = new(0,1800);
            scaler.HandleScaleWithScreenSize();
            float expected = 1080f * scale / 1920;
            Check(Near(scaler.Scale, uniform ? expected : .5f*scale) && scaler.Pixels==93,"landscape sheet scale");
            if (uniform)
            {
                bounds.UpdateRect(content, content);
                Check(bounds.HitMin==.4f && bounds.HitMax==.8f && bounds._minAspect==1 && bounds._maxAspect==2, "scoped bounds");
            }
            area.Scale = scaler.Scale;
            foreach (float x in new[]{-360,0,360})
            {
                gesture.DragDelta = new(area.Origin.x+(300+x)*scaler.Scale-gesture.Position.x,0);
                schedule.CheckSelectPosition();
                Check(Near(schedule.Hit,x),"fitted canvas must not double-scale pointer coordinates");
            }
            content.Preferred = new(0,500);
            scaler.HandleScaleWithScreenSize();
            Check(Near(scaler.Scale,uniform ? expected : scale),"short sheet");
            content.Minimum = new(3840,0);
            scaler.HandleScaleWithScreenSize();
            Check(Near(scaler.Scale,uniform ? expected : .5f*scale),"wide sheet");
            content.Minimum = default;
        }
        gesture.Position = new(730,280);
        foreach (string direction in new[]{"game","portrait","landscape"})
        {
            foreach (bool unlock in new[]{false,true})
            {
                Configure(direction,unlock);
                hand.OnPressCallback(true,gesture);
                Sample(unlock,false,.75f);
                Toggle(); Sample(unlock,true,1.5f);
                Toggle(); Sample(unlock,false,.625f);
                hand.OnPressCallback(false,gesture);
                hand._selectPositionX = -77;
                hand.CheckSelectPosition();
                Check(hand.Hit.x==-77,"released hand gesture removed");
            }
            Configure(direction,true);
            Toggle();
            hand.OnPressCallback(true,gesture);
            Configure(direction,false);
            Sample(false,true,1.6f);
            Toggle(); Sample(false,false,.9f);
            Toggle(); Sample(false,true,1.25f); Toggle();
            hand.OnDestroy();
            hand._selectPositionX = -11;
            hand.CheckSelectPosition();
            Check(hand.Hit.x==-11,"destroyed presenter removed");
        }
        area.Scale = 0;
        schedule._selectPositionX = -22;
        schedule.CheckSelectPosition();
        Check(schedule.Hit==-22,"failed projection leaves game input intact");
        content.Preferred = new(0,2000);
        var count = scaler.OriginalCalls;
        if (uniform)
        {
            var toast = new UnityEngine.GameObject();
            toast.Add(new Campus.Common.ToastManager());
            scaler.transform.parent = toast.transform;
            bounds.UpdateRect(content,content);
            Check(bounds.HitMax==.7f,"reparented toast");
            var loading = new UnityEngine.GameObject();
            loading.Add(new Campus.Common.LoadingViewBase { _canvasAutoDirectionTarget = bounds });
            loading.transform.parent = container.transform;
            bounds.transform.parent = loading.transform;
            content.parent = loading.transform;
            bounds.UpdateRect(content,content);
            Check(bounds.HitMax==.8f,"wrapped loading area");
            scaler.OnDisable();
            scaler.transform.parent = null;
        }
        sheet.isActiveAndEnabled = false;
        scaler.HandleScaleWithScreenSize();
        scaler.transform.parent = owner.transform;
        sheet.isActiveAndEnabled = true;
        canvas.targetDisplay=1;
        scaler.HandleScaleWithScreenSize();
        canvas.targetDisplay=0;
        scaler.m_ScreenMatchMode=0;
        scaler.HandleScaleWithScreenSize();
        scaler.m_ScreenMatchMode=1;
        scaler.HandleScaleWithScreenSize();
        Check(scaler.OriginalCalls==count+3,"inactive, secondary and non-Expand retain Unity, pooled sheet reopens");
        var unrelated = new UnityEngine.UI.CanvasScaler();
        unrelated.HandleScaleWithScreenSize();
        Check(unrelated.OriginalCalls==1,"unrelated canvas untouched");
        File.WriteAllText(profile,"""{"enabled":[]}"""); host.ReloadProfile();
        scaler.HandleScaleWithScreenSize();
        Check(scaler.OriginalCalls==count+4 && input.GetMousePointerEventData(7).Source=="DMM","disabled plugin restores input and scale");
        Console.WriteLine("Window input PASS: 18 modes, 3 unlock-off transitions, selection edges, live drags, sheets and fallback.");
    }
}
