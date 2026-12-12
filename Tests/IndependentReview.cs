using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Gkms.Bridge;
using Gkms.Manager;
using ImGuiNET;
using Gkms.Host;
using Gkms.Sdk;

// Exploratory measurements. Uses its own package, game services and files.
// No game, installed profiles, network services or existing test fixtures.
public sealed class ReviewPlugin : ILocalifyPlugin, IPluginDiagnostics, IResourceReloadable
{
    private IPluginContext owner = null!;
    public void Start(IPluginContext context)
    {
        owner=context;
        context.Log("review-start");
        context.Patch(typeof(ReviewPlugin).GetMethod(nameof(ReloadResources))!);
    }
    public void Dispose() => owner.Log("review-dispose");
    public void ReloadResources() => owner.Log("review-reload");
    public IReadOnlyList<string> Warnings => owner.Option("fail",false)
        ? throw new InvalidOperationException("review-diagnostics") : Array.Empty<string>();
}

internal sealed class IndependentReview : IGameServices
{
    private sealed class Handle : IDisposable
    {
        public bool Fail, Released;
        public void Dispose()
        {
            if(Fail) throw new IOException("review-cleanup");
            Released=true;
        }
    }
    private readonly List<Handle> handles=new();
    private Action<object,object[],MethodBase>? observe;
    private Action<object>? release;
    public Type? FindType(string assembly,string fullName) =>
        fullName is "Campus.Common.CampusQualityManager" or "Campus.Live.LiveScenePresenter" ? typeof(Scene) : null;
    private sealed class Scene
    {
        public void OnDestroy() {}
        public void Update() {}
        public void SetLyricsActive(bool value) {}
    }
    public IDisposable Patch(string owner,MethodInfo target,MethodInfo? prefix,MethodInfo? postfix,int priority)
    {
        var handle=new Handle();
        if(target.Name==nameof(Scene.SetLyricsActive))
            observe=prefix!.CreateDelegate<Action<object,object[],MethodBase>>();
        if(target.Name==nameof(Scene.OnDestroy)) release=postfix!.CreateDelegate<Action<object>>();
        if(owner=="review") handles.Add(handle);
        return handle;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference[] Scenes(int n)
    {
        var method=typeof(Scene).GetMethod(nameof(Scene.SetLyricsActive))!;
        var items=new WeakReference[n];
        for(int i=0;i<n;i++)
        {
            var scene=new Scene();
            observe!(scene,new object[]{true},method);
            items[i]=new(scene);
        }
        return items;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EndScenes(WeakReference[] items)
    {
        foreach(var item in items) release!(item.Target!);
    }
    private static int Survivors(WeakReference[] all)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        return all.Count(item=>item.IsAlive);
    }
    public static void Run(string output,string packages,bool diagnostics)
    {
        var data=Directory.CreateDirectory(Path.Combine(output,"review-"+Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine(data);
        var root=Directory.CreateDirectory(Path.Combine(data,"re")).FullName;
        var own=Directory.CreateDirectory(Path.Combine(root,"plugins","review")).FullName;
        var assembly=typeof(ReviewPlugin).Assembly.Location;
        File.Copy(assembly,Path.Combine(own,Path.GetFileName(assembly)));
        var manifest=new Manifest("review","Review",2,Path.GetFileName(assembly),typeof(ReviewPlugin).FullName!)
            {Author="review",Description="Offline diagnostics",Version="1.0.0",CanReloadResources=true};
        File.WriteAllText(Path.Combine(own,"plugin.json"),JsonSerializer.Serialize(manifest,Catalog.Json));
        var metadata=manifest with { Id="memory-hif-icons", Name="回忆卡 HIF 图标", Category="游戏辅助", Tags=new[]{"HIF","回忆卡","培育"} };
        foreach(var sample in new[]{metadata,metadata with{Tags=null!}})
        {
            try
            {
                var local=Catalog.ParseManifest(JsonSerializer.Serialize(sample,Catalog.Json));
                var offer=Gkms.Manager.PluginRepositoryPanel.LocalOffers(new Dictionary<string,Package>{{local.Id,new(own,local)}},new()).Single().Plugin;
                var index=Gkms.Manager.PluginMasterEntry.FromPlugin(offer);
                var roundTrip=Gkms.Manager.PluginRepositoryFormat.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{index},Gkms.Manager.PluginRepositoryFormat.MasterJson)).Single();
                if (roundTrip.Category != sample.Category || roundTrip.Matches("培育") != (sample.Tags != null) ||
                    !roundTrip.Matches("游戏辅助") || !roundTrip.Matches("hif")) throw new Exception("metadata search mismatch");
                Console.WriteLine($"tags={roundTrip.Tags?.Length}, category={roundTrip.Category}, matches 培育={roundTrip.Matches("培育")}, 游戏辅助={roundTrip.Matches("游戏辅助")}, hif={roundTrip.Matches("hif")}");
            }
            catch(Exception e) { throw new Exception("metadata round trip failed", e); }
        }
        var profile=Path.Combine(root,"profile.json");
        void Profile(bool enable,bool fail=false)=>File.WriteAllText(profile,JsonSerializer.Serialize(new
            {enabled=enable?new[]{"review"}:Array.Empty<string>(),settings=new{review=new{fail}}}));
        var log=new System.Collections.Concurrent.ConcurrentQueue<string>();
        int Count(string text)=>log.Count(s=>s.Contains(text));
        var game=new IndependentReview();
        PluginHost Start()
        {
            var host=new PluginHost(game,log.Enqueue);
            try {host.Start(Path.GetDirectoryName(own)!,profile,data); return host;}
            catch {host.Dispose(); throw;}
        }
        File.WriteAllText(profile,"{");
        var panel=typeof(GameOverlay).Assembly.GetType("Gkms.Manager.OverlayPanel")!;
        void OpenPanel(string label)
        {
            using var instance=(IDisposable)Activator.CreateInstance(panel,root,(Action<string>)log.Enqueue,null)!;
            Console.WriteLine($"{label}: window available, status={panel.GetProperty("Status")!.GetValue(instance)}");
        }
        OpenPanel("corrupt profile");
        using(var bad=Start())
        {
            if(bad.Active.Count!=0 || File.ReadAllText(profile)!="{") throw new Exception("invalid profile modified");
            Profile(true); bad.ReloadProfile();
            if(!bad.Active.Contains("review")) throw new Exception("profile recovery failed");
        }
        log.Clear();
        Profile(false);
        var repositories=Path.Combine(root,"plugin-repositories.json");
        File.WriteAllText(repositories,"[");
        OpenPanel("corrupt repositories");
        File.WriteAllText(repositories,"{}");
        if(diagnostics)
        {
            Profile(true,true);
            using(var host=Start())
            {
                Console.WriteLine($"diagnostics throw: disposed={Count("review-dispose")}, still active={host.Active.Contains("review")}");
                if(host.Active.Contains("review") || host.GetStates()["review"].State!=PluginRunState.Failed)
                    throw new Exception("disposed plugin still registered");
            }
            Console.WriteLine($"after shutdown: disposals={Count("review-dispose")}");
            if(Count("review-dispose")!=1) throw new Exception("duplicate disposal");
            return;
        }
        Profile(true);
        WeakReference[] scenes;
        using(var host=Start())
        {
            var resource=game.handles.Last();
            resource.Fail=true;
            Profile(false);
            try {host.ReloadProfile();} catch(InvalidOperationException e) {Console.WriteLine(e.Message);}
            Console.WriteLine($"release exception: released={resource.Released}, state={host.GetStates()["review"].State}, logged={Count("review-cleanup")}");
            if(host.GetStates()["review"].State!=PluginRunState.Failed) throw new Exception("unreported cleanup failure");
            resource.Fail=false; host.ReloadProfile();
            if(!resource.Released || Count("review-dispose")!=1) throw new Exception("missing release retry or duplicate plugin cleanup");
            Console.WriteLine($"retried on reload: {resource.Released}");
            scenes=game.Scenes(10000);
            Console.WriteLine($"distinct presenters after GC: {Survivors(scenes)}/{scenes.Length}, replay records={LiveGameState.Calls("SetLyricsActive").Length}");
            game.EndScenes(scenes);
            Console.WriteLine($"after OnDestroy and GC: {Survivors(scenes)}, replay records={LiveGameState.Calls().Length}");
            if(Survivors(scenes)!=0 || LiveGameState.Calls().Length!=0) throw new Exception("retained scene");
            Profile(true); host.ReloadProfile(); host.EnableRuntimeControl();
            var warm=RuntimeClient.SendAsync(root,"status");
            var wait=Stopwatch.StartNew();
            while(!warm.IsCompleted && wait.ElapsedMilliseconds<3000) {host.Pump(); Thread.Sleep(2);}
            if (warm.GetAwaiter().GetResult()?.Success != true) throw new Exception("runtime command pipe unavailable");
            wait.Restart();
            try { RuntimeClient.SendAsync(root,"reload-resources","review").GetAwaiter().GetResult(); }
            catch(Exception e) {Console.WriteLine($"no Update for {wait.ElapsedMilliseconds} ms: {e.GetType().Name}");}
            Thread.Sleep(500);
            Console.WriteLine($"reload calls before resuming: {Count("review-reload")}");
            host.Pump();
            Console.WriteLine($"reload calls after resuming: {Count("review-reload")}");
            if(Count("review-reload")!=0) throw new Exception("late command execution");
        }
        Console.WriteLine($"presenters after host.Dispose and GC: {Survivors(scenes)}");
        var catalog=Catalog.Discover(packages,Console.WriteLine);
        Console.WriteLine($"real package count: {catalog.Count}");
        Measure("catalog discovery",30,()=>Catalog.Discover(packages,_=>{}));
        using(var host=Start())
        {
            Measure("empty Pump",200000,host.Pump);
            Measure("status snapshot",1000,()=>{host.DescribeStatus(); host.GetWarnings(); host.GetStates();});
        }
        var path=Path.Combine(data,"sample.log");
        Measure("synchronous log write",1000,()=>File.AppendAllText(path,$"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {PluginLog.Normalize("framework: sample")}"+Environment.NewLine));
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint w,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint w,out Rect area);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint w);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint w);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint w);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint w,int command);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint w,uint message,nint wp,nint lp);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(nint process,uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int X,Y,Width,Height; }
    private delegate nint Window();
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint Proc;
        public int ClassExtra,WindowExtra;
        public nint Instance,Icon,Cursor,Background,Menu;
        public string Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X,Y,Private;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern ushort RegisterClassW(ref WindowClass value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern nint CreateWindowExW(int extra,string cls,string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint w);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint w,uint msg,nint wp,nint lp);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message m,nint w,uint first,uint last,uint mode);

    private static void Shortcut(nint source)
    {
        var keys=new byte[256];
        if(!GetKeyboardState(keys)) throw new InvalidOperationException("keyboard state");
        var local=(byte[])keys.Clone(); local[0x11]=0x80;
        try
        {
            SetKeyboardState(local);
            if(!PostMessageW(source,0x100,'U',0) || !PeekMessageW(out var msg,source,0x100,0x100,1) || msg.Id!=0)
                throw new InvalidOperationException("Ctrl+U not consumed on mock window");
        }
        finally {SetKeyboardState(keys);}
    }

    // Run directly against the production DLLs in a separate process with no Unity or DXGI test fixture.
    public static void WindowReview(string output,string versionDll,string packages)
    {
        DrawSettings(packages,1);
        DrawSettings(packages,2);
        var root=Directory.CreateDirectory(Path.Combine(output,"manager-"+Guid.NewGuid().ToString("N"))).FullName;
        foreach(var source in Directory.GetDirectories(packages))
        {
            var manifest=Path.Combine(source,"plugin.json");
            if(!File.Exists(manifest)) continue;
            var target=Directory.CreateDirectory(Path.Combine(root,"plugins",Path.GetFileName(source))).FullName;
            File.Copy(manifest,Path.Combine(target,"plugin.json"));
        }
        var library=NativeLibrary.Load(versionDll);
        var window=Marshal.GetDelegateForFunctionPointer<Window>(NativeLibrary.GetExport(library,"GkmsOverlayWindow"));
        void Until(Func<bool> ok,string operation)
        {
            if(!SpinWait.SpinUntil(ok,5000)) throw new TimeoutException(operation);
        }
        using var process=Process.GetCurrentProcess();
        var cls=new WindowClass{Name="UnityWndClass",Instance=process.MainModule!.BaseAddress,
            Proc=NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"),"DefWindowProcW")};
        if(RegisterClassW(ref cls)==0) throw new InvalidOperationException("register independent input source");
        var inputWindow=CreateWindowExW(0,cls.Name,"Input source",0,0,0,320,550,0,0,cls.Instance,0);
        if(inputWindow==0) throw new InvalidOperationException("create independent input source");
        using var overlay=new GameOverlay(root,versionDll,Console.WriteLine);
        var w=window();
        var watch=Stopwatch.StartNew();
        Shortcut(inputWindow);
        Until(()=>overlay.RenderedFrames>0 && IsWindowVisible(w),"first visible DX11 frame");
        Console.WriteLine($"first frame with 14 manifests: {watch.ElapsedMilliseconds} ms");
        Thread.Sleep(500);
        var before=GetGuiResources(process.Handle,1);
        var frames=overlay.RenderedFrames;
        SendMessageW(w,0x231,0,0);
        watch.Restart();
        for(int i=0;i<80;i++)
        {
            if(!SetWindowPos(w,0,0,0,840+i%20*14,650+i%20*7,0x16)) throw new InvalidOperationException("resize");
        }
        SendMessageW(w,0x232,0,0);
        GetClientRect(w,out var size);
        Console.WriteLine($"80 interactive sizes: {watch.ElapsedMilliseconds} ms, {overlay.RenderedFrames-frames} frames, final client {size.Width}x{size.Height}");
        for(int round=1;round<=7;round++)
        {
            SendMessageW(w,0x231,0,0);
            for(int i=0;i<80;i++)
                if(!SetWindowPos(w,0,0,0,840+i%20*14,650+i%20*7,0x16)) throw new InvalidOperationException("repeat resize");
            SendMessageW(w,0x232,0,0);
            Thread.Sleep(150);
            GC.Collect(); GC.WaitForPendingFinalizers();
            process.Refresh();
            Console.WriteLine($"resize round {round+1}: USER {GetGuiResources(process.Handle,1)}, GDI {GetGuiResources(process.Handle,0)}, handles {process.HandleCount}, private MiB {process.PrivateMemorySize64>>20}");
        }
        ShowWindowAsync(w,3);
        Until(()=>IsZoomed(w),"maximize");
        frames=overlay.RenderedFrames;
        Until(()=>overlay.RenderedFrames>frames,"maximized frame");
        GetClientRect(w,out size);
        Console.WriteLine($"maximized client: {size.Width}x{size.Height}");
        ShowWindowAsync(w,6);
        Until(()=>IsIconic(w),"minimize");
        Thread.Sleep(150);
        frames=overlay.RenderedFrames; Thread.Sleep(350);
        Console.WriteLine($"frames while minimized: {overlay.RenderedFrames-frames}");
        if (overlay.RenderedFrames != frames) throw new Exception("minimized manager kept rendering");
        overlay.SetVisible(true);
        Until(()=>!IsIconic(w) && overlay.RenderedFrames>frames,"restore");
        SendMessageW(w,0x10,0,0);
        Until(()=>!IsWindowVisible(w),"close");
        Thread.Sleep(150);
        frames=overlay.RenderedFrames;
        process.Refresh();
        var cpu=process.TotalProcessorTime;
        Thread.Sleep(1200);
        process.Refresh();
        Console.WriteLine($"hidden 1200 ms: {overlay.RenderedFrames-frames} frames, process CPU {(process.TotalProcessorTime-cpu).TotalMilliseconds:F1} ms");
        if (overlay.RenderedFrames != frames) throw new Exception("hidden manager kept rendering");
        watch.Restart();
        Shortcut(inputWindow);
        Until(()=>overlay.RenderedFrames>frames,"reopen");
        Console.WriteLine($"warm reopen: {watch.ElapsedMilliseconds} ms");
        SendMessageW(w,0x10,0,0);
        for(int round=0;round<3;round++)
        {
            for(int i=0;i<5;i++)
            {
                frames=overlay.RenderedFrames;
                Shortcut(inputWindow);
                Until(()=>overlay.RenderedFrames>frames && IsWindowVisible(w),"repeat shortcut");
                SendMessageW(w,0x10,0,0);
                Until(()=>!IsWindowVisible(w),"repeat close");
            }
            Thread.Sleep(250);
            process.Refresh();
            Console.WriteLine($"reopen round {round+1}: USER {GetGuiResources(process.Handle,1)}, GDI {GetGuiResources(process.Handle,0)}, handles {process.HandleCount}, private MiB {process.PrivateMemorySize64>>20}");
        }
        DestroyWindow(inputWindow);
        Console.WriteLine($"same HWND={w==window()}, USER objects {before} -> {GetGuiResources(process.Handle,1)}");
    }
    private static unsafe void DrawSettings(string packages,float dpi)
    {
        var imgui=ImGuiNET.ImGui.CreateContext();
        try
        {
            Gkms.Manager.ImGuiAppearance.Configure(dpi);
            var io=ImGuiNET.ImGui.GetIO();
            io.DisplaySize=new(1050,750);
            io.Fonts.GetTexDataAsAlpha8(out byte* _,out int width,out int height,out _);
            Console.WriteLine($"Font texture {width} x {height}, {width*height/1048576d:F2} MiB");
            if(dpi>1) return;
            var catalog=Catalog.Discover(packages,Console.WriteLine);
            foreach(var item in catalog.Values)
            {
                if(!item.Manifest.HasSettingsUi) continue;
                using var session=new SettingsUiSession(item,"zh-CN",()=>default,(_,_)=>{},_=>Task.FromResult(""),Console.WriteLine);
                session.OpenConfigUi();
                Measure(item.Manifest.Id,150,()=>
                {
                    ImGuiNET.ImGui.NewFrame();
                    ImGuiNET.ImGui.SetNextWindowSize(io.DisplaySize);
                    ImGuiNET.ImGui.Begin("Review");
                    if(!session.DrawFrame() || !session.DrawResourceSettings()) throw new Exception(session.Fault);
                    ImGuiNET.ImGui.End();
                    ImGuiNET.ImGui.Render();
                });
            }
        }
        finally { ImGuiNET.ImGui.DestroyContext(imgui); }
    }
    public static unsafe void SearchReview(string output)
    {
        var root=Directory.CreateDirectory(Path.Combine(output,"catalog-"+Guid.NewGuid().ToString("N"))).FullName;
        var context=ImGui.CreateContext();
        try
        {
            ImGuiAppearance.Configure();
            var io=ImGui.GetIO(); io.DisplaySize=new(1100,780);
            io.Fonts.GetTexDataAsAlpha8(out byte* _,out _,out _,out _);
            var source=new PluginSource("offline","本机","https://example.invalid/index.json");
            foreach(var n in new[]{4,200})
            {
                var items=Enumerable.Range(0,1000).Select(i=>new RepositoryPlugin($"plugin-{i}",i==0?"回忆卡 HIF 图标":$"Tool {i}","1.0.0",2,"Author","说明","test.zip"){
                    Category=i==0?"游戏辅助":i%2==0?" 游戏辅助 ":$"异名{i}",
                    Tags=Enumerable.Range(0,n).Select(j=>j==0?"培育":j==1?" 培育 ":j==2?"FPS":j==3?"fps":"tag"+j).ToArray()
                }).ToArray();
                var bytes=JsonSerializer.SerializeToUtf8Bytes(new RepositoryIndex(1,"Review",items));
                var parsed=PluginRepositoryFormat.Parse(bytes);
                Console.WriteLine($"{n} tags x 1000, compact JSON {bytes.Length} bytes, parsed categories {parsed.Select(x=>x.Category).Distinct().Count()}");
                using var panel=new PluginRepositoryPanel(root,()=>{},()=>{},Console.WriteLine);
                void Set(string name,object value)=>typeof(PluginRepositoryPanel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(panel,value);
                Set("initialized",true);
                var display=parsed.Select(p=>new PluginOffer(source,p.ForDisplay())).ToArray();
                if(display.Any(o=>o.Plugin.Tags.Length!=Math.Min(5,n-2) || o.Plugin.MoreTags!=(n-2>5))) throw new Exception("tag trimming");
                if(n>7 && (!display[0].Plugin.Matches("tag6") || display[0].Plugin.Matches("tag7"))) throw new Exception("fifth/sixth tag boundary");
                Set("results",new[]{new RepositoryResult(source,display)});
                Set("selection","offline/plugin-0");
                void Draw()
                {
                    ImGui.NewFrame();
                    ImGui.SetNextWindowSize(io.DisplaySize);
                    ImGui.Begin("Review");
                    panel.DrawLibrary(); ImGui.End(); ImGui.Render();
                }
                Set("search","培育");
                var clock=Stopwatch.StartNew();
                Draw();
                var groups=parsed.Select(p=>PluginSearch.For(p).Group).Distinct().ToArray();
                Console.WriteLine($"first draw and grouping: {clock.Elapsed.TotalMilliseconds:F1} ms, groups={string.Join("/",groups)}, effective tags={string.Join("/",PluginSearch.For(parsed[0]).Tags)}");
                Measure("catalog broad query + selected details",20,Draw);
                var changing=false;
                Measure("catalog re-filter",20,()=>{changing=!changing;Set("search",changing?"tool":"培育");Draw();});
                Set("search","tag199");
                Measure("catalog last keyword",20,Draw);
                Set("search","回忆卡 培育");
                Measure("catalog multiword",20,Draw);
                var noisy=parsed[1] with { Tags=new[]{"hif","HIF","   ",new string('a',40),"HIF"} };
                var terms=PluginSearch.Words("HIF");
                var rows=typeof(PluginRepositoryPanel).GetField("rows",BindingFlags.Instance|BindingFlags.NonPublic)!;
                int RowCount()=>((Array)rows.GetValue(panel)!).Length;
                if(RowCount()!=1 || groups.Length!=2 || PluginSearch.For(noisy).Tags.Length!=1 ||
                   PluginSearch.For(noisy).Rank(terms)<=PluginSearch.For(parsed[0]).Rank(terms) ||
                   parsed.Any(p=>p.Matches("tag199"))) throw new Exception("ranking or tag cleanup failed");
                Set("search",""); Set("categoryFilter","游戏辅助"); Set("tagFilter","fps"); Draw();
                if(RowCount()!=500) throw new Exception("category + exact tag");
                Set("tagFilter","fp"); Draw();
                if(RowCount()!=0) throw new Exception("exact tag accepted substring");
                Console.WriteLine($"matches late tag {parsed.Count(p=>p.Matches("tag199"))}, cross-field {parsed.Count(p=>p.Matches("回忆卡 培育"))}");
            }
        }
        finally {ImGui.DestroyContext(context);}
    }
    private static void Measure(string description,int n,Action action)
    {
        for(int i=0;i<5;i++) action();
        var watch=Stopwatch.StartNew();
        var start=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<n;i++) action();
        var allocated=GC.GetAllocatedBytesForCurrentThread()-start;
        Console.WriteLine($"{description} x{n}: {watch.Elapsed.TotalMilliseconds:F2} ms, {allocated/(double)n:F1} bytes/call");
    }
}
