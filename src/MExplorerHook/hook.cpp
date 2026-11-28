// MExplorer v2 — phần chạy bên trong cửa sổ Explorer (bản thử nghiệm lõi).
// Gắn 1 thanh (tab + bookmark) vào đầu cửa sổ Explorer, bỏ thanh tiêu đề mặc định,
// đẩy toàn bộ giao diện Explorer gốc xuống dưới thanh đó.
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <dwmapi.h>
#include <uxtheme.h>
#include <stdio.h>
#include <set>

static HINSTANCE g_inst;
static const wchar_t* BAR_CLASS = L"MExplorerBar";
static const int MARK_H = 30;           // hàng bookmark (px ở 100%); hàng tab nằm đúng chỗ thanh tiêu đề
static const wchar_t* K_FRAME = L"MxFrameProc"; static const wchar_t* K_CHILD = L"MxChildProc";
static thread_local bool t_init = false;
static thread_local bool t_relayout = false;

// Tự "móc" thủ tục cửa sổ (không dùng comctl32 để DLL nạp được ở mọi nơi)
static WNDPROC OldProc(HWND h, const wchar_t* key) { return (WNDPROC)GetPropW(h, key); }
static bool Hook(HWND h, const wchar_t* key, WNDPROC proc)
{
    if (GetPropW(h, key)) return false;
    WNDPROC old = (WNDPROC)SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)proc);
    SetPropW(h, key, (HANDLE)old);
    return true;
}
static void Unhook(HWND h, const wchar_t* key)
{
    WNDPROC old = OldProc(h, key);
    if (old) SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)old);
    RemovePropW(h, key);
}

static void Log(const wchar_t* fmt, ...)
{
    wchar_t path[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"APPDATA", path, MAX_PATH);
    if (!n || n > MAX_PATH - 40) return;
    wcscat_s(path, L"\\MExplorer");
    CreateDirectoryW(path, nullptr);
    wcscat_s(path, L"\\hook.log");
    FILE* f = nullptr;
    if (_wfopen_s(&f, path, L"a, ccs=UTF-8") != 0 || !f) return;
    SYSTEMTIME st; GetLocalTime(&st);
    fwprintf(f, L"%02d:%02d:%02d.%03d [%lu] ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, GetCurrentThreadId());
    va_list a; va_start(a, fmt); vfwprintf(f, fmt, a); va_end(a);
    fputwc(L'\n', f);
    fclose(f);
}

static int Scale(HWND h, int v) { UINT dpi = GetDpiForWindow(h); return MulDiv(v, dpi ? dpi : 96, 96); }

// Chiều cao vùng tiêu đề Explorer tự vẽ (lấy từ vị trí hàng ribbon lúc chưa bị đẩy xuống)
static int CapH(HWND frame) { int v = (int)(INT_PTR)GetPropW(frame, L"MxCapH"); return v > 0 ? v : Scale(frame, 31); }
static int BarH(HWND frame) { return CapH(frame) + Scale(frame, MARK_H); }

static bool IsClass(HWND h, const wchar_t* cls)
{
    wchar_t b[64]; GetClassNameW(h, b, 64); return wcscmp(b, cls) == 0;
}

// ---------------------------------------------------------------- thanh tab + bookmark

static LRESULT CALLBACK BarProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    switch (m)
    {
    case WM_PAINT:
    {
        PAINTSTRUCT ps; HDC real = BeginPaint(h, &ps);
        RECT rc; GetClientRect(h, &rc);
        HDC dc = nullptr;
        // vùng tiêu đề là "kính" của Windows: phải vẽ qua bộ đệm có kênh alpha thì mới hiện
        HPAINTBUFFER pb = BeginBufferedPaint(real, &rc, BPBF_TOPDOWNDIB, nullptr, &dc);
        if (!pb) dc = real;
        HWND frame = GetParent(h);
        int tabH = CapH(frame);
        RECT top = rc; top.bottom = tabH;
        HBRUSH b1 = CreateSolidBrush(RGB(0xDE, 0xE1, 0xE6)); FillRect(dc, &top, b1); DeleteObject(b1);
        RECT bot = rc; bot.top = tabH;
        HBRUSH b2 = CreateSolidBrush(RGB(0xFF, 0xFF, 0xFF)); FillRect(dc, &bot, b2); DeleteObject(b2);
        RECT tab = { Scale(h, 44), Scale(h, 6), Scale(h, 260), tabH };
        HBRUSH b3 = CreateSolidBrush(RGB(0xFF, 0xFF, 0xFF)); FillRect(dc, &tab, b3); DeleteObject(b3);
        SetBkMode(dc, TRANSPARENT);
        HFONT f = CreateFontW(-Scale(h, 12), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
        HGDIOBJ old = SelectObject(dc, f);
        RECT t = tab; t.left += Scale(h, 14);
        DrawTextW(dc, L"MExplorer \u2014 tab th\u1EED nghi\u1EC7m", -1, &t, DT_SINGLELINE | DT_VCENTER);
        RECT bm = bot; bm.left += Scale(h, 12);
        DrawTextW(dc, L"Bookmark: Video   VFX   Software   Temp   Unity", -1, &bm, DT_SINGLELINE | DT_VCENTER);
        SelectObject(dc, old); DeleteObject(f);
        if (pb) { BufferedPaintSetAlpha(pb, nullptr, 255); EndBufferedPaint(pb, TRUE); }
        EndPaint(h, &ps);
        return 0;
    }
    case WM_ERASEBKGND: return 1;
    case WM_NCHITTEST:
    {
        POINT p = { (short)LOWORD(l), (short)HIWORD(l) }; ScreenToClient(h, &p);
        HWND frame = GetParent(h);
        if (p.y < CapH(frame) && (p.x < Scale(h, 44) || p.x > Scale(h, 260))) return HTTRANSPARENT; // chỗ trống + 3 nút gốc → để Explorer xử lý
        return HTCLIENT;
    }
    }
    return DefWindowProcW(h, m, w, l);
}

// ---------------------------------------------------------------- đẩy giao diện Explorer xuống dưới thanh

static LRESULT CALLBACK ChildProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if (m == WM_WINDOWPOSCHANGING)
    {
        auto* p = (WINDOWPOS*)l;
        HWND parent = GetParent(h);
        RECT pc; GetClientRect(parent, &pc);
        if (!(p->flags & SWP_NOMOVE))
        {
            // hàng ribbon (File / Home…) nằm ngay dưới vùng tiêu đề → biết được chiều cao vùng tiêu đề
            if (!(p->flags & SWP_NOSIZE) && p->cx > 0 && p->cy > 0 && p->cy < Scale(parent, 60) && IsClass(h, L"UIRibbonCommandBarDock") && p->y < Scale(parent, 60))
            {
                if ((int)(INT_PTR)GetPropW(parent, L"MxCapH") != p->y)
                {
                    SetPropW(parent, L"MxCapH", (HANDLE)(INT_PTR)p->y);
                    HWND bar = (HWND)GetPropW(parent, L"MxBar");
                    if (bar) SetWindowPos(bar, HWND_TOP, 0, 0, pc.right, BarH(parent), SWP_NOACTIVATE);
                }
            }
            p->y += Scale(parent, MARK_H);
        }
        if (!(p->flags & SWP_NOSIZE))
        {
            int y = p->y;
            if (p->flags & SWP_NOMOVE) { RECT r; GetWindowRect(h, &r); MapWindowPoints(nullptr, parent, (POINT*)&r, 2); y = r.top; }
            if (y + p->cy > pc.bottom) p->cy = pc.bottom - y > 0 ? pc.bottom - y : 0;
        }
    }
    WNDPROC old = OldProc(h, K_CHILD);
    if (m == WM_NCDESTROY) Unhook(h, K_CHILD);
    return CallWindowProcW(old ? old : DefWindowProcW, h, m, w, l);
}

static void HookChildren(HWND frame)
{
    HWND bar = (HWND)GetPropW(frame, L"MxBar");
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT))
    {
        if (c == bar) continue;
        if (Hook(c, K_CHILD, ChildProc))
        {
            wchar_t cls[64]; GetClassNameW(c, cls, 64);
            Log(L"  hook child %ls", cls);
        }
    }
}

static void Relayout(HWND frame)
{
    if (t_relayout) return;
    t_relayout = true;
    RECT rc; GetClientRect(frame, &rc);
    SendMessageW(frame, WM_SIZE, IsZoomed(frame) ? SIZE_MAXIMIZED : SIZE_RESTORED, MAKELPARAM(rc.right, rc.bottom));
    t_relayout = false;
}

static LRESULT CALLBACK FrameProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    WNDPROC old = OldProc(h, K_FRAME);
    auto Def = [&](UINT mm, WPARAM ww, LPARAM ll) { return CallWindowProcW(old ? old : DefWindowProcW, h, mm, ww, ll); };
    switch (m)
    {
    case WM_SIZE:
    {
        LRESULT r = Def(m, w, l);
        HWND bar = (HWND)GetPropW(h, L"MxBar");
        if (bar) SetWindowPos(bar, HWND_TOP, 0, 0, LOWORD(l), BarH(h), SWP_NOACTIVATE);
        return r;
    }
    case WM_PAINT:
    case WM_NCPAINT:
    case WM_NCACTIVATE:
    case WM_ACTIVATE:
    case WM_DWMCOMPOSITIONCHANGED:
    {
        // Explorer tự vẽ tiêu đề lên vùng này → vẽ lại hàng tab ngay sau đó
        LRESULT r = Def(m, w, l);
        HWND bar = (HWND)GetPropW(h, L"MxBar");
        if (bar) RedrawWindow(bar, nullptr, nullptr, RDW_INVALIDATE | RDW_UPDATENOW | RDW_NOCHILDREN);
        return r;
    }
    case WM_PARENTNOTIFY:
        if (LOWORD(w) == WM_CREATE) { HookChildren(h); }
        break;
    case WM_NCDESTROY:
        RemovePropW(h, L"MxBar"); RemovePropW(h, L"MxCapH");
        Unhook(h, K_FRAME);
        return CallWindowProcW(old ? old : DefWindowProcW, h, m, w, l);
    }
    return Def(m, w, l);
}

static void DumpChildren(HWND frame, const wchar_t* label)
{
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT))
    {
        wchar_t cls[64]; GetClassNameW(c, cls, 64);
        RECT r; GetWindowRect(c, &r); MapWindowPoints(nullptr, frame, (POINT*)&r, 2);
        Log(L"  %ls %ls (%d,%d %dx%d) vis=%d", label, cls, r.left, r.top, r.right - r.left, r.bottom - r.top, IsWindowVisible(c));
    }
}

static void Attach(HWND frame)
{
    static bool bp = false; if (!bp) { BufferedPaintInit(); bp = true; }
    if (GetPropW(frame, L"MxBar")) return;
    Log(L"attach %p", frame);
    DumpChildren(frame, L"before");
    static bool reg = false;
    if (!reg)
    {
        WNDCLASSW wc{}; wc.lpfnWndProc = BarProc; wc.hInstance = g_inst; wc.lpszClassName = BAR_CLASS; wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
        RegisterClassW(&wc); reg = true;
    }
    RECT rc; GetClientRect(frame, &rc);
    // lấy chiều cao vùng tiêu đề từ hàng ribbon đang hiện
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT))
    {
        RECT r; GetWindowRect(c, &r); MapWindowPoints(nullptr, frame, (POINT*)&r, 2);
        if (IsClass(c, L"UIRibbonCommandBarDock") && IsWindowVisible(c) && r.bottom > r.top && r.right > r.left) { SetPropW(frame, L"MxCapH", (HANDLE)(INT_PTR)r.top); break; }
    }
    HWND bar = CreateWindowExW(0, BAR_CLASS, L"", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS, 0, 0, rc.right, BarH(frame), frame, nullptr, g_inst, nullptr);
    SetPropW(frame, L"MxBar", bar);
    Hook(frame, K_FRAME, FrameProc);
    // để Explorer không vẽ đè lên thanh của mình
    LONG_PTR st = GetWindowLongPtrW(frame, GWL_STYLE);
    Log(L"frame style=0x%08llX exstyle=0x%08llX", (long long)st, (long long)GetWindowLongPtrW(frame, GWL_EXSTYLE));
    SetWindowLongPtrW(frame, GWL_STYLE, st | WS_CLIPCHILDREN);
    HookChildren(frame);
    Relayout(frame);
    SetWindowPos(bar, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    DumpChildren(frame, L"after");
}

static BOOL CALLBACK FindFrames(HWND h, LPARAM)
{
    if (IsClass(h, L"CabinetWClass")) Attach(h);
    return TRUE;
}

extern "C" __declspec(dllexport) LRESULT CALLBACK MxGetMsgProc(int code, WPARAM w, LPARAM l)
{
    if (!t_init)
    {
        t_init = true;
        // giữ DLL ở lại trong Explorer kể cả khi app gỡ hook
        HMODULE self;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&MxGetMsgProc, &self);
        EnumThreadWindows(GetCurrentThreadId(), FindFrames, 0);
    }
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) { g_inst = h; DisableThreadLibraryCalls(h); }
    return TRUE;
}
