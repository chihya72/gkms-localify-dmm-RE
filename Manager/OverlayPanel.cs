using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json.Nodes;
using Gkms.Host;
using ImGuiNET;

namespace Gkms.Manager;

internal sealed class OverlayPanel : IDisposable
{
    private static readonly string WindowTitle=$"Gakumas Localify RE v{typeof(OverlayPanel).Assembly.GetName().Version?.ToString(3)}###manager";
    private readonly string root,packagesPath;
    private readonly Action<string> log;
    private readonly ConcurrentQueue<Action> completed=new();
    private readonly ImGuiFilePicker picker=new();
    private readonly OutputLogPanel outputLog;
    private readonly PluginRepositoryPanel repositories;
    private readonly object lifetime=new();
    private IReadOnlyDictionary<string,Package> catalog=new Dictionary<string,Package>();
    private readonly Dictionary<string,bool> pending=new();
    private HashSet<string> enabled=new();
    private SettingsUiSession? session;
    private readonly Dictionary<string,ResourceUpdatePanel> updates=new();
    private PluginInstallation.Prepared? prepared;
    private string selected="",filter="",status="";
    private string[] active=Array.Empty<string>();
    private Dictionary<string,string[]> warnings=new();
    private Dictionary<string,PluginRuntimeStatus> runtimeStates=new();
    private bool connected, pollingStatus;
    private int runtimeRevision;
    private DateTime nextStatusPoll;
    private bool busy,confirmInstall,confirmRemove;
    private bool disposed;
    private Task? operation;
    private string? observedProfile;
    private DateTime nextProfilePoll;
    public OverlayPanel(string root,Action<string> log,string? packagesPath=null)
    {
        this.root=root; this.log=log; this.packagesPath=packagesPath??Path.Combine(root,"plugins"); outputLog=new(root); UiText.Load(root); Refresh();
        repositories=new(root,CloseSettings,Refresh,log);
    }
    public string Status { get=>status; set=>status=value; }
    private void Refresh()
    {
        CloseSettings(); var issues=new List<string>(); catalog=Catalog.Discover(packagesPath,issues.Add);
        foreach(var (id,update) in updates.ToArray())
            if(!update.Busy && (!catalog.TryGetValue(id,out var package) || package.Directory!=update.PackageDirectory))
            {update.Dispose(); updates.Remove(id);}
        var path=Path.Combine(root,"profile.json");
        try
        {
            observedProfile=File.Exists(path)?File.ReadAllText(path):"";
            enabled=Catalog.ReadProfile(path,catalog).Enabled.ToHashSet();
        }
        catch(Exception error) when(error is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            observedProfile=null;
            issues.Add("请修复 profile.json 后重新加载配置。"+error.GetBaseException().Message);
        }
        foreach(var id in pending.Keys.Where(id=>!catalog.ContainsKey(id) && !enabled.Contains(id)).ToArray()) pending.Remove(id);
        status=string.Join("\n",issues);
        repositories?.SyncLocal();
    }
    private void CloseSettings() { session?.Dispose(); session=null; }
    private void Select(string id) { if(selected==id) return; CloseSettings(); selected=id; }
    private void Run(Func<Task<Action>> work)
    {
        if(busy) return; busy=true;
        operation=Task.Run(async()=>
        {
            try {var next=await work(); completed.Enqueue(next);}
            catch(Exception e) {log("[Error] "+e); completed.Enqueue(()=>status=e.GetBaseException().Message);}
            finally {completed.Enqueue(()=>busy=false);}
        });
    }
    private void Runtime(string command,string? id=null) => Run(async()=>
    { var reply=await RuntimeClient.SendAsync(root,command,id); return ()=>ApplyReply(reply); });
    private void ApplyReply(RuntimeReply? reply, bool showMessage=true)
    {
        runtimeRevision++;
        if(showMessage || (reply==null && connected)) status=reply?.Message??UiText.Offline;
        else if(reply!=null && !connected && status==UiText.Offline) status="";
        connected=reply!=null;
        active=reply?.Active??Array.Empty<string>(); warnings=reply?.Warnings??new();
        runtimeStates=reply?.States??new();
    }
    private void PollStatus()
    {
        if(busy || pollingStatus || DateTime.UtcNow<nextStatusPoll) return;
        nextStatusPoll=DateTime.UtcNow.AddSeconds(1); pollingStatus=true;
        var revision=runtimeRevision;
        _=Task.Run(async()=>
        {
            RuntimeReply? reply=null;
            try { reply=await RuntimeClient.SendAsync(root,"status"); }
            catch(Exception error) { log("[Error] 读取插件状态失败: "+error.GetBaseException().Message); }
            var result=reply;
            completed.Enqueue(()=>{pollingStatus=false; if(!busy && revision==runtimeRevision) ApplyReply(result,false);});
        });
    }
    public bool Draw()
    {
        while(completed.TryDequeue(out var done)) done();
        PollStatus();
        if (!busy && DateTime.UtcNow >= nextProfilePoll)
        {
            nextProfilePoll = DateTime.UtcNow.AddSeconds(1);
            try
            {
                var file = Path.Combine(root, "profile.json");
                var contents = File.Exists(file) ? File.ReadAllText(file) : "";
                if (contents != observedProfile)
                {
                    // Refresh the persisted selection without discarding unsaved local edits.
                    var profile = Catalog.ReadProfile(file, catalog);
                    enabled = profile.Enabled.ToHashSet();
                    observedProfile = contents;
                    Runtime("status");
                }
            }
            catch (Exception error) { status = "profile.json 读取失败。"+error.GetBaseException().Message; }
        }
        repositories.Process();
        foreach(var update in updates.Values) update.ProcessUpdates();
        var io=ImGui.GetIO();
        ImGui.SetNextWindowPos(Vector2.Zero,ImGuiCond.Always);
        ImGui.SetNextWindowSize(io.DisplaySize,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,0f);
        var draw=ImGui.Begin(WindowTitle,ImGuiWindowFlags.NoTitleBar|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoMove|
            ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoBringToFrontOnFocus);
        ImGui.PopStyleVar();
        if(!draw) {ImGui.End(); return true;}
        ImGuiAppearance.ModalCenter=ImGui.GetWindowPos()+ImGui.GetWindowSize()*.5f;
        ImGui.TextDisabled("Ctrl+U  ·  Dear ImGui"); ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Max(90,ImGui.GetFontSize()*5));
        if(ImGui.BeginCombo("##language",UiText.Language))
        {
            foreach(var language in UiText.Languages)
            {
                if(ImGui.Selectable(language,language==UiText.Language) && language!=UiText.Language)
                {CloseSettings(); UiText.Select(language);}
                if(language==UiText.Language) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        ImGui.Separator();
        if(ImGui.BeginTabBar("manager-pages"))
        {
            if(ImGui.BeginTabItem(UiText.T("已安装","已安裝","Installed","インストール済み")))
            { DrawInstalled(); ImGui.EndTabItem(); }
            if(ImGui.BeginTabItem(UiText.T("插件库","外掛程式庫","Plugin catalog","プラグイン一覧")))
            { ImGui.BeginDisabled(busy || updates.Values.Any(u=>u.Busy)); repositories.DrawLibrary(); ImGui.EndDisabled(); ImGui.EndTabItem(); }
            if(ImGui.BeginTabItem(UiText.T("订阅源","訂閱來源","Repositories","リポジトリ")))
            { ImGui.BeginDisabled(busy); repositories.DrawSources(); ImGui.EndDisabled(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
        ImGui.End();
        DrawConfirmations(); picker.Draw(); outputLog.Draw(); return true;
    }
    private void DrawInstalled()
    {
        ImGui.BeginDisabled(repositories.Changing);
        ImGui.BeginDisabled(busy);
        if(ImGui.Button(UiText.T("安装插件","安裝插件","Install plugin","プラグイン追加"))) picker.Open(UiText.T("选择本地插件 ZIP 安装包","選擇本機插件 ZIP 安裝包","Choose a local plugin ZIP package","ローカルプラグイン ZIP を選択"),path=>Run(async()=>
        {
            var package=await Task.Run(()=>PluginInstallation.Prepare(root,path));
            lock(lifetime) {if(disposed) {package.Dispose(); return ()=>{};} prepared=package;}
            return ()=>confirmInstall=true;
        }));
        ImGui.SameLine();
        if(ImGui.Button(UiText.T("刷新列表","重新整理","Refresh","一覧更新"))) Run(async()=>{await Task.Run(()=>PluginInstallation.Cleanup(root)); return Refresh;});
        ImGui.SameLine(); if(ImGui.Button(UiText.T("重载配置","重新載入設定","Reload config","設定再読込"))) Runtime("reload-profile");
        ImGui.SameLine(); if(ImGui.Button(UiText.T("输出日志","輸出日誌","Output logs","ログ出力"))) outputLog.Open();
        ImGui.EndDisabled();
        ImGui.Separator();
        var width=Math.Clamp(ImGui.GetContentRegionAvail().X*.36f,190,Math.Max(360,ImGui.GetFontSize()*18));
        ImGui.BeginChild("plugins",new Vector2(width,-75),true);
        ImGui.SetNextItemWidth(-1); ImGui.InputTextWithHint("##filter",UiText.T("搜索插件","搜尋插件","Search plugins","プラグイン検索"),ref filter,256);
        ImGui.BeginDisabled(busy);
        var words=PluginSearch.Words(filter);
        int Rank(string id) => catalog.TryGetValue(id,out var entry)?PluginSearch.For(entry.Manifest).Rank(words):
            words.All(w=>id.Contains(w,StringComparison.OrdinalIgnoreCase))?1:-1;
        var ids=catalog.Keys.Union(enabled).OrderBy(id=>id);
        foreach(var id in words.Length==0 ? ids.AsEnumerable() : ids.Select(id=>(id,rank:Rank(id))).Where(x=>x.rank>=0).OrderBy(x=>x.rank).Select(x=>x.id))
        {
            var package=catalog.GetValueOrDefault(id); var name=package?.Manifest.DisplayName(UiText.Language)??id+" (?)";
            ImGui.PushID(id);
            var on=pending.GetValueOrDefault(id,enabled.Contains(id));
            if(ImGui.Checkbox("##enabled",ref on)) {if(on==enabled.Contains(id)) pending.Remove(id); else pending[id]=on;}
            ImGui.SameLine(); if(ImGui.Selectable(name,selected==id)) Select(id);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip(id+" · "+package?.Manifest.Version);
            ImGui.PopID();
        }
        ImGui.EndDisabled(); ImGui.EndChild(); ImGui.SameLine();
        ImGui.BeginChild("detail",new Vector2(0,-75),true);
        if(catalog.TryGetValue(selected,out var current)) DrawDetails(current);
        else Gkms.Sdk.PluginUiText.Wrapped(UiText.T("选择插件查看说明并编辑插件配置。","選擇插件查看說明與外掛設定。","Select a plugin to view details and edit its settings.","プラグインを選択して個別設定を編集してください。"));
        ImGui.EndChild();
        ImGui.Separator(); ImGui.BeginDisabled(busy || pending.Count==0);
        if(ImGui.Button(UiText.T("保存功能开关","儲存功能開關","Save switches","有効状態を保存")))
        {
            var changes=new Dictionary<string,bool>(pending); var snapshot=catalog;
            Run(async()=>{ProfileEditor.Apply(root,snapshot,changes); var reply=await RuntimeClient.SendAsync(root,"reload-profile"); return ()=>{pending.Clear(); Refresh(); ApplyReply(reply);};});
        }
        ImGui.EndDisabled(); ImGui.SameLine(); ImGui.TextDisabled(busy?UiText.T("处理中…","處理中…","Working…","処理中…"):pending.Count>0?$"{pending.Count} "+UiText.T("项未保存","項未儲存","unsaved","未保存"):"");
        Gkms.Sdk.PluginUiText.Wrapped(status); ImGui.EndDisabled();
    }
    private void DrawDetails(Package package)
    {
        var m=package.Manifest;
        if(Catalog.Supports(m.ApiVersion) && m.HasSettingsUi && session==null) try
        {
            session=new SettingsUiSession(package,UiText.Language,
                ()=>Catalog.ReadProfile(Path.Combine(root,"profile.json"),catalog).Settings?.GetValueOrDefault(m.Id)??default,
                (values,replace)=>{ProfileEditor.Apply(root,catalog,new Dictionary<string,bool>(),replace:new(m.Id,JsonNode.Parse(values.GetRawText())!.AsObject()),merge:!replace); Runtime("reload-profile");},
                async token=>(await RuntimeClient.SendAsync(root,"reload-resources",m.Id).WaitAsync(token))?.Message??UiText.Offline,log);
            session.OpenConfigUi();
        }
        catch(Exception e) {session?.Dispose(); session=null; status=e.GetBaseException().Message;}
        ImGui.TextUnformatted(m.DisplayName(UiText.Language)); ImGui.TextDisabled($"{m.Id} · {m.Version} · API {m.ApiVersion}");
        DrawPluginState(m.Id);
        Gkms.Sdk.PluginUiText.Wrapped(m.Description??"");
        DrawCapability(UiText.T("插件热启停","外掛即時啟停","Plugin hot toggle","プラグイン即時切替"), m.SupportsHotEnable && m.SupportsHotDisable);
        DrawCapability(UiText.T("资源热重载","資源即時重載","Resource hot reload","リソース即時再読込"), m.CanReloadResources);
        ImGui.BeginDisabled(busy);
        ImGui.BeginDisabled(updates.GetValueOrDefault(m.Id)?.Busy==true);
        if(ImGui.Button(UiText.T("卸载插件","解除安裝","Uninstall","削除"))) confirmRemove=true;
        ImGui.EndDisabled();
        if(session?.CanSaveSettings==true)
        {
            ImGui.SameLine();
            if(ImGui.Button(UiText.T("保存配置","儲存設定","Save settings","設定を保存")))
                try {session.SaveSettings(); status=UiText.T("配置已保存。","設定已儲存。","Settings saved.","設定を保存しました。");}
                catch(Exception e) {status=e.GetBaseException().Message;}
        }
        if(m.CanReloadResources)
        {
            ImGui.SameLine(); ImGui.BeginDisabled(!connected || !active.Contains(m.Id));
            if(ImGui.Button(UiText.T("重载资源","重新載入資源","Reload resources","リソース再読込"))) Runtime("reload-resources",m.Id);
            ImGui.EndDisabled();
        }
        ImGui.EndDisabled(); ImGui.Separator();
        if(!Catalog.Supports(m.ApiVersion)) {Gkms.Sdk.PluginUiText.Wrapped("API incompatible"); return;}
        if(!m.HasSettingsUi && m.ResourceUpdater==null) return;
        if(!ImGui.BeginTabBar("details")) return;
        if(ImGui.BeginTabItem(UiText.T("插件配置","外掛設定","Plugin settings","プラグイン設定")))
        {
            ImGui.BeginDisabled(busy);
            if(session!=null && !session.DrawFrame()) throw new InvalidOperationException(session.Fault);
            ImGui.EndDisabled();
            if(m.ResourceUpdater!=null)
            {
                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                ImGui.TextUnformatted(UiText.T("资源更新","資源更新","Resource updates","リソース更新"));
                if(!updates.TryGetValue(m.Id,out var resources)) updates[m.Id]=resources=new ResourceUpdatePanel(package,root,log);
                ImGui.PushID("resource-update");
                ImGui.BeginDisabled(busy);
                if(session!=null && !session.DrawResourceSettings()) throw new InvalidOperationException(session.Fault);
                ImGui.EndDisabled();
                ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
                resources.Draw(); ImGui.PopID();
            }
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }
    private static void DrawCapability(string label, bool? supported)
    {
        ImGui.TextUnformatted(label+":"); ImGui.SameLine();
        var color=supported==true?new Vector4(.4f,.85f,.6f,1):supported==false?new Vector4(1,.4f,.4f,1):new Vector4(.65f,.65f,.65f,1);
        ImGui.TextColored(color,supported==true?UiText.T("支持","支援","Yes","対応"):
            supported==false?UiText.T("不支持","不支援","No","非対応"):UiText.T("无参数","無參數","No settings","設定なし"));
    }
    private void DrawPluginState(string id)
    {
        if(!connected) { ImGui.TextDisabled(UiText.T("未连接","未連線","Disconnected","未接続")); return; }
        if(!runtimeStates.TryGetValue(id,out var state))
        {
            var issues=warnings.GetValueOrDefault(id)??Array.Empty<string>();
            state=new(issues.Length>0?PluginRunState.Failed:active.Contains(id)?PluginRunState.Running:PluginRunState.Disabled,active.Contains(id),issues);
        }
        var label=state.State switch
        {
            PluginRunState.Running=>UiText.T("运行中","執行中","Running","稼働中"),
            PluginRunState.RestartRequired=>UiText.T("待重启","待重啟","Restart required","再起動待ち"),
            PluginRunState.Failed=>UiText.T("失败","失敗","Failed","失敗"),
            _=>UiText.T("已停用","已停用","Disabled","無効")
        };
        var color=state.State switch
        {
            PluginRunState.Running=>new Vector4(.4f,.85f,.6f,1),
            PluginRunState.Failed=>new Vector4(1,.4f,.4f,1),
            PluginRunState.RestartRequired=>new Vector4(1,.7f,.3f,1),
            _=>new Vector4(.65f,.65f,.65f,1)
        };
        ImGui.TextColored(color,label);
        if(state.State==PluginRunState.Failed)
            foreach(var detail in state.Details) Gkms.Sdk.PluginUiText.Wrapped(detail);
    }
    private void DrawConfirmations()
    {
        var installTitle=UiText.T("安装插件","安裝插件","Install plugin","プラグイン追加")+"###install-plugin";
        var removeTitle=UiText.T("卸载插件","解除安裝","Uninstall plugin","プラグイン削除")+"###uninstall-plugin";
        if(confirmInstall) {confirmInstall=false; ImGui.OpenPopup(installTitle);}
        bool modalOpen=true;
        ImGuiAppearance.PrepareModal();
        if(ImGui.BeginPopupModal(installTitle,ref modalOpen,ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove))
        {
            ImGuiAppearance.PlaceModal();
            if(prepared!=null)
            {
                Gkms.Sdk.PluginUiText.Wrapped(prepared.Manifest.DisplayName(UiText.Language)+" · "+prepared.Manifest.Version);
                ImGui.BeginChild("install-description",new Vector2(0,Math.Min(180*ImGui.GetFontSize()/18,ImGui.GetIO().DisplaySize.Y*.25f)));
                Gkms.Sdk.PluginUiText.Wrapped(prepared.Manifest.Description??"");
                ImGui.EndChild();
                Gkms.Sdk.PluginUiText.Wrapped(UiText.T("安装后默认停用，配置与资源分别保存。","安裝後預設停用。","Installed plugins are disabled by default.","追加直後は無効です。"));
                if(ImGui.Button(UiText.T("确认安装","確認安裝","Install","追加")))
                {var package=prepared; prepared=null; ImGui.CloseCurrentPopup(); Run(async()=>{using(package){var installed=await Task.Run(()=>PluginInstallation.Install(package)); return ()=>{Refresh(); Select(installed.Manifest.Id);};}});}
            }
            ImGui.SameLine(); if(ImGui.Button(UiText.Cancel)) {prepared?.Dispose(); prepared=null; ImGui.CloseCurrentPopup();}
            ImGui.EndPopup();
        }
        if(!modalOpen) {prepared?.Dispose(); prepared=null;}
        modalOpen=true;
        if(confirmRemove) {confirmRemove=false; ImGui.OpenPopup(removeTitle);}
        ImGuiAppearance.PrepareModal();
        if(ImGui.BeginPopupModal(removeTitle,ref modalOpen,ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoMove))
        {
            ImGuiAppearance.PlaceModal();
            Gkms.Sdk.PluginUiText.Wrapped(catalog.GetValueOrDefault(selected)?.Manifest.DisplayName(UiText.Language)??selected);
            Gkms.Sdk.PluginUiText.Wrapped(UiText.T("将停用并卸载此插件。该插件的配置和数据（含资源文件）会保留，重新安装后可继续使用。","將停用並解除安裝此外掛。保留此外掛的設定和資料（含資源檔案），重新安裝後可繼續使用。","Disable and uninstall this plugin? Its settings and data (including resource files) will be kept for reinstallation.","このプラグインを無効化して削除します。設定とデータ（リソースを含む）は再インストール用に保持します。"));
            if(ImGui.Button(UiText.T("确认卸载","確認解除安裝","Uninstall","削除")))
            {var id=selected; CloseSettings(); if(updates.Remove(id,out var update)) update.Dispose(); ImGui.CloseCurrentPopup(); Run(async()=>{var removed=await PluginInstallation.UninstallAsync(root,id); return ()=>{pending.Remove(id); Select(""); Refresh(); if(!removed) status=UiText.T("已停用；占用文件将在下次启动后清理。","已停用；下次啟動清理檔案。","Disabled; locked files will be cleaned up next launch.","無効化済み。使用中のファイルは次回起動後に削除します。");};});}
            ImGui.SameLine(); if(ImGui.Button(UiText.Cancel)) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }
    public void Dispose()
    {
        repositories.Dispose();
        CloseSettings(); lock(lifetime) {disposed=true; prepared?.Dispose(); prepared=null;}
        foreach(var update in updates.Values) update.Dispose(); updates.Clear();
        // Package transactions already running finish on their worker; they retain
        // their own prepared package and lock until completion.
    }
}
