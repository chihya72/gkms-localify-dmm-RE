using System.Runtime.InteropServices;
using System.Text.Json;
using Gkms.Bridge;

internal static unsafe class OverlayTests
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Create();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Number();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Action();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Resize(int width,int height);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Mouse(int x,int y,int down);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Key(int key,int down);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Character(int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Pixels(byte* data,int capacity,out int width,out int height);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window,out Rect rect);
    private static void Check(bool ok,string message) {if(!ok) throw new Exception("Overlay: "+message);}
    public static void Run(string work,string packages)
    {
        var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","obj","native","OverlayFixture.dll"));
        var module=NativeLibrary.Load(fixture);
        T Function<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
        var window=Function<Create>("fixture_overlay_create")(); Check(window!=0,"independent DX11 test window");
        var root=Path.Combine(work,"overlay"); Directory.CreateDirectory(root);
        // This UI fixture exercises the bundled catalog without depending on a published release or network timing.
        File.WriteAllText(Path.Combine(root,"plugin-repositories.json"), """{"officialUrl":""}""");
        File.Copy(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(packages))!,"official-plugins.zip"),Path.Combine(root,"official-plugins.zip"),true);
        var profile=Path.Combine(root,"profile.json");
        File.WriteAllText(profile,"""{"enabled":[],"settings":{"another.plugin":{"keep":42}}}""");
        var targetPackages=Path.Combine(root,"plugins"); Directory.CreateDirectory(targetPackages);
        foreach(var folder in Directory.GetDirectories(packages))
        {
            var target=Path.Combine(targetPackages,Path.GetFileName(folder)); Directory.CreateDirectory(target);
            foreach(var file in Directory.GetFiles(folder)) File.Copy(file,Path.Combine(target,Path.GetFileName(file)),true);
        }
        var messages=new List<string>();
        using(var overlay=new GameOverlay(root,fixture,messages.Add,window))
        {
            var frame=Function<Number>("fixture_overlay_frame"); var shortcut=Function<Number>("fixture_overlay_toggle");
            void toggle() {var error=shortcut(); Check(error==0,$"Ctrl+U delivery failed at step {error}");}
            Check(frame()==0 && !overlay.Visible && overlay.RenderedFrames==0,"hidden overlay leaves game rendering alone");
            var panelWindow=Function<Create>("GkmsOverlayWindow")();
            Check(panelWindow!=0 && panelWindow!=window,"panel has its own HWND");
            toggle(); Check(overlay.Visible,"Ctrl+U opens overlay without launching a process");
            for(int i=0;i<3;i++) Check(frame()==0,"Present callback restores Unity viewport and render target");
            Check(overlay.RenderedFrames==3 && overlay.Visible,"Dear ImGui panel renders on the swap chain: "+string.Join("\n",messages));
            var pixels=Function<Pixels>("fixture_overlay_pixels"); var size=pixels(null,0,out var width,out var height); Check(size>0,"read back buffer");
            var rgba=new byte[size]; fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read rendered pixels");
            var colors=new HashSet<int>(); for(int i=0;i<rgba.Length;i+=4) colors.Add(rgba[i]|rgba[i+1]<<8|rgba[i+2]<<16);
            Check(colors.Count>100,"panel and Chinese glyphs reached the manager render target");
            SaveBmp(Path.Combine(work,"overlay-preview.bmp"),rgba,width,height);
            var mouse=Function<Mouse>("fixture_overlay_mouse"); var inputs=Function<Number>("fixture_overlay_game_inputs"); var before=inputs();
            void Click(int x,int y) {mouse(x,y,-1); Check(frame()==0,"mouse hover frame"); mouse(x,y,1); Check(frame()==0,"mouse down frame"); mouse(x,y,0); Check(frame()==0,"mouse up frame");}
            var gameMouse=Function<Mouse>("fixture_game_mouse");
            var mouseUps=Function<Number>("fixture_overlay_game_mouse_ups"); var beforeMouseUps=mouseUps();
            gameMouse(5,5,1); gameMouse(5,5,0);
            Check(inputs()==before+1 && mouseUps()==beforeMouseUps+1,"game receives clicks with the manager open");
            Check(frame()==0 && Gkms.Sdk.LiveGameState.InputCapture?.Invoke()==false,"game input remains available outside the manager");
            before=inputs(); beforeMouseUps=mouseUps();
            mouse(138,377,1); mouse(-10,-10,-1); mouse(-10,-10,0);
            Check(inputs()==before && mouseUps()==beforeMouseUps,"panel drag stays isolated outside its bounds");
            Check(frame()==0 && frame()==0,"finish drag");
            void WaitForManager()
            {
                const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var panel=typeof(GameOverlay).GetField("panel",flags)!.GetValue(overlay)!;
                var busy=panel.GetType().GetField("busy",flags)!;
                for(int i=0;i<300;i++)
                {
                    Thread.Sleep(10); Check(frame()==0,"manager completion frame");
                    if(!(bool)busy.GetValue(panel)!) return;
                }
                throw new Exception("manager work did not finish");
            }
            Click(50,377); Click(93,703);
            for(int i=0;i<100;i++) {Thread.Sleep(10); Check(frame()==0,"save completion frame"); using var saved=JsonDocument.Parse(File.ReadAllText(profile)); if(saved.RootElement.GetProperty("enabled").GetArrayLength()>0) break;}
            using(var saved=JsonDocument.Parse(File.ReadAllText(profile)))
                Check(saved.RootElement.GetProperty("enabled").EnumerateArray().Select(v=>v.GetString()).SequenceEqual(new[]{"frame-rate"}) && saved.RootElement.GetProperty("settings").GetProperty("another.plugin").GetProperty("keep").GetInt32()==42,"checkbox/save persists only the selected switch");
            // Disk persistence can precede the render-thread completion callback.
            WaitForManager();
            Click(138,377); Check(frame()==0,"settings detail frame");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read settings pixels");
            SaveBmp(Path.Combine(work,"overlay-settings.bmp"),rgba,width,height);
            Click(488,432);
            var key=Function<Key>("fixture_overlay_key"); var character=Function<Character>("fixture_overlay_char");
            key(0x11,1); key('A',1); Check(frame()==0,"select field text"); key('A',0); key(0x11,0); Check(frame()==0,"release editor modifiers");
            foreach(var c in "144") character(c); Check(frame()==0,"type parameter");
            key(0x0d,1); Check(frame()==0,"commit parameter"); key(0x0d,0); Check(frame()==0,"release enter");
            Click(518,344);
            WaitForManager();
            using(var saved=JsonDocument.Parse(File.ReadAllText(profile)))
                Check(saved.RootElement.GetProperty("settings").GetProperty("frame-rate").GetProperty("fps").GetInt32()==144 && saved.RootElement.GetProperty("settings").GetProperty("another.plugin").GetProperty("keep").GetInt32()==42,"parameter editing preserves independent plugin configuration");
            Check(frame()==0,"saved settings frame");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read edited settings pixels");
            SaveBmp(Path.Combine(work,"overlay-settings.bmp"),rgba,width,height);
            Click(138,494); Check(frame()==0,"iOS details frame");
            const System.Reflection.BindingFlags inspect=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var detailPanel=typeof(GameOverlay).GetField("panel",inspect)!.GetValue(overlay)!;
            Check((string)detailPanel.GetType().GetField("selected",inspect)!.GetValue(detailPanel)! == "ios-login" &&
                detailPanel.GetType().GetField("session",inspect)!.GetValue(detailPanel)==null,"iOS does not construct an empty settings page");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read iOS details pixels");
            SaveBmp(Path.Combine(work,"overlay-ios.bmp"),rgba,width,height);
            Click(138,573); Check(frame()==0,"translation details frame");
            mouse(738,318,-1); Check(frame()==0,"hover scrollable details");
            ImGuiNET.ImGui.GetIO().AddMouseWheelEvent(0,-3);
            for(int i=0;i<4;i++) Check(frame()==0,"scroll translation details");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read scrolled translation pixels");
            SaveBmp(Path.Combine(work,"overlay-localization-scrolled.bmp"),rgba,width,height);
            Click(108,80);
            var repositoryPanel=detailPanel.GetType().GetField("repositories",inspect)!.GetValue(detailPanel)!;
            var repositoryBusy=repositoryPanel.GetType().GetProperty("Busy")!;
            for(int i=0;i<300 && (bool)repositoryBusy.GetValue(repositoryPanel)!;i++)
            { Thread.Sleep(10); Check(frame()==0,"repository catalog frames"); }
            Check(!(bool)repositoryBusy.GetValue(repositoryPanel)! && frame()==0,"repository refresh settled");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read repository layout pixels");
            SaveBmp(Path.Combine(work,"overlay-repositories.bmp"),rgba,width,height);
            Click(103,312); Check(frame()==0,"repository metadata selection frame");
            var rowSelection=repositoryPanel.GetType().GetField("selection",inspect)!;
            Check(!string.IsNullOrEmpty((string?)rowSelection.GetValue(repositoryPanel)),"version/status line selects the complete plugin row");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read repository pixels");
            SaveBmp(Path.Combine(work,"overlay-repositories.bmp"),rgba,width,height);
            Click(188,157);
            foreach(var c in "FPS") character(c);
            Check(frame()==0,"repository tag search frame");
            var query=(string?)repositoryPanel.GetType().GetField("search",inspect)!.GetValue(repositoryPanel);
            Check(query=="FPS","catalog search input: "+query);
            Click(103,303); Check(frame()==0,"filtered repository row frame");
            Check((string?)rowSelection.GetValue(repositoryPanel)=="official/frame-rate","typing a tag filters the catalog to the corresponding plugin: "+rowSelection.GetValue(repositoryPanel));
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read filtered repository pixels");
            SaveBmp(Path.Combine(work,"overlay-repository-search.bmp"),rgba,width,height);
            Click(487,419);
            var tagFilter=repositoryPanel.GetType().GetField("tagFilter",inspect)!;
            Check((string?)tagFilter.GetValue(repositoryPanel)=="FPS","click a tag to filter");
            Click(59,151);
            Check((string?)tagFilter.GetValue(repositoryPanel)=="","clear the tag filter");
            Click(168,80); Check(frame()==0,"repository sources frame");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read source pixels");
            SaveBmp(Path.Combine(work,"overlay-sources.bmp"),rgba,width,height);
            Click(43,80); Click(53,118); Check(frame()==0,"ZIP picker frame");
            fixed(byte* ptr=rgba) Check(pixels(ptr,size,out width,out height)==size,"read picker pixels");
            SaveBmp(Path.Combine(work,"overlay-picker.bmp"),rgba,width,height);
            mouse(70,150,-1); Check(frame()==0,"hover panel before input isolation check");
            var beforePanelClick=inputs();
            mouse(70,150,1); mouse(70,150,0); Check(inputs()==beforePanelClick,"panel-owned mouse input stays isolated while open");
            toggle(); Check(!overlay.Visible,"Ctrl+U closes overlay"); gameMouse(70,150,1); Check(inputs()==beforePanelClick+1,"closed overlay restores game input");
            Check(Function<Resize>("fixture_overlay_game_resize")(450,720)==0,"game can resize independently");
            toggle(); Check(frame()==0 && overlay.Visible,"render after resizing");
            Check(pixels(null,0,out var unchangedWidth,out var unchangedHeight)==size && unchangedWidth==width && unchangedHeight==height,"game rotation leaves manager size unchanged");
            var resize=Function<Resize>("fixture_overlay_resize");
            var previous=(width,height);
            foreach(var (w,h) in new[]{(900,720),(1250,780),(720,960),(1040,800)})
            {
                Check(resize(w,h)==0 && frame()==0 && frame()==0,"resize manager");
                // Windows can clamp the requested outer size to the desktop's tracking limits.
                Check(GetClientRect(panelWindow,out var area),"read manager client size");
                var client=(area.Right-area.Left,area.Bottom-area.Top);
                Check(client!=previous,$"manager client size unchanged at {client} after requesting {w}x{h}");
                previous=client;
                Check(pixels(null,0,out var rw,out var rh)>0 && (rw,rh)==client,
                    $"DX11 buffer {rw}x{rh} must match Win32 client {client} after requesting {w}x{h}");
                Check(ImGuiNET.ImGui.GetIO().DisplaySize==new System.Numerics.Vector2(rw,rh),"ImGui viewport follows client size");
                var bounds=typeof(GameOverlay).Assembly.GetType("Gkms.Manager.ImGuiAppearance")!.GetProperty("ModalCenter",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
                Check((System.Numerics.Vector2)bounds.GetValue(null)! ==new System.Numerics.Vector2(rw,rh)*.5f,"manager fills the viewport");
            }
            for(int i=0;i<50;i++) {toggle();Check(!overlay.Visible,"stress hide");toggle();Check(overlay.Visible,"stress show");}
            Function<Action>("fixture_overlay_device_loss")();
            Check(frame()==0 && ReferenceEquals(detailPanel,typeof(GameOverlay).GetField("panel",inspect)!.GetValue(overlay)),"restore graphics without losing settings session");
            Function<Action>("fixture_overlay_close")();
            Check(!overlay.Visible,"native close hides only the manager");
            toggle(); Check(frame()==0 && overlay.Visible,"shortcut reopens the manager");
            var changed = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profile))!.AsObject();
            changed["enabled"] = new System.Text.Json.Nodes.JsonArray("camera-control");
            File.WriteAllText(profile, changed.ToJsonString());
            Thread.Sleep(1100); Check(frame()==0, "external profile poll frame");
            const System.Reflection.BindingFlags privateFields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var currentPanel = typeof(GameOverlay).GetField("panel", privateFields)!.GetValue(overlay)!;
            var selection = (HashSet<string>)currentPanel.GetType().GetField("enabled", privateFields)!.GetValue(currentPanel)!;
            Check(selection.SetEquals(new[] { "camera-control" }), "external CLI/profile changes synchronize checkbox selection without a manual refresh");
            Check(!messages.Any(m=>m.Contains("[Error]")),"overlay exception boundary: "+string.Join("\n",messages));
        }
        // Real worker thread and Win32 message pump, with no game Present calls.
        using(var threaded=new GameOverlay(root,fixture,messages.Add))
        {
            var shortcut=Function<Number>("fixture_overlay_toggle");
            void toggle() {var error=shortcut(); Check(error==0,$"Ctrl+U delivery failed at step {error}");}
            toggle();
            Check(SpinWait.SpinUntil(()=>threaded.RenderedFrames>=3,10000),"manager draws independently of Unity: "+string.Join("\n",messages));
            Function<Action>("fixture_overlay_close")();
            var paused=threaded.RenderedFrames;
            Thread.Sleep(300);
            Check(!threaded.Visible && threaded.RenderedFrames==paused,"hidden manager does no rendering");
            threaded.SetVisible(true);
            Check(SpinWait.SpinUntil(()=>threaded.RenderedFrames>paused,3000),"runtime open-panel request");
            toggle(); Check(SpinWait.SpinUntil(()=>!threaded.Visible,2000),"game shortcut closes manager");
        }
        Check(Function<Create>("GkmsOverlayWindow")()==0,"worker released its HWND");
        Function<Action>("fixture_overlay_destroy")();
        Console.WriteLine("Independent window PASS: DX11, worker thread, Dear ImGui pixels, Ctrl+U, switch saving, independent parameter editing, input isolation, state restoration and ResizeBuffers.");
    }
    private static void SaveBmp(string path,byte[] rgba,int width,int height)
    {
        using var writer=new BinaryWriter(File.Create(path));
        writer.Write((ushort)0x4d42); writer.Write(54+rgba.Length); writer.Write(0); writer.Write(54); writer.Write(40); writer.Write(width); writer.Write(-height);
        writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(0); writer.Write(rgba.Length); writer.Write(2835); writer.Write(2835); writer.Write(0); writer.Write(0);
        for(int i=0;i<rgba.Length;i+=4) {writer.Write(rgba[i+2]); writer.Write(rgba[i+1]); writer.Write(rgba[i]); writer.Write(rgba[i+3]);}
    }
}
