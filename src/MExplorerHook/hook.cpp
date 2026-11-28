// MExplorer v2 — phần chạy bên trong cửa sổ Explorer (bản thử nghiệm lõi).
// Gắn 1 thanh (tab + bookmark) vào đầu cửa sổ Explorer, bỏ thanh tiêu đề mặc định,
// đẩy toàn bộ giao diện Explorer gốc xuống dưới thanh đó.
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <dwmapi.h>
#include <stdio.h>
#include <set>

static HINSTANCE g_inst;
static const wchar_t* BAR_CLASS = L"MExplorerBar";
static const int BAR_H = 64;            // 34 tab + 30 bookmark (px ở 100%)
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
        PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps);
        RECT rc; GetClientRect(h, &rc);
        int tabH = Scale(h, 34);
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
        DrawTextW(dc, L"MExplorer — tab thử nghiệm", -1, &t, DT_SINGLELINE | DT_VCENTER);
        RECT bm = bot; bm.left += Scale(h, 12);
        DrawTextW(dc, L"Bookmark: Video   VFX   Software   Temp   Unity", -1, &bm, DT_SINGLELINE | DT_VCENTER);
        // 3 nút cửa sổ (vẽ tạm)
        int bw = Scale(h, 46);
        const wchar_t* caps[3] = { L"–", L"□", L"✕" };
        for (int i = 0; i < 3; i++)
        {
            RECT c = { rc.right - bw * (3 - i), 0, rc.right - bw * (2 - i), Scale(h, 30) };
            DrawTextW(dc, caps[i], -1, &c, DT_SINGLELINE | DT_VCENTER | DT_CENTER);
        }
        SelectObject(dc, old); DeleteObject(f);
        EndPaint(h, &ps);
        return 0;
    }
    case WM_NCHITTEST:
    {
        POINT p = { (short)LOWORD(l), (short)HIWORD(l) }; ScreenToClient(h, &p);
        RECT rc; GetClientRect(h, &rc);
        int bw = Scale(h, 46);
        if (p.y < Scale(h, 30) && p.x >= rc.right - bw * 3) return HTCLIENT;   // nút cửa sổ
        if (p.y < Scale(h, 34) && (p.x < Scale(h, 44) || p.x > Scale(h, 260))) return HTTRANSPARENT; // chỗ trống → kéo cửa sổ
        return HTCLIENT;
    }
    case WM_LBUTTONUP:
    {
        POINT p = { (short)LOWORD(l), (short)HIWORD(l) };
        RECT rc; GetClientRect(h, &rc);
        int bw = Scale(h, 46);
        HWND top = GetParent(h);
        if (p.y < Scale(h, 30) && p.x >= rc.right - bw * 3)
        {
            int i = (p.x - (rc.right - bw * 3)) / bw;
            WPARAM cmd = i == 0 ? SC_MINIMIZE : i == 1 ? (IsZoomed(top) ? SC_RESTORE : SC_MAXIMIZE) : SC_CLOSE;
            PostMessageW(top, WM_SYSCOMMAND, cmd, 0);
        }
        return 0;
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
        int barH = Scale(parent, BAR_H);
        RECT pc; GetClientRect(parent, &pc);
        if (!(p->flags & SWP_NOMOVE)) p->y += barH;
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
    case WM_NCCALCSIZE:
        if (w)
        {
            // bỏ thanh tiêu đề: giữ viền trái / phải / dưới, phần trên do thanh MExplorer đảm nhận
            auto* p = (NCCALCSIZE_PARAMS*)l;
            int top = p->rgrc[0].top;
            LRESULT r = Def(m, w, l);
            p->rgrc[0].top = top + (IsZoomed(h) ? GetSystemMetricsForDpi(SM_CYFRAME, GetDpiForWindow(h)) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, GetDpiForWindow(h)) : 0);
            return r;
        }
        break;
    case WM_NCHITTEST:
    {
        LRESULT r = Def(m, w, l);
        POINT p = { (short)LOWORD(l), (short)HIWORD(l) }; ScreenToClient(h, &p);
        if (!IsZoomed(h) && p.y >= 0 && p.y < Scale(h, 5)) return HTTOP;
        if (p.y >= 0 && p.y < Scale(h, 34) && (r == HTCLIENT || r == HTNOWHERE)) return HTCAPTION;
        return r;
    }
    case WM_SIZE:
    {
        LRESULT r = Def(m, w, l);
        HWND bar = (HWND)GetPropW(h, L"MxBar");
        if (bar) SetWindowPos(bar, HWND_TOP, 0, 0, LOWORD(l), Scale(h, BAR_H), SWP_NOACTIVATE);
        return r;
    }
    case WM_PARENTNOTIFY:
        if (LOWORD(w) == WM_CREATE) { HookChildren(h); }
        break;
    case WM_NCDESTROY:
        RemovePropW(h, L"MxBar");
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
    HWND bar = CreateWindowExW(0, BAR_CLASS, L"", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS, 0, 0, rc.right, Scale(frame, BAR_H), frame, nullptr, g_inst, nullptr);
    SetPropW(frame, L"MxBar", bar);
    Hook(frame, K_FRAME, FrameProc);
    HookChildren(frame);
    SetWindowPos(frame, nullptr, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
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
