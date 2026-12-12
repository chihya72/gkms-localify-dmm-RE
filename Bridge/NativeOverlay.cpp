// Dedicated Win32 manager and DX11 renderer. No Unity swap chain or render callbacks.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <imm.h>
#pragma comment(lib, "imm32.lib")
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <atomic>
#include <vector>
#include <algorithm>
#include <iterator>
using Microsoft::WRL::ComPtr;
#define OVERLAY_API extern "C" __declspec(dllexport)

struct OverlayInput { UINT message; WPARAM wparam; LPARAM lparam; };
struct OverlayCommand { float clip[4]; void* texture; UINT count,index,vertex; void* callback; void* list; void* command; };
struct OverlayList { const void* vertices; int vertexCount; const void* indices; int indexCount; const OverlayCommand* commands; int commandCount; };
struct OverlayDraw { float x,y,width,height,scaleX,scaleY; int listCount; const OverlayList* lists; };
using FrameCallback=int(__cdecl*)(int,int,float,float,int);
namespace {
FrameCallback frameCallback{};
std::atomic<bool> visible{};
std::atomic<HWND> panelWindow{},gameWindow{};
HWND testWindow{};
HHOOK shortcutHook{};
constexpr UINT toggleMessage=WM_APP+157, stopMessage=WM_APP+158;
constexpr wchar_t panelClass[]=L"GkmsLocalifyRE.Settings";
std::vector<OverlayInput> inputs;
ComPtr<IDXGISwapChain> currentChain;
ComPtr<ID3D11Device> device;
ComPtr<ID3D11DeviceContext> immediate;
ComPtr<ID3D11RenderTargetView> target;
ComPtr<ID3D11VertexShader> vertexShader;
ComPtr<ID3D11PixelShader> pixelShader,fontShader;
ComPtr<ID3D11InputLayout> layout;
ComPtr<ID3D11Buffer> vertices,indices,constants;
ComPtr<ID3D11SamplerState> sampler;
ComPtr<ID3D11BlendState> blend;
ComPtr<ID3D11DepthStencilState> depth;
ComPtr<ID3D11RasterizerState> raster;
ComPtr<ID3D11ShaderResourceView> font;
int vertexCapacity{},indexCapacity{},generation{};
LARGE_INTEGER frequency{},lastFrame{};
bool sizing{},rendering{},stopping{};
UINT bufferWidth{},bufferHeight{};
bool RenderFrame();

// Observe only messages removed from this process's Unity window queue.
// Never replace Unity's WndProc or reserve a system-wide shortcut.
LRESULT CALLBACK GameMessages(int code,WPARAM mode,LPARAM data) {
    if(code==HC_ACTION && mode==PM_REMOVE) {
        auto& msg=*reinterpret_cast<MSG*>(data);
        if(msg.message==WM_KEYDOWN && msg.wParam=='U' && msg.hwnd==gameWindow &&
           (GetKeyState(VK_CONTROL)&0x8000)) {
            if(auto panel=panelWindow.load(); panel && !(msg.lParam&(1LL<<30))) PostMessageW(panel,toggleMessage,2,0);
            msg.message=WM_NULL;
        }
    }
    return CallNextHookEx(nullptr,code,mode,data);
}
BOOL CALLBACK FindUnity(HWND w,LPARAM data) {
    DWORD pid{};
    GetWindowThreadProcessId(w,&pid);
    if(pid==GetCurrentProcessId()) {
        wchar_t name[64]{}; GetClassNameW(w,name,64);
        if(wcscmp(name,L"UnityWndClass")==0) {
            *reinterpret_cast<HWND*>(data)=w;
            return FALSE;
        }
    }
    return TRUE;
}
void BindShortcut() {
    DWORD currentPid{};
    if(shortcutHook && GetWindowThreadProcessId(gameWindow,&currentPid) && currentPid==GetCurrentProcessId()) return;
    if(shortcutHook) { UnhookWindowsHookEx(shortcutHook); shortcutHook=nullptr; }
    HWND w=testWindow;
    if(!w) EnumWindows(FindUnity,reinterpret_cast<LPARAM>(&w));
    gameWindow=w;
    DWORD pid{};
    DWORD thread=w?GetWindowThreadProcessId(w,&pid):0;
    if(thread && pid==GetCurrentProcessId())
        shortcutHook=SetWindowsHookExW(WH_GETMESSAGE,GameMessages,nullptr,thread);
}
void SetVisible(bool show) {
    HWND w=panelWindow;
    if(visible.exchange(show)!=show) {
        lastFrame={};
        inputs.clear();
        // A release may have occurred while hidden or in the other window.
        inputs.push_back({WM_KILLFOCUS,0,0});
        if(show) inputs.push_back({WM_SETFOCUS,0,0});
    }
    if(!show && GetCapture()==w) ReleaseCapture();
#ifdef GKMS_HIDDEN_FIXTURE
    return;
#else
    if(show) {
        ShowWindow(w,IsIconic(w)?SW_RESTORE:SW_SHOW);
        SetForegroundWindow(w);
    } else {
        bool focused=GetForegroundWindow()==w;
        ShowWindow(w,SW_HIDE);
        if(focused && IsWindow(gameWindow)) SetForegroundWindow(gameWindow);
    }
#endif
}
void QueueInput(UINT msg,WPARAM wp,LPARAM lp) {
    if(msg==WM_MOUSEMOVE && !inputs.empty() && inputs.back().message==msg) inputs.pop_back();
    if(inputs.size()>=4096) { inputs.clear(); inputs.push_back({WM_KILLFOCUS,0,0}); }
    inputs.push_back({msg,wp,lp});
}
LRESULT CALLBACK PanelProc(HWND w,UINT msg,WPARAM wp,LPARAM lp) {
    switch(msg) {
    case stopMessage: stopping=true; return 0;
    case toggleMessage: SetVisible(wp==2?(!visible || IsIconic(w)):wp!=0); return 0;
    case WM_CLOSE: SetVisible(false); return 0;
    case WM_SYSCOMMAND:
        if((wp&0xfff0)==SC_KEYMENU && lp==0) return 0;
        break;
    case WM_DESTROY: stopping=true; return 0;
    case WM_GETMINMAXINFO: {
        auto limits=reinterpret_cast<MINMAXINFO*>(lp);
        UINT dpi=GetDpiForWindow(w);
        limits->ptMinTrackSize={MulDiv(620,dpi,96),MulDiv(440,dpi,96)};
        return 0;
    }
    case WM_DPICHANGED: {
        auto r=reinterpret_cast<RECT*>(lp);
        SetWindowPos(w,nullptr,r->left,r->top,r->right-r->left,r->bottom-r->top,SWP_NOZORDER|SWP_NOACTIVATE);
        return 0;
    }
    case WM_ENTERSIZEMOVE: sizing=true; return 0;
    case WM_EXITSIZEMOVE:
        sizing=false;
        if(visible && !rendering) RenderFrame();
        return 0;
    case WM_SIZE:
        // Windows runs a nested modal loop while the user drags the border.
        if(sizing && visible && !rendering && wp!=SIZE_MINIMIZED) {
            LARGE_INTEGER now{}; QueryPerformanceCounter(&now);
            if(now.QuadPart-lastFrame.QuadPart>=frequency.QuadPart/60) RenderFrame();
        }
        return 0;
    case WM_ERASEBKGND: return 1;
    case WM_KEYDOWN:
        if(wp=='U' && (GetKeyState(VK_CONTROL)&0x8000)) {
            if(!(lp&(1LL<<30))) SetVisible(false);
            return 0;
        }
        break;
    case WM_IME_CHAR: QueueInput(WM_CHAR,wp,lp); return 0;
    case WM_KILLFOCUS: case WM_SETFOCUS: QueueInput(msg,wp,lp); break;
    case WM_CAPTURECHANGED:
        if(lp) QueueInput(WM_KILLFOCUS,0,0);
        break;
    case WM_LBUTTONDOWN: case WM_RBUTTONDOWN: case WM_MBUTTONDOWN: case WM_XBUTTONDOWN:
        if(!testWindow) SetCapture(w);
        break;
    case WM_LBUTTONUP: case WM_RBUTTONUP: case WM_MBUTTONUP: case WM_XBUTTONUP:
        if(!(wp&(MK_LBUTTON|MK_RBUTTON|MK_MBUTTON|MK_XBUTTON1|MK_XBUTTON2)) && GetCapture()==w) ReleaseCapture();
        break;
    }
    if((msg>=WM_MOUSEFIRST && msg<=WM_MOUSELAST) || (msg>=WM_KEYFIRST && msg<=WM_KEYLAST))
        QueueInput(msg,wp,lp);
    return DefWindowProcW(w,msg,wp,lp);
}
void ResetDevice() {
    if(immediate) immediate->ClearState();
    target.Reset(); font.Reset(); vertices.Reset(); indices.Reset(); constants.Reset();
    layout.Reset(); vertexShader.Reset(); pixelShader.Reset(); fontShader.Reset(); sampler.Reset(); blend.Reset(); depth.Reset(); raster.Reset();
    currentChain.Reset(); immediate.Reset(); device.Reset(); vertexCapacity=indexCapacity=0;
    bufferWidth=bufferHeight=0;
}
bool Initialize(UINT width,UINT height) {
    // Resolve the system implementation even when the game uses a DX11 proxy.
    static auto library=[]() -> HMODULE {
        wchar_t system[MAX_PATH]{};
        auto length=GetSystemDirectoryW(system,MAX_PATH);
        if(!length || length+12>=MAX_PATH) return nullptr;
        wcscat_s(system,L"\\d3d11.dll");
        return LoadLibraryExW(system,nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
    }();
    static auto create=library?reinterpret_cast<decltype(&D3D11CreateDeviceAndSwapChain)>(GetProcAddress(library,"D3D11CreateDeviceAndSwapChain")):nullptr;
    if(!create) return false;
    DXGI_SWAP_CHAIN_DESC dsc{};
    dsc.BufferDesc.Width=width; dsc.BufferDesc.Height=height;
    dsc.BufferCount=1; dsc.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    dsc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; dsc.OutputWindow=panelWindow;
    dsc.SampleDesc.Count=1; dsc.Windowed=TRUE; dsc.SwapEffect=DXGI_SWAP_EFFECT_SEQUENTIAL;
    for(auto driver:{D3D_DRIVER_TYPE_HARDWARE,D3D_DRIVER_TYPE_WARP}) {
        if(SUCCEEDED(create(nullptr,driver,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&dsc,&currentChain,&device,nullptr,&immediate))) break;
        ResetDevice();
    }
    if(!currentChain) return false;
    ComPtr<IDXGIFactory> factory;
    if(SUCCEEDED(currentChain->GetParent(IID_PPV_ARGS(&factory))))
        factory->MakeWindowAssociation(panelWindow,DXGI_MWA_NO_ALT_ENTER);
    bufferWidth=width; bufferHeight=height;
    // Positions are pixel coordinates; the constant buffer maps them to clip space.
    const char* vs="cbuffer Transform:register(b0){float4 transform;} struct V{float2 pos:POSITION;float2 uv:TEXCOORD0;float4 col:COLOR0;}; struct P{float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float4 col:COLOR0;}; P main(V v){P p;p.pos=float4(v.pos*transform.xy+transform.zw,0,1);p.uv=v.uv;p.col=v.col;return p;}";
    const char* ps="Texture2D tex:register(t0);SamplerState samp:register(s0);struct P{float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float4 col:COLOR0;};float4 main(P p):SV_TARGET{return p.col*tex.Sample(samp,p.uv);} float4 glyph(P p):SV_TARGET{return float4(p.col.rgb,p.col.a*tex.Sample(samp,p.uv).r);}";
    ComPtr<ID3DBlob> vertexCode,pixelCode,fontCode,error;
    if(FAILED(D3DCompile(vs,strlen(vs),nullptr,nullptr,nullptr,"main","vs_4_0",0,0,&vertexCode,&error)) ||
       FAILED(D3DCompile(ps,strlen(ps),nullptr,nullptr,nullptr,"glyph","ps_4_0",0,0,&fontCode,&error)) ||
       FAILED(D3DCompile(ps,strlen(ps),nullptr,nullptr,nullptr,"main","ps_4_0",0,0,&pixelCode,&error))) { ResetDevice(); return false; }
    if(FAILED(device->CreateVertexShader(vertexCode->GetBufferPointer(),vertexCode->GetBufferSize(),nullptr,&vertexShader)) ||
       FAILED(device->CreatePixelShader(fontCode->GetBufferPointer(),fontCode->GetBufferSize(),nullptr,&fontShader)) ||
       FAILED(device->CreatePixelShader(pixelCode->GetBufferPointer(),pixelCode->GetBufferSize(),nullptr,&pixelShader))) { ResetDevice(); return false; }
    D3D11_INPUT_ELEMENT_DESC elements[]={
        {"POSITION",0,DXGI_FORMAT_R32G32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
        {"TEXCOORD",0,DXGI_FORMAT_R32G32_FLOAT,0,8,D3D11_INPUT_PER_VERTEX_DATA,0},
        {"COLOR",0,DXGI_FORMAT_R8G8B8A8_UNORM,0,16,D3D11_INPUT_PER_VERTEX_DATA,0}};
    D3D11_BUFFER_DESC buffer{}; buffer.ByteWidth=16; buffer.Usage=D3D11_USAGE_DYNAMIC; buffer.BindFlags=D3D11_BIND_CONSTANT_BUFFER; buffer.CPUAccessFlags=D3D11_CPU_ACCESS_WRITE;
    D3D11_SAMPLER_DESC s{}; s.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR; s.AddressU=s.AddressV=s.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP; s.MaxLOD=D3D11_FLOAT32_MAX; s.ComparisonFunc=D3D11_COMPARISON_ALWAYS;
    D3D11_BLEND_DESC b{}; auto& rt=b.RenderTarget[0]; rt.BlendEnable=TRUE; rt.SrcBlend=D3D11_BLEND_SRC_ALPHA; rt.DestBlend=D3D11_BLEND_INV_SRC_ALPHA; rt.BlendOp=D3D11_BLEND_OP_ADD; rt.SrcBlendAlpha=D3D11_BLEND_ONE; rt.DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA; rt.BlendOpAlpha=D3D11_BLEND_OP_ADD; rt.RenderTargetWriteMask=D3D11_COLOR_WRITE_ENABLE_ALL;
    D3D11_DEPTH_STENCIL_DESC d{}; d.DepthFunc=D3D11_COMPARISON_ALWAYS;
    D3D11_RASTERIZER_DESC r{}; r.FillMode=D3D11_FILL_SOLID; r.CullMode=D3D11_CULL_NONE; r.ScissorEnable=TRUE; r.DepthClipEnable=TRUE;
    if(FAILED(device->CreateInputLayout(elements,3,vertexCode->GetBufferPointer(),vertexCode->GetBufferSize(),&layout)) ||
       FAILED(device->CreateBuffer(&buffer,nullptr,&constants)) || FAILED(device->CreateSamplerState(&s,&sampler)) ||
       FAILED(device->CreateBlendState(&b,&blend)) || FAILED(device->CreateDepthStencilState(&d,&depth)) || FAILED(device->CreateRasterizerState(&r,&raster))) { ResetDevice(); return false; }
    ++generation; return true;
}
bool RenderFrame() {
    HWND w=panelWindow;
    RECT rect{};
    if(!visible || IsIconic(w) || !GetClientRect(w,&rect) || rect.right<=0 || rect.bottom<=0) return true;
    rendering=true;
    struct Done { ~Done() {rendering=false;} } done;
    UINT width=rect.right,height=rect.bottom;
    if(!currentChain && !Initialize(width,height)) {
        frameCallback(-1,0,1,0,generation);
        SetVisible(false); return false;
    }
    if(bufferWidth!=width || bufferHeight!=height) {
        immediate->OMSetRenderTargets(0,nullptr,nullptr);
        target.Reset();
        if(FAILED(currentChain->ResizeBuffers(0,width,height,DXGI_FORMAT_UNKNOWN,0))) {
            ResetDevice(); return false;
        }
        bufferWidth=width; bufferHeight=height;
    }
    LARGE_INTEGER now{}; QueryPerformanceCounter(&now);
    float delta=lastFrame.QuadPart?static_cast<float>(double(now.QuadPart-lastFrame.QuadPart)/frequency.QuadPart):1.f/60;
    lastFrame=now;
    if(!frameCallback(width,height,GetDpiForWindow(w)/96.f,std::clamp(delta,.001f,.1f),generation)) {
        ResetDevice(); SetVisible(false); return false;
    }
    if(FAILED(currentChain->Present(0,0))) { ResetDevice(); return false; }
    return true;
}
bool Grow(ComPtr<ID3D11Buffer>& buffer,int& capacity,int count,UINT stride,UINT bind) {
    if(buffer && capacity>=count) return true;
    buffer.Reset(); capacity=count+4096;
    D3D11_BUFFER_DESC d{}; d.ByteWidth=static_cast<UINT>(capacity)*stride; d.Usage=D3D11_USAGE_DYNAMIC; d.BindFlags=bind; d.CPUAccessFlags=D3D11_CPU_ACCESS_WRITE;
    return SUCCEEDED(device->CreateBuffer(&d,nullptr,&buffer));
}
void Setup(const OverlayDraw& draw) {
    auto ctx=immediate.Get(); UINT stride=20,offset=0;
    D3D11_VIEWPORT vp{0,0,draw.width*draw.scaleX,draw.height*draw.scaleY,0,1}; ctx->RSSetViewports(1,&vp);
    auto rt=target.Get(); ctx->OMSetRenderTargets(1,&rt,nullptr);
    ctx->IASetInputLayout(layout.Get()); auto vb=vertices.Get(); ctx->IASetVertexBuffers(0,1,&vb,&stride,&offset);
    ctx->IASetIndexBuffer(indices.Get(),DXGI_FORMAT_R16_UINT,0); ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ctx->VSSetShader(vertexShader.Get(),nullptr,0); auto cb=constants.Get(); ctx->VSSetConstantBuffers(0,1,&cb);
    ctx->PSSetShader(pixelShader.Get(),nullptr,0); auto smp=sampler.Get(); ctx->PSSetSamplers(0,1,&smp);
    ctx->GSSetShader(nullptr,nullptr,0); ctx->HSSetShader(nullptr,nullptr,0); ctx->DSSetShader(nullptr,nullptr,0);
    float factor[4]{}; ctx->OMSetBlendState(blend.Get(),factor,0xffffffff); ctx->OMSetDepthStencilState(depth.Get(),0); ctx->RSSetState(raster.Get());
}
}
OVERLAY_API int GkmsOverlayStart(FrameCallback callback,HWND explicitWindow) {
    if(panelWindow || !callback) return 1;
    QueryPerformanceFrequency(&frequency);
    testWindow=explicitWindow;
    stopping=false;
    if(!testWindow) SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    WNDCLASSW cls{};
    cls.lpfnWndProc=PanelProc; cls.hInstance=GetModuleHandleW(nullptr);
    cls.lpszClassName=panelClass; cls.hCursor=LoadCursorW(nullptr,MAKEINTRESOURCEW(32512));
    if(!RegisterClassW(&cls)) return 2;
    BindShortcut();
    MONITORINFO monitor{sizeof(monitor)};
    GetMonitorInfoW(MonitorFromWindow(gameWindow,MONITOR_DEFAULTTOPRIMARY),&monitor);
    auto area=monitor.rcWork;
    int dpi=gameWindow?GetDpiForWindow(gameWindow):96;
    int width=std::min<int>(area.right-area.left,MulDiv(1160,dpi,96));
    int height=std::min<int>(area.bottom-area.top,MulDiv(840,dpi,96));
    panelWindow=CreateWindowExW(WS_EX_APPWINDOW,panelClass,L"Gakumas Localify RE",WS_OVERLAPPEDWINDOW,
        area.left+(area.right-area.left-width)/2,area.top+(area.bottom-area.top-height)/2,
        width,height,nullptr,nullptr,cls.hInstance,nullptr);
    if(!panelWindow) {
        if(shortcutHook) { UnhookWindowsHookEx(shortcutHook); shortcutHook=nullptr; }
        UnregisterClassW(panelClass,cls.hInstance);
        return 3;
    }
    frameCallback=callback;
    return 0;
}
OVERLAY_API void GkmsOverlayLoop() {
    ULONGLONG nextFrame=0,nextBind=0;
    while(!stopping) {
        MSG msg{};
        for(int i=0;i<128 && PeekMessageW(&msg,nullptr,0,0,PM_REMOVE);++i) {
            if(msg.message==WM_QUIT) { stopping=true; break; }
            TranslateMessage(&msg); DispatchMessageW(&msg);
        }
        if(stopping) break;
        auto now=GetTickCount64();
        if(now>=nextBind) { BindShortcut(); nextBind=now+1000; }
        if(visible && !IsIconic(panelWindow)) {
            if(now>=nextFrame) {
                bool ok=RenderFrame();
                nextFrame=now+(!ok?500:GetForegroundWindow()==panelWindow?16:100);
            }
        } else nextFrame=0;
        auto due=nextFrame?std::min(nextBind,nextFrame):nextBind;
        now=GetTickCount64();
        if(due>now) MsgWaitForMultipleObjectsEx(0,nullptr,static_cast<DWORD>(due-now),QS_ALLINPUT,MWMO_INPUTAVAILABLE);
    }
}
OVERLAY_API void GkmsOverlaySetOpen(int value) {
    if(auto w=panelWindow.load()) PostMessageW(w,toggleMessage,value!=0,0);
}
OVERLAY_API int GkmsOverlayIsOpen() { return visible?1:0; }
OVERLAY_API int GkmsOverlayCapturesInput() { return visible && GetForegroundWindow()==panelWindow?1:0; }
OVERLAY_API HWND GkmsOverlayWindow() { return panelWindow; }
OVERLAY_API int GkmsOverlayReadInput(OverlayInput* destination,int capacity) {
    int count=std::min(capacity,static_cast<int>(inputs.size()));
    std::copy_n(inputs.begin(),count,destination); inputs.erase(inputs.begin(),inputs.begin()+count); return count;
}
OVERLAY_API void* GkmsOverlayFontAlpha(const void* alpha,int width,int height) {
    if(!device || !alpha || width<=0 || height<=0) return nullptr;
    font.Reset(); ComPtr<ID3D11Texture2D> texture;
    D3D11_TEXTURE2D_DESC d{}; d.Width=width; d.Height=height; d.MipLevels=d.ArraySize=1; d.Format=DXGI_FORMAT_R8_UNORM; d.SampleDesc.Count=1; d.Usage=D3D11_USAGE_IMMUTABLE; d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA data{alpha,static_cast<UINT>(width),0};
    if(FAILED(device->CreateTexture2D(&d,&data,&texture)) || FAILED(device->CreateShaderResourceView(texture.Get(),nullptr,&font))) return nullptr;
    return font.Get();
}
OVERLAY_API int GkmsOverlayRender(const OverlayDraw* draw) {
    if(!draw || !device || !currentChain || draw->width<=0 || draw->height<=0) return 0;
    if(!target) { ComPtr<ID3D11Texture2D> back; if(FAILED(currentChain->GetBuffer(0,IID_PPV_ARGS(&back))) || FAILED(device->CreateRenderTargetView(back.Get(),nullptr,&target))) return 1; }
    const float clear[]={.06f,.06f,.06f,1.f}; immediate->ClearRenderTargetView(target.Get(),clear);
    int vcount=0,icount=0;
    for(int i=0;i<draw->listCount;i++) { vcount+=draw->lists[i].vertexCount; icount+=draw->lists[i].indexCount; }
    if(!vcount || !icount) return 0;
    if(!Grow(vertices,vertexCapacity,vcount,20,D3D11_BIND_VERTEX_BUFFER) || !Grow(indices,indexCapacity,icount,2,D3D11_BIND_INDEX_BUFFER)) return 2;
    immediate->ClearState();
    D3D11_MAPPED_SUBRESOURCE v{},idx{},cb{};
    if(FAILED(immediate->Map(vertices.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&v))) return 3;
    if(FAILED(immediate->Map(indices.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&idx))) { immediate->Unmap(vertices.Get(),0); return 3; }
    auto vp=static_cast<char*>(v.pData),ip=static_cast<char*>(idx.pData);
    for(int i=0;i<draw->listCount;i++) { auto& list=draw->lists[i]; memcpy(vp,list.vertices,list.vertexCount*20); memcpy(ip,list.indices,list.indexCount*2); vp+=list.vertexCount*20; ip+=list.indexCount*2; }
    immediate->Unmap(vertices.Get(),0); immediate->Unmap(indices.Get(),0);
    if(FAILED(immediate->Map(constants.Get(),0,D3D11_MAP_WRITE_DISCARD,0,&cb))) return 3;
    float transform[]={2/draw->width,-2/draw->height,-1-2*draw->x/draw->width,1+2*draw->y/draw->height}; memcpy(cb.pData,transform,sizeof(transform)); immediate->Unmap(constants.Get(),0);
    Setup(*draw); int vertexBase=0,indexBase=0;
    for(int i=0;i<draw->listCount;i++) {
        auto& list=draw->lists[i];
        for(int j=0;j<list.commandCount;j++) {
            auto& cmd=list.commands[j];
            if(cmd.callback) { if(cmd.callback!=reinterpret_cast<void*>(-8)) reinterpret_cast<void(*)(void*,void*)>(cmd.callback)(cmd.list,cmd.command); Setup(*draw); continue; }
            D3D11_RECT clip{static_cast<LONG>((cmd.clip[0]-draw->x)*draw->scaleX),static_cast<LONG>((cmd.clip[1]-draw->y)*draw->scaleY),static_cast<LONG>((cmd.clip[2]-draw->x)*draw->scaleX),static_cast<LONG>((cmd.clip[3]-draw->y)*draw->scaleY)};
            if(clip.right<=clip.left || clip.bottom<=clip.top) continue;
            auto texture=static_cast<ID3D11ShaderResourceView*>(cmd.texture);
            immediate->PSSetShader(texture==font.Get()?fontShader.Get():pixelShader.Get(),nullptr,0);
            immediate->PSSetShaderResources(0,1,&texture); immediate->RSSetScissorRects(1,&clip);
            immediate->DrawIndexed(cmd.count,cmd.index+indexBase,static_cast<INT>(cmd.vertex)+vertexBase);
        }
        vertexBase+=list.vertexCount; indexBase+=list.indexCount;
    }
    return 0;
}
OVERLAY_API void GkmsOverlayStop() {
    auto w=panelWindow.load();
    if(!w) return;
    if(GetWindowThreadProcessId(w,nullptr)!=GetCurrentThreadId()) {
        PostMessageW(w,stopMessage,0,0); return;
    }
    if(shortcutHook) { UnhookWindowsHookEx(shortcutHook); shortcutHook=nullptr; }
    visible=false; frameCallback=nullptr;
    ResetDevice();
    DestroyWindow(w); UnregisterClassW(panelClass,GetModuleHandleW(nullptr));
    inputs.clear(); panelWindow=nullptr; gameWindow=nullptr; testWindow=nullptr;
}
