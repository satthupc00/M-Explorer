// MExplorer v2 — add-on chạy bên trong cửa sổ Explorer gốc của Windows 10.
// Thêm hàng tab (ngay chỗ thanh tiêu đề, kiểu Clover) + thanh bookmark; phần còn lại là Explorer gốc.
// App MExplorer.exe nạp DLL này vào từng luồng cửa sổ Explorer bằng SetWindowsHookEx(WH_GETMESSAGE).
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shellapi.h>
#include <exdisp.h>
#include <servprov.h>
#include <uxtheme.h>
#include <dwmapi.h>
#include <algorithm>
#include <string>
#include <vector>
#include <mutex>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cwchar>
using std::min;
using std::max;
#include <gdiplus.h>

#define MX_VERSION L"2.0.0"

// ======================================================================= chung

static HINSTANCE g_inst;
static const wchar_t* BAR_CLASS = L"MExplorerBar";
static const wchar_t* INPUT_CLASS = L"MExplorerInput";
static const wchar_t* K_FRAME = L"MxFrameProc";
static const wchar_t* K_CHILD = L"MxChildProc";
static const wchar_t* K_STATE = L"MxState";
static const int TAB_H = 34;             // hàng tab (px ở 100%), nằm ngay dưới thanh tiêu đề gốc của Explorer
static const int MARK_H = 30;            // hàng bookmark (px ở 100%)
static const UINT WM_MX_SYNC = WM_APP + 0x4D1;
static UINT WM_MX_CMD, WM_MX_DROPHINT, WM_MX_RELOAD, WM_MX_DETACH;
static thread_local bool t_init = false;
static thread_local HHOOK t_kbd = nullptr;
static ULONG_PTR g_gdipToken = 0;

static std::mutex g_mx;                  // bảo vệ g_bookmarks
static const ULONG_PTR COPY_ADDTAB = 0x4D584154;   // 'MXAT': gửi 1 tab sang cửa sổ khác (kể cả khác tiến trình)
static const ULONG_PTR COPY_HINT = 0x4D584854;     // 'MXHT': tab đang rê ngang qua hàng tab của cửa sổ khác (x màn hình + tên)
static const wchar_t* PREVIEW_CLASS = L"MExplorerPreview";
static const float NO_X = -1e9f;
#ifndef PW_RENDERFULLCONTENT
#define PW_RENDERFULLCONTENT 0x2
#endif

struct Bookmark { std::wstring name, path; HICON icon = nullptr; };
static std::vector<Bookmark> g_bookmarks;
static FILETIME g_bmTime = {};

static std::wstring DataDir()
{
    wchar_t p[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"APPDATA", p, MAX_PATH);
    if (!n || n > MAX_PATH - 40) return L"";
    std::wstring d = std::wstring(p) + L"\\MExplorer";
    CreateDirectoryW(d.c_str(), nullptr);
    return d;
}

static void Log(const wchar_t* fmt, ...)
{
    static std::mutex lm;
    std::lock_guard<std::mutex> lk(lm);
    std::wstring path = DataDir();
    if (path.empty()) return;
    path += L"\\hook.log";
    WIN32_FILE_ATTRIBUTE_DATA fa;
    if (GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fa) && fa.nFileSizeLow > 512 * 1024) DeleteFileW(path.c_str());
    FILE* f = nullptr;
    if (_wfopen_s(&f, path.c_str(), L"a, ccs=UTF-8") != 0 || !f) return;
    SYSTEMTIME st; GetLocalTime(&st);
    fwprintf(f, L"%02d:%02d:%02d.%03d [%lu] ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, GetCurrentThreadId());
    va_list a; va_start(a, fmt); vfwprintf(f, fmt, a); va_end(a);
    fputwc(L'\n', f);
    fclose(f);
}

static DWORD RegDword(const wchar_t* name, DWORD def)
{
    DWORD v = 0, sz = sizeof(v);
    return RegGetValueW(HKEY_CURRENT_USER, L"Software\\MExplorer", name, RRF_RT_REG_DWORD, nullptr, &v, &sz) == ERROR_SUCCESS ? v : def;
}

static std::wstring RegStr(const wchar_t* name)
{
    wchar_t buf[1024]; DWORD sz = sizeof(buf);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\MExplorer", name, RRF_RT_REG_SZ, nullptr, buf, &sz) != ERROR_SUCCESS) return L"";
    return buf;
}

static bool IsDark()
{
    DWORD v = 1, sz = sizeof(v);
    RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &v, &sz);
    return v == 0;
}

static int Scale(HWND h, int v) { UINT dpi = GetDpiForWindow(h); return MulDiv(v, dpi ? dpi : 96, 96); }

static bool IsClass(HWND h, const wchar_t* cls)
{
    wchar_t b[64]; GetClassNameW(h, b, 64); return wcscmp(b, cls) == 0;
}

// Mọi cửa sổ Explorer đã có MExplorer (ở mọi tiến trình explorer.exe), theo thứ tự chồng: trên cùng trước
static std::vector<HWND> AllFrames()
{
    std::vector<HWND> v;
    EnumWindows([](HWND h, LPARAM l) -> BOOL {
        if (IsClass(h, L"CabinetWClass") && GetPropW(h, L"MxState")) ((std::vector<HWND>*)l)->push_back(h);
        return TRUE; }, (LPARAM)&v);
    return v;
}

// Tự "móc" thủ tục cửa sổ (không dùng comctl32 để DLL nạp được ở mọi nơi)
static WNDPROC OldProc(HWND h, const wchar_t* key) { return (WNDPROC)GetPropW(h, key); }
static bool Hook(HWND h, const wchar_t* key, WNDPROC proc)
{
    if (GetPropW(h, key)) return false;
    WNDPROC old = (WNDPROC)SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)proc);
    SetPropW(h, key, (HANDLE)old);
    return true;
}
static void Unhook(HWND h, const wchar_t* key, WNDPROC mine)
{
    WNDPROC old = OldProc(h, key);
    if (old && (WNDPROC)GetWindowLongPtrW(h, GWLP_WNDPROC) == mine) SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)old);
    RemovePropW(h, key);
}

static void LaunchHost(const wchar_t* args)
{
    std::wstring host = RegStr(L"HostPath");
    if (host.empty()) { Log(L"no HostPath"); return; }
    ShellExecuteW(nullptr, L"open", host.c_str(), args, nullptr, SW_SHOWNORMAL);
}

// ======================================================================= shell: vị trí hiện tại, chuyển thư mục

// IShellBrowser của 1 cửa sổ Explorer (cách nhanh: WM_USER+7; dự phòng: danh sách cửa sổ Shell của Windows)
static IShellBrowser* FindBrowser(HWND frame)
{
    IShellBrowser* sb = (IShellBrowser*)SendMessageW(frame, WM_USER + 7, 0, 0);
    if (sb) { sb->AddRef(); return sb; }
    IShellWindows* sw = nullptr;
    if (FAILED(CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_ALL, IID_IShellWindows, (void**)&sw)) || !sw) return nullptr;
    long n = 0; sw->get_Count(&n);
    for (long i = 0; i < n && !sb; i++)
    {
        VARIANT v; VariantInit(&v); v.vt = VT_I4; v.lVal = i;
        IDispatch* d = nullptr;
        if (FAILED(sw->Item(v, &d)) || !d) continue;
        IWebBrowserApp* wb = nullptr;
        if (SUCCEEDED(d->QueryInterface(IID_IWebBrowserApp, (void**)&wb)) && wb)
        {
            SHANDLE_PTR hw = 0;
            if (SUCCEEDED(wb->get_HWND(&hw)) && (HWND)hw == frame)
            {
                IServiceProvider* sp = nullptr;
                if (SUCCEEDED(wb->QueryInterface(IID_IServiceProvider, (void**)&sp)) && sp)
                {
                    sp->QueryService(SID_STopLevelBrowser, IID_IShellBrowser, (void**)&sb);
                    sp->Release();
                }
            }
            wb->Release();
        }
        d->Release();
    }
    sw->Release();
    return sb;
}

static std::wstring PidlName(PCIDLIST_ABSOLUTE pidl, SIGDN kind)
{
    PWSTR s = nullptr;
    if (!pidl || FAILED(SHGetNameFromIDList(pidl, kind, &s)) || !s) return L"";
    std::wstring r = s; CoTaskMemFree(s); return r;
}

static HICON PidlIcon(PCIDLIST_ABSOLUTE pidl)
{
    SHFILEINFOW fi = {};
    if (pidl && SHGetFileInfoW((LPCWSTR)pidl, 0, &fi, sizeof(fi), SHGFI_PIDL | SHGFI_ICON | SHGFI_SMALLICON)) return fi.hIcon;
    return nullptr;
}

static HICON FolderIcon()
{
    static HICON ic = nullptr;
    if (!ic) { SHSTOCKICONINFO si = { sizeof(si) }; if (SUCCEEDED(SHGetStockIconInfo(SIID_FOLDER, SHGSI_ICON | SHGSI_SMALLICON, &si))) ic = si.hIcon; }
    return ic;
}

static PIDLIST_ABSOLUTE ThisPC() { PIDLIST_ABSOLUTE p = nullptr; SHGetKnownFolderIDList(FOLDERID_ComputerFolder, 0, nullptr, &p); return p; }

static PIDLIST_ABSOLUTE ParsePath(const std::wstring& path)
{
    PIDLIST_ABSOLUTE p = nullptr;
    SHParseDisplayName(path.c_str(), nullptr, &p, 0, nullptr);
    return p;
}

// ======================================================================= bookmark (dùng chung mọi cửa sổ)

static std::wstring BookmarkFile() { return DataDir() + L"\\bookmarks.txt"; }

static std::wstring FromUtf8(const std::string& s)
{
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0);
    std::wstring w(n, 0); MultiByteToWideChar(CP_UTF8, 0, s.data(), (int)s.size(), &w[0], n); return w;
}
static std::string ToUtf8(const std::wstring& w)
{
    if (w.empty()) return "";
    int n = WideCharToMultiByte(CP_UTF8, 0, w.data(), (int)w.size(), nullptr, 0, nullptr, nullptr);
    std::string s(n, 0); WideCharToMultiByte(CP_UTF8, 0, w.data(), (int)w.size(), &s[0], n, nullptr, nullptr); return s;
}

static HICON PathIcon(const std::wstring& path)
{
    SHFILEINFOW fi = {};
    if (SHGetFileInfoW(path.c_str(), 0, &fi, sizeof(fi), SHGFI_ICON | SHGFI_SMALLICON)) return fi.hIcon;
    return nullptr;
}

// đọc lại file nếu đã đổi (gọi khi giữ g_mx)
static void LoadBookmarksLocked(bool force)
{
    std::wstring file = BookmarkFile();
    WIN32_FILE_ATTRIBUTE_DATA fa = {};
    bool exists = GetFileAttributesExW(file.c_str(), GetFileExInfoStandard, &fa) != 0;
    if (!force && exists && CompareFileTime(&fa.ftLastWriteTime, &g_bmTime) == 0) return;
    if (!force && !exists && g_bmTime.dwLowDateTime == 0 && g_bmTime.dwHighDateTime == 0) return;
    for (auto& b : g_bookmarks) if (b.icon) DestroyIcon(b.icon);
    g_bookmarks.clear();
    g_bmTime = exists ? fa.ftLastWriteTime : FILETIME{};
    if (!exists) return;
    FILE* f = nullptr;
    if (_wfopen_s(&f, file.c_str(), L"rb") != 0 || !f) return;
    std::string all; char buf[4096]; size_t n;
    while ((n = fread(buf, 1, sizeof(buf), f)) > 0) all.append(buf, n);
    fclose(f);
    if (all.size() >= 3 && (unsigned char)all[0] == 0xEF) all = all.substr(3);
    size_t pos = 0;
    while (pos < all.size())
    {
        size_t e = all.find('\n', pos); if (e == std::string::npos) e = all.size();
        std::string line = all.substr(pos, e - pos); pos = e + 1;
        if (!line.empty() && line.back() == '\r') line.pop_back();
        size_t t = line.find('\t');
        if (t == std::string::npos) continue;
        Bookmark b; b.name = FromUtf8(line.substr(0, t)); b.path = FromUtf8(line.substr(t + 1));
        if (b.path.empty()) continue;
        b.icon = PathIcon(b.path);
        g_bookmarks.push_back(b);
    }
}

static void SaveBookmarksLocked()
{
    std::wstring file = BookmarkFile(), tmp = file + L".tmp";
    FILE* f = nullptr;
    if (_wfopen_s(&f, tmp.c_str(), L"wb") != 0 || !f) return;
    for (auto& b : g_bookmarks) { std::string l = ToUtf8(b.name) + "\t" + ToUtf8(b.path) + "\r\n"; fwrite(l.data(), 1, l.size(), f); }
    fclose(f);
    MoveFileExW(tmp.c_str(), file.c_str(), MOVEFILE_REPLACE_EXISTING);
    WIN32_FILE_ATTRIBUTE_DATA fa = {};
    if (GetFileAttributesExW(file.c_str(), GetFileExInfoStandard, &fa)) g_bmTime = fa.ftLastWriteTime;
}

static void BroadcastReload()
{
    for (HWND h : AllFrames()) PostMessageW(h, WM_MX_RELOAD, 0, 0);
}

// ======================================================================= trạng thái mỗi cửa sổ

struct Tab { PIDLIST_ABSOLUTE pidl = nullptr; std::wstring title; HICON icon = nullptr; float ax = NO_X; /* vị trí đang vẽ (trượt dần tới chỗ đúng) */ };

enum Hit { H_NONE, H_LOGO, H_TAB, H_TABX, H_NEW, H_MIN, H_MAX, H_CLOSE, H_MARK, H_MORE, H_MARKBAR, H_EMPTY };

struct Frame
{
    HWND hwnd = nullptr, bar = nullptr;
    std::vector<Tab> tabs;
    int active = 0;
    bool merging = false, synced = false;
    // vị trí đã tính khi vẽ
    std::vector<RECT> tabRc, markRc;
    RECT logoRc{}, newRc{}, minRc{}, maxRc{}, closeRc{}, moreRc{};
    int markVisible = 0;
    // chuột
    Hit hover = H_NONE; int hoverIdx = -1; Hit press = H_NONE; int pressIdx = -1;
    bool tracking = false;
    // kéo tab / bookmark
    bool dragging = false, torn = false, dragMark = false; int dragIdx = -1; POINT dragStart{}; int dragDx = 0; int dragX = 0;
    HWND hintTarget = nullptr;
    int dropHint = -1;   // chỗ chèn khi tab từ cửa sổ khác rê vào
    bool pulse = false;
    IShellBrowser* sb = nullptr;
    POINT tearPos = { -1, -1 };
    // hiệu ứng kéo giống Clover
    HWND preview = nullptr;          // ảnh thu nhỏ mờ đi theo chuột
    POINT previewOff{};
    std::wstring ghostTitle;         // tab "ma" của cửa sổ khác đang rê vào
    RECT ghostRc{}; float ghostAx = NO_X;
    int tabX0 = 0, tabStep = 1;
    bool animating = false;
};

static IShellBrowser* SB(Frame* f)
{
    if (!f->sb)
    {
        f->sb = FindBrowser(f->hwnd);
        static bool logged = false;
        if (!logged) { logged = true; Log(L"IShellBrowser %ls", f->sb ? L"ok" : L"NOT FOUND"); }
    }
    return f->sb;
}

static PIDLIST_ABSOLUTE CurrentPidl(Frame* f)
{
    IShellBrowser* sb = SB(f);
    if (!sb) return nullptr;
    IShellView* sv = nullptr;
    PIDLIST_ABSOLUTE pidl = nullptr;
    if (SUCCEEDED(sb->QueryActiveShellView(&sv)) && sv)
    {
        IFolderView* fv = nullptr;
        if (SUCCEEDED(sv->QueryInterface(IID_IFolderView, (void**)&fv)) && fv)
        {
            IPersistFolder2* pf = nullptr;
            if (SUCCEEDED(fv->GetFolder(IID_IPersistFolder2, (void**)&pf)) && pf) { pf->GetCurFolder(&pidl); pf->Release(); }
            fv->Release();
        }
        sv->Release();
    }
    return pidl;
}

static bool Browse(Frame* f, PCIDLIST_ABSOLUTE pidl, UINT flags = SBSP_SAMEBROWSER | SBSP_ABSOLUTE)
{
    IShellBrowser* sb = SB(f);
    if (!sb || !pidl) return false;
    HRESULT hr = sb->BrowseObject(pidl, flags);
    if (FAILED(hr)) Log(L"BrowseObject hr=0x%08X", (unsigned)hr);
    return SUCCEEDED(hr);
}

static Frame* State(HWND frame) { return (Frame*)GetPropW(frame, K_STATE); }
static int CapH(HWND frame) { int v = (int)(INT_PTR)GetPropW(frame, L"MxCapH"); return v > 0 ? v : Scale(frame, 31); }
// Kiểu gọn (như Clover): hàng tab nằm ngay chỗ thanh tiêu đề. Kiểu thường: hàng tab nằm dưới thanh tiêu đề gốc.
static bool Compact(HWND frame) { return GetPropW(frame, L"MxCompact") != nullptr; }
static int TabH(HWND frame) { return Compact(frame) ? CapH(frame) : Scale(frame, TAB_H); }
static int BarTop(HWND frame) { return Compact(frame) ? 0 : CapH(frame); }
static int BarH(HWND frame) { return TabH(frame) + Scale(frame, MARK_H); }
static int ChildOffset(HWND frame) { return Compact(frame) ? Scale(frame, MARK_H) : Scale(frame, TAB_H + MARK_H); }

static void Repaint(Frame* f) { if (f && f->bar) InvalidateRect(f->bar, nullptr, FALSE); }

static void FreeTab(Tab& t) { if (t.pidl) ILFree(t.pidl); if (t.icon) DestroyIcon(t.icon); t.pidl = nullptr; t.icon = nullptr; }

static void SetTabPidl(Tab& t, PIDLIST_ABSOLUTE pidl)   // nhận quyền sở hữu pidl
{
    if (t.pidl) ILFree(t.pidl);
    if (t.icon) DestroyIcon(t.icon);
    t.pidl = pidl;
    t.title = PidlName(pidl, SIGDN_NORMALDISPLAY);
    t.icon = PidlIcon(pidl);
}

static void DumpState(Frame* f, const wchar_t* why)
{
    std::wstring s;
    for (size_t i = 0; i < f->tabs.size(); i++) { if (i) s += L" | "; s += f->tabs[i].title; if ((int)i == f->active) s += L"*"; }
    size_t nf = AllFrames().size(), nb; { std::lock_guard<std::mutex> lk(g_mx); nb = g_bookmarks.size(); }
    Log(L"STATE %ls frame=%p frames=%zu marks=%zu tabs=[%ls]", why, f->hwnd, nf, nb, s.c_str());
}

// ======================================================================= thao tác tab

static void ActivateTab(Frame* f, int i)
{
    if (i < 0 || i >= (int)f->tabs.size()) return;
    if (i == f->active) return;
    f->active = i;
    Browse(f, f->tabs[i].pidl);
    Repaint(f);
}

static void AddTab(Frame* f, PIDLIST_ABSOLUTE pidl, bool activate, int index = -1)   // nhận quyền sở hữu pidl
{
    if (!pidl) pidl = ThisPC();
    Tab t; SetTabPidl(t, pidl);
    if (index < 0 || index > (int)f->tabs.size()) index = (int)f->tabs.size();
    f->tabs.insert(f->tabs.begin() + index, t);
    if (index <= f->active && f->tabs.size() > 1 && !activate) f->active++;
    if (activate) { f->active = -1; ActivateTab(f, index); }
    Repaint(f);
}

static void RemoveTab(Frame* f, int i, bool closeWindowIfEmpty)
{
    if (i < 0 || i >= (int)f->tabs.size()) return;
    if (f->tabs.size() == 1)
    {
        if (closeWindowIfEmpty) PostMessageW(f->hwnd, WM_CLOSE, 0, 0);
        return;
    }
    bool wasActive = i == f->active;
    FreeTab(f->tabs[i]);
    f->tabs.erase(f->tabs.begin() + i);
    if (wasActive) { int n = min(i, (int)f->tabs.size() - 1); f->active = -1; ActivateTab(f, n); }
    else if (i < f->active) f->active--;
    Repaint(f);
}

static void ToggleBookmark(Frame* f)
{
    if (f->tabs.empty()) return;
    auto& t = f->tabs[f->active];
    std::wstring path = PidlName(t.pidl, SIGDN_DESKTOPABSOLUTEPARSING);
    if (path.empty()) return;
    {
        std::lock_guard<std::mutex> lk(g_mx);
        LoadBookmarksLocked(false);
        auto it = std::find_if(g_bookmarks.begin(), g_bookmarks.end(), [&](const Bookmark& b) { return _wcsicmp(b.path.c_str(), path.c_str()) == 0; });
        if (it != g_bookmarks.end()) { if (it->icon) DestroyIcon(it->icon); g_bookmarks.erase(it); }
        else { Bookmark b; b.name = t.title; b.path = path; b.icon = PathIcon(path); g_bookmarks.push_back(b); }
        SaveBookmarksLocked();
    }
    BroadcastReload();
}

static HWND OtherFrame(HWND not_this)
{
    for (HWND h : AllFrames()) if (h != not_this && IsWindowVisible(h)) return h;   // cửa sổ dùng gần nhất (trên cùng)
    return nullptr;
}

// chuyển tab i của f sang cửa sổ target (vị trí index, -2 = theo chỗ đang rê)
static void SendTabTo(Frame* f, int i, HWND target, int index)
{
    if (i < 0 || i >= (int)f->tabs.size() || !target) return;
    // gửi dữ liệu thư mục (không gửi con trỏ) để chạy được cả khi cửa sổ kia ở tiến trình explorer.exe khác
    UINT sz = ILGetSize(f->tabs[i].pidl);
    std::vector<BYTE> buf(8 + sz);
    int flags = index == -2 ? 3 : 1;
    memcpy(&buf[0], &flags, 4); memcpy(&buf[4], &index, 4); memcpy(&buf[8], f->tabs[i].pidl, sz);
    COPYDATASTRUCT cd = { COPY_ADDTAB, (DWORD)buf.size(), buf.data() };
    DWORD pid = 0; GetWindowThreadProcessId(target, &pid);
    AllowSetForegroundWindow(pid);
    DWORD_PTR res = 0;
    if (!SendMessageTimeoutW(target, WM_COPYDATA, (WPARAM)f->hwnd, (LPARAM)&cd, SMTO_ABORTIFHUNG, 3000, &res) || res != 1)
    { Log(L"SendTabTo failed"); return; }
    if (f->tabs.size() == 1) PostMessageW(f->hwnd, WM_CLOSE, 0, 0);
    else RemoveTab(f, i, false);
}

// cửa sổ mới tách ra được đặt đúng chỗ thả chuột ngay lúc nó vừa hiện (trước khi kịp vẽ ở chỗ mặc định)
static HWINEVENTHOOK g_tearHook = nullptr;
static std::atomic<DWORD> g_tearUntil{ 0 };
static std::atomic<LONG> g_tearX{ 0 }, g_tearY{ 0 };
static HWND g_tearSrc = nullptr;
static void CALLBACK TearShowProc(HWINEVENTHOOK, DWORD, HWND hwnd, LONG obj, LONG child, DWORD, DWORD)
{
    if (obj != OBJID_WINDOW || child != CHILDID_SELF || !hwnd || hwnd == g_tearSrc) return;
    DWORD until = g_tearUntil;
    if (!until || GetTickCount() > until || !IsClass(hwnd, L"CabinetWClass") || State(hwnd)) return;
    g_tearUntil = 0;
    if (!IsZoomed(hwnd)) SetWindowPos(hwnd, nullptr, g_tearX, g_tearY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
}

// tách tab i ra cửa sổ Explorer mới, góc trên trái đặt tại pt (màn hình)
static void TearTab(Frame* f, int i, POINT pt)
{
    if (i < 0 || i >= (int)f->tabs.size() || f->tabs.size() < 2) return;
    g_tearX = pt.x; g_tearY = pt.y; g_tearSrc = f->hwnd; g_tearUntil = GetTickCount() + 6000;
    if (!g_tearHook) g_tearHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, g_inst, TearShowProc, GetCurrentProcessId(), 0, WINEVENT_INCONTEXT);
    if (f->bar) SetTimer(f->bar, 3, 7000, nullptr);   // gỡ hook sau đó
    PIDLIST_ABSOLUTE copy = ILClone(f->tabs[i].pidl);
    // cửa sổ sắp mở ra (có thể ở tiến trình khác) đọc mấy giá trị này: không tự gộp, đặt vào chỗ thả chuột
    SetPropW(f->hwnd, L"MxNoMerge", (HANDLE)(INT_PTR)(GetTickCount() + 6000));
    SetPropW(f->hwnd, L"MxTearX", (HANDLE)(INT_PTR)pt.x);
    SetPropW(f->hwnd, L"MxTearY", (HANDLE)(INT_PTR)pt.y);
    RemoveTab(f, i, false);
    if (!Browse(f, copy, SBSP_NEWBROWSER | SBSP_ABSOLUTE)) Log(L"tear: BrowseObject(new) failed");
    ILFree(copy);
}

// ======================================================================= vẽ

struct Palette
{
    COLORREF strip, tabOff, tabHover, tabOn, text, textDim, marks, markHover, line, btnHover, red, green;
};
static Palette Colors(bool active)
{
    Palette p;
    if (IsDark())
    {
        p.strip = active ? RGB(0x1C, 0x1C, 0x1C) : RGB(0x26, 0x26, 0x26);
        p.tabOff = RGB(0x2C, 0x2C, 0x2C); p.tabHover = RGB(0x36, 0x36, 0x36); p.tabOn = RGB(0x19, 0x19, 0x19);
        p.text = RGB(0xF2, 0xF2, 0xF2); p.textDim = RGB(0xA0, 0xA0, 0xA0);
        p.marks = RGB(0x19, 0x19, 0x19); p.markHover = RGB(0x33, 0x33, 0x33); p.line = RGB(0x2E, 0x2E, 0x2E);
        p.btnHover = RGB(0x3A, 0x3A, 0x3A);
    }
    else
    {
        p.strip = active ? RGB(0xDE, 0xE1, 0xE6) : RGB(0xEC, 0xEE, 0xF1);
        p.tabOff = RGB(0xCC, 0xD0, 0xD6); p.tabHover = RGB(0xEA, 0xEC, 0xEF); p.tabOn = RGB(0xFF, 0xFF, 0xFF);
        p.text = RGB(0x1F, 0x1F, 0x1F); p.textDim = RGB(0x6B, 0x6B, 0x6B);
        p.marks = RGB(0xFF, 0xFF, 0xFF); p.markHover = RGB(0xE5, 0xF3, 0xFF); p.line = RGB(0xE5, 0xE5, 0xE5);
        p.btnHover = RGB(0xCF, 0xD2, 0xD7);
    }
    p.red = RGB(0xE8, 0x11, 0x23); p.green = RGB(0x1F, 0xA4, 0x63);
    return p;
}

static Gdiplus::Color GC(COLORREF c, BYTE a = 255) { return Gdiplus::Color(a, GetRValue(c), GetGValue(c), GetBValue(c)); }

static void FillTrap(Gdiplus::Graphics& g, const RECT& r, int slope, int rad, COLORREF c, COLORREF border = CLR_INVALID)
{
    Gdiplus::GraphicsPath p;
    float x0 = (float)r.left, x1 = (float)r.right, y0 = (float)r.top, y1 = (float)r.bottom, s = (float)slope, R = (float)rad;
    p.AddLine(x0, y1, x0 + s, y0 + R);
    p.AddArc(x0 + s, y0, 2 * R, 2 * R, 180, 90);
    p.AddLine(x0 + s + R, y0, x1 - s - R, y0);
    p.AddArc(x1 - s - 2 * R, y0, 2 * R, 2 * R, 270, 90);
    p.AddLine(x1 - s, y0 + R, x1, y1);
    p.CloseFigure();
    Gdiplus::SolidBrush b(GC(c));
    g.FillPath(&b, &p);
    if (border != CLR_INVALID) { Gdiplus::Pen pen(GC(border), 1.5f); g.DrawPath(&pen, &p); }
}

static HFONT UiFont(HWND h, int px, int weight = FW_NORMAL, const wchar_t* face = L"Segoe UI")
{
    return CreateFontW(-Scale(h, px), 0, 0, 0, weight, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, face);
}

static void Layout(Frame* f, HWND h, const RECT& rc)
{
    HWND fr = f->hwnd;
    int capH = TabH(fr);   // trong toạ độ của thanh: hàng tab ở trên, bookmark ở dưới
    int tabTop, right;
    if (Compact(fr))
    {
        // hàng tab che mất 3 nút của Explorer → tự vẽ 3 nút giống hệt nút Windows 10
        int bw = Scale(h, 46), top = IsZoomed(fr) ? 0 : Scale(h, 1);
        f->closeRc = { rc.right - bw, top, rc.right, capH };
        f->maxRc = { rc.right - bw * 2, top, rc.right - bw, capH };
        f->minRc = { rc.right - bw * 3, top, rc.right - bw * 2, capH };
        tabTop = max(Scale(h, 6), capH - Scale(h, 28));
        right = f->minRc.left - Scale(h, 104);   // luôn chừa ~70px trống sau nút + để kéo cửa sổ (như Chrome)
    }
    else
    {
        f->closeRc = f->maxRc = f->minRc = RECT{};   // dùng 3 nút của thanh tiêu đề gốc
        tabTop = Scale(h, 6);
        right = rc.right - Scale(h, 104);
    }
    f->logoRc = { Scale(h, 6), tabTop + Scale(h, 1), Scale(h, 38), capH - Scale(h, 2) };
    int x0 = Scale(h, 44), avail = right - x0;
    int nt = (int)f->tabs.size();
    bool ghost = f->dropHint >= 0;
    bool hideDrag = f->dragging && f->torn && !f->dragMark && nt > 1 && f->dragIdx >= 0 && f->dragIdx < nt;   // tab đang kéo ra ngoài: chừa chỗ trống khép lại
    int n = max(1, nt + (ghost ? 1 : 0) - (hideDrag ? 1 : 0));
    int tw = min(Scale(h, 220), max(Scale(h, 56), (avail + (n - 1) * Scale(h, 8)) / n));
    int step = tw - Scale(h, 8);
    f->tabX0 = x0; f->tabStep = max(1, step);
    f->tabRc.clear();
    int slot = 0, gh = min(f->dropHint, nt);
    auto slotRc = [&](int k) { int x = x0 + k * step; return RECT{ x, tabTop, x + tw, capH }; };
    for (int i = 0; i < nt; i++)
    {
        if (ghost && slot == gh) f->ghostRc = slotRc(slot++);
        if (hideDrag && i == f->dragIdx) { RECT r = slotRc(slot); r.right = r.left; f->tabRc.push_back(r); continue; }
        f->tabRc.push_back(slotRc(slot++));
    }
    if (ghost && gh >= nt) f->ghostRc = slotRc(slot++);
    int nx = slot == 0 ? x0 : x0 + (slot - 1) * step + tw + Scale(h, 4);
    int nb = Scale(h, 28);
    f->newRc = { nx, tabTop + (capH - tabTop - nb) / 2, nx + nb, tabTop + (capH - tabTop - nb) / 2 + nb };
    // bookmark
    f->markRc.clear();
    std::lock_guard<std::mutex> lk(g_mx);
    HDC dc = GetDC(h);
    HFONT font = UiFont(h, 12); HGDIOBJ old = SelectObject(dc, font);
    int x = Scale(h, 6), y0 = capH + Scale(h, 3), y1 = capH + Scale(h, MARK_H) - Scale(h, 3);
    int limit = rc.right - Scale(h, 34);
    f->markVisible = 0;
    for (auto& b : g_bookmarks)
    {
        SIZE sz; GetTextExtentPoint32W(dc, b.name.c_str(), (int)b.name.size(), &sz);
        int w = Scale(h, 8) + Scale(h, 16) + Scale(h, 6) + min((int)sz.cx, Scale(h, 160)) + Scale(h, 8);
        if (x + w > limit) break;
        f->markRc.push_back({ x, y0, x + w, y1 });
        x += w + Scale(h, 2);
        f->markVisible++;
    }
    f->moreRc = f->markVisible < (int)g_bookmarks.size() ? RECT{ rc.right - Scale(h, 30), y0, rc.right - Scale(h, 6), y1 } : RECT{};
    SelectObject(dc, old); DeleteObject(font); ReleaseDC(h, dc);
}

static void DrawGlyph(HDC dc, HWND h, const RECT& r, const wchar_t* ch, COLORREF c, int px)
{
    HFONT f = CreateFontW(-Scale(h, px), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe MDL2 Assets");
    HGDIOBJ old = SelectObject(dc, f);
    SetTextColor(dc, c);
    RECT rr = r; DrawTextW(dc, ch, -1, &rr, DT_SINGLELINE | DT_VCENTER | DT_CENTER | DT_NOPREFIX);
    SelectObject(dc, old); DeleteObject(f);
}

static void Paint(Frame* f, HWND h, HDC dc, const RECT& rc)
{
    HWND fr = f->hwnd;
    bool act = GetActiveWindow() == fr || GetForegroundWindow() == fr;
    Palette p = Colors(act);
    Layout(f, h, rc);
    int capH = TabH(fr);
    RECT strip = rc; strip.bottom = capH;
    HBRUSH b = CreateSolidBrush(p.strip); FillRect(dc, &strip, b); DeleteObject(b);
    RECT marks = rc; marks.top = capH;
    b = CreateSolidBrush(p.marks); FillRect(dc, &marks, b); DeleteObject(b);
    RECT ln = { rc.left, rc.bottom - 1, rc.right, rc.bottom };
    b = CreateSolidBrush(p.line); FillRect(dc, &ln, b); DeleteObject(b);

    Gdiplus::Graphics g(dc);
    g.SetSmoothingMode(Gdiplus::SmoothingModeAntiAlias);
    SetBkMode(dc, TRANSPARENT);
    HFONT font = UiFont(h, 12); HGDIOBJ oldFont = SelectObject(dc, font);
    int slope = Scale(h, 8), rad = Scale(h, 5), is = Scale(h, 16);

    // logo + chấm cập nhật
    if (f->hover == H_LOGO) { HBRUSH hb = CreateSolidBrush(p.btnHover); FillRect(dc, &f->logoRc, hb); DeleteObject(hb); }
    static HICON logo = nullptr;
    if (!logo) { std::wstring host = RegStr(L"HostPath"); if (!host.empty()) ExtractIconExW(host.c_str(), 0, nullptr, &logo, 1); }
    int ly = (f->logoRc.top + f->logoRc.bottom - is) / 2, lx = (f->logoRc.left + f->logoRc.right - is) / 2;
    if (logo) DrawIconEx(dc, lx, ly, logo, is, is, 0, nullptr, DI_NORMAL);
    std::wstring upd = RegStr(L"UpdateStatus");
    if (upd == L"latest" || upd == L"available")
    {
        float d = (float)Scale(h, 6), cx = (float)(lx + is) - d / 2, cy = (float)ly;
        if (upd == L"available" && f->pulse) { Gdiplus::SolidBrush halo(GC(p.green, 90)); g.FillEllipse(&halo, cx - d, cy - d, d * 2, d * 2); }
        Gdiplus::SolidBrush gb(GC(p.green)); g.FillEllipse(&gb, cx - d / 2, cy - d / 2, d, d);
    }

    // tab: không chọn trước, tab đang chọn vẽ sau cùng (đè lên)
    // vị trí trượt: tab mới hiện ngay chỗ của nó, tab khác trượt dần tới chỗ mới
    for (int i = 0; i < (int)f->tabs.size(); i++)
    {
        float t = (float)f->tabRc[i].left;
        if (f->tabs[i].ax == NO_X) f->tabs[i].ax = t;
    }
    bool need = false;
    for (int i = 0; i < (int)f->tabs.size(); i++)
        if (fabsf(f->tabs[i].ax - f->tabRc[i].left) > 0.5f && !(f->dragging && !f->dragMark && i == f->dragIdx)) need = true;
    if (f->dropHint >= 0)
    {
        if (f->ghostAx == NO_X) f->ghostAx = (float)f->ghostRc.left;
        if (fabsf(f->ghostAx - f->ghostRc.left) > 0.5f) need = true;
    }
    if (need && !f->animating) { f->animating = true; SetTimer(h, 2, 15, nullptr); }
    auto drawTab = [&](int i, int dx, bool lifted)
    {
        if (f->tabRc[i].right <= f->tabRc[i].left) return;   // tab đang được kéo ra ngoài
        RECT r = f->tabRc[i];
        if (!lifted) dx = (int)lroundf(f->tabs[i].ax) - r.left;
        OffsetRect(&r, dx, 0);
        bool on = i == f->active;
        COLORREF c = on ? p.tabOn : (f->hover == H_TAB && f->hoverIdx == i ? p.tabHover : p.tabOff);
        FillTrap(g, r, slope, rad, c, lifted ? RGB(0xE5, 0x38, 0x3B) : CLR_INVALID);
        Tab& t = f->tabs[i];
        int ix = r.left + slope + Scale(h, 8), iy = r.top + (r.bottom - r.top - is) / 2;
        DrawIconEx(dc, ix, iy, t.icon ? t.icon : FolderIcon(), is, is, 0, nullptr, DI_NORMAL);
        RECT tr = { ix + is + Scale(h, 7), r.top, r.right - slope - Scale(h, 24), r.bottom };
        SetTextColor(dc, on || act ? p.text : p.textDim);
        DrawTextW(dc, t.title.c_str(), -1, &tr, DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
        if (on || ((f->hover == H_TAB || f->hover == H_TABX) && f->hoverIdx == i))
        {
            RECT xr = { r.right - slope - Scale(h, 22), r.top + (r.bottom - r.top - Scale(h, 18)) / 2, r.right - slope - Scale(h, 4), 0 };
            xr.bottom = xr.top + Scale(h, 18);
            if (f->hover == H_TABX && f->hoverIdx == i) { Gdiplus::SolidBrush hb(GC(p.btnHover)); g.FillEllipse(&hb, (float)xr.left, (float)xr.top, (float)(xr.right - xr.left), (float)(xr.bottom - xr.top)); }
            Gdiplus::Pen pen(GC(p.textDim), (float)Scale(h, 1) * 1.2f);
            float m = (float)Scale(h, 5);
            g.DrawLine(&pen, xr.left + m, xr.top + m, xr.right - m, xr.bottom - m);
            g.DrawLine(&pen, xr.right - m, xr.top + m, xr.left + m, xr.bottom - m);
        }
    };
    for (int i = 0; i < (int)f->tabs.size(); i++) if (i != f->active && !(f->dragging && !f->dragMark && i == f->dragIdx)) drawTab(i, 0, false);
    if (f->active >= 0 && f->active < (int)f->tabs.size() && !(f->dragging && !f->dragMark && f->active == f->dragIdx)) drawTab(f->active, 0, false);
    if (f->dragging && !f->dragMark && !f->torn && f->dragIdx >= 0 && f->dragIdx < (int)f->tabs.size()) drawTab(f->dragIdx, f->dragDx, true);
    // tab "ma": tab từ cửa sổ khác đang rê vào, các tab khác dạt ra chừa chỗ
    if (f->dropHint >= 0)
    {
        RECT r = f->ghostRc; OffsetRect(&r, (int)lroundf(f->ghostAx) - r.left, 0);
        FillTrap(g, r, slope, rad, p.tabOn, RGB(0xE5, 0x38, 0x3B));
        int ix = r.left + slope + Scale(h, 8), iy = r.top + (r.bottom - r.top - is) / 2;
        DrawIconEx(dc, ix, iy, FolderIcon(), is, is, 0, nullptr, DI_NORMAL);
        RECT tr = { ix + is + Scale(h, 7), r.top, r.right - slope - Scale(h, 8), r.bottom };
        SetTextColor(dc, p.text);
        DrawTextW(dc, f->ghostTitle.c_str(), -1, &tr, DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
    }
    // nút tab mới
    if (f->hover == H_NEW) { Gdiplus::SolidBrush hb(GC(p.btnHover)); g.FillEllipse(&hb, (float)f->newRc.left, (float)f->newRc.top, (float)(f->newRc.right - f->newRc.left), (float)(f->newRc.bottom - f->newRc.top)); }
    {
        Gdiplus::Pen pen(GC(p.textDim), (float)Scale(h, 1) * 1.4f);
        float cx = (f->newRc.left + f->newRc.right) / 2.f, cy = (f->newRc.top + f->newRc.bottom) / 2.f, m = (float)Scale(h, 6);
        g.DrawLine(&pen, cx - m, cy, cx + m, cy); g.DrawLine(&pen, cx, cy - m, cx, cy + m);
    }
    // 3 nút cửa sổ (giống nút gốc của Windows 10)
    struct { RECT* r; Hit hit; const wchar_t* glyph; } caps[3] = {
        { &f->minRc, H_MIN, L"\uE921" }, { &f->maxRc, H_MAX, IsZoomed(fr) ? L"\uE923" : L"\uE922" }, { &f->closeRc, H_CLOSE, L"\uE8BB" } };
    for (auto& c : caps)
    {
        if (c.r->right <= c.r->left) continue;
        bool hov = f->hover == c.hit, pr = f->press == c.hit && hov;
        COLORREF fg = act ? p.text : p.textDim;
        if (hov)
        {
            COLORREF bg = c.hit == H_CLOSE ? (pr ? RGB(0xF1, 0x70, 0x7A) : p.red) : (pr ? p.tabOff : p.btnHover);
            HBRUSH hb = CreateSolidBrush(bg); FillRect(dc, c.r, hb); DeleteObject(hb);
            if (c.hit == H_CLOSE) fg = RGB(255, 255, 255);
        }
        DrawGlyph(dc, h, *c.r, c.glyph, fg, 10);
    }
    // bookmark
    {
        std::lock_guard<std::mutex> lk(g_mx);
        for (int i = 0; i < f->markVisible && i < (int)g_bookmarks.size(); i++)
        {
            RECT r = f->markRc[i];
            if (f->dragging && f->dragMark && i == f->dragIdx) OffsetRect(&r, f->dragDx, 0);
            if ((f->hover == H_MARK && f->hoverIdx == i) || (f->dragging && f->dragMark && i == f->dragIdx))
            {
                HBRUSH hb = CreateSolidBrush(p.markHover); FillRect(dc, &r, hb); DeleteObject(hb);
            }
            DrawIconEx(dc, r.left + Scale(h, 8), (r.top + r.bottom - is) / 2, g_bookmarks[i].icon ? g_bookmarks[i].icon : FolderIcon(), is, is, 0, nullptr, DI_NORMAL);
            RECT tr = { r.left + Scale(h, 8) + is + Scale(h, 6), r.top, r.right - Scale(h, 6), r.bottom };
            SetTextColor(dc, p.text);
            DrawTextW(dc, g_bookmarks[i].name.c_str(), -1, &tr, DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
        }
        if (g_bookmarks.empty())
        {
            RECT tr = { Scale(h, 12), capH, rc.right, rc.bottom };
            SetTextColor(dc, p.textDim);
            DrawTextW(dc, L"Bấm Ctrl+D (hoặc chuột phải vào đây) để thêm thư mục đang mở vào bookmark", -1, &tr, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
        }
        if (f->moreRc.right > f->moreRc.left)
        {
            if (f->hover == H_MORE) { HBRUSH hb = CreateSolidBrush(p.markHover); FillRect(dc, &f->moreRc, hb); DeleteObject(hb); }
            SetTextColor(dc, p.text);
            RECT mr = f->moreRc; DrawTextW(dc, L"\u00BB", -1, &mr, DT_SINGLELINE | DT_VCENTER | DT_CENTER);
        }
    }
    SelectObject(dc, oldFont); DeleteObject(font);
}

// ======================================================================= chuột trên thanh

static Hit HitTest(Frame* f, POINT p, int* idx)
{
    *idx = -1;
    if (PtInRect(&f->closeRc, p)) return H_CLOSE;
    if (PtInRect(&f->maxRc, p)) return H_MAX;
    if (PtInRect(&f->minRc, p)) return H_MIN;
    if (PtInRect(&f->logoRc, p)) return H_LOGO;
    if (PtInRect(&f->newRc, p)) return H_NEW;
    HWND h = f->bar;
    int slope = Scale(h, 8);
    // tab đang chọn nằm trên cùng → kiểm tra trước
    std::vector<int> order;
    if (f->active >= 0 && f->active < (int)f->tabRc.size()) order.push_back(f->active);
    for (int i = 0; i < (int)f->tabRc.size(); i++) if (i != f->active) order.push_back(i);
    for (int i : order)
    {
        RECT r = f->tabRc[i]; r.left += slope / 2; r.right -= slope / 2;
        if (PtInRect(&r, p))
        {
            *idx = i;
            RECT xr = { f->tabRc[i].right - slope - Scale(h, 22), r.top, f->tabRc[i].right - slope - Scale(h, 4), r.bottom };
            return PtInRect(&xr, p) ? H_TABX : H_TAB;
        }
    }
    for (int i = 0; i < (int)f->markRc.size(); i++) if (PtInRect(&f->markRc[i], p)) { *idx = i; return H_MARK; }
    if (f->moreRc.right > f->moreRc.left && PtInRect(&f->moreRc, p)) return H_MORE;
    if (p.y >= TabH(f->hwnd)) return H_MARKBAR;
    return H_EMPTY;
}

// chỗ bấm-kéo được để di chuyển cửa sổ: chỗ trống hàng tab, chỗ trống hàng bookmark, dải mỏng phía trên tab
static bool DragZone(Frame* f, POINT p, Hit hit)
{
    if (hit == H_EMPTY || hit == H_MARKBAR) return true;
    if (!IsZoomed(f->hwnd) && p.y < Scale(f->bar, 8) && (hit == H_TAB || hit == H_TABX || hit == H_NEW || hit == H_LOGO)) return true;
    return false;
}

static int InsertIndexAt(Frame* f, int x)
{
    int k = (x - f->tabX0) / f->tabStep;
    return max(0, min(k, (int)f->tabs.size()));
}

static bool Cloaked(HWND h) { DWORD c = 0; return SUCCEEDED(DwmGetWindowAttribute(h, DWMWA_CLOAKED, &c, sizeof(c))) && c; }

static HWND FrameStripAt(POINT screen, HWND exclude)
{
    HWND w = WindowFromPoint(screen);
    HWND root = w ? GetAncestor(w, GA_ROOT) : nullptr;
    if (root && root == exclude)
    {
        // cửa sổ đang kéo tab nằm đè lên: tìm cửa sổ ngay bên dưới nó
        root = nullptr;
        for (HWND o = GetWindow(exclude, GW_HWNDNEXT); o; o = GetWindow(o, GW_HWNDNEXT))
        {
            if (!IsWindowVisible(o) || IsIconic(o) || Cloaked(o)) continue;
            if (GetWindowLongPtrW(o, GWL_EXSTYLE) & WS_EX_TRANSPARENT) continue;
            RECT r; GetWindowRect(o, &r);
            if (PtInRect(&r, screen)) { root = o; break; }
        }
    }
    if (!root || root == exclude || !State(root)) return nullptr;
    POINT p = screen; ScreenToClient(root, &p);
    int top = BarTop(root);
    return p.y >= top - Scale(root, 6) && p.y < top + TabH(root) + Scale(root, 6) ? root : nullptr;
}

static std::wstring InputBox(HWND owner, const wchar_t* title, const std::wstring& init);

static void ShowTabMenu(Frame* f, int i, POINT scr)
{
    HMENU m = CreatePopupMenu();
    AppendMenuW(m, MF_STRING, 1, L"Tab mới\tCtrl+T");
    AppendMenuW(m, MF_STRING, 2, L"Nhân đôi tab");
    AppendMenuW(m, MF_STRING | (f->tabs.size() > 1 ? 0 : MF_GRAYED), 3, L"Tách ra cửa sổ mới");
    AppendMenuW(m, MF_STRING, 4, L"Thêm / bỏ bookmark\tCtrl+D");
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(m, MF_STRING, 5, L"Đóng tab\tCtrl+W");
    AppendMenuW(m, MF_STRING | (f->tabs.size() > 1 ? 0 : MF_GRAYED), 6, L"Đóng các tab khác");
    int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, scr.x, scr.y, 0, f->bar, nullptr);
    DestroyMenu(m);
    switch (cmd)
    {
    case 1: AddTab(f, nullptr, true); break;
    case 2: AddTab(f, ILClone(f->tabs[i].pidl), true, i + 1); break;
    case 3: { POINT pt = { scr.x + Scale(f->bar, 40), scr.y + Scale(f->bar, 40) }; TearTab(f, i, pt); break; }
    case 4: if (i != f->active) ActivateTab(f, i); ToggleBookmark(f); break;
    case 5: RemoveTab(f, i, true); break;
    case 6:
        for (int k = (int)f->tabs.size() - 1; k >= 0; k--) if (k != i) { FreeTab(f->tabs[k]); f->tabs.erase(f->tabs.begin() + k); if (k < i) i--; }
        f->active = i; Repaint(f); break;
    }
}

static void OpenBookmark(Frame* f, int i, bool newTab)
{
    std::wstring path;
    { std::lock_guard<std::mutex> lk(g_mx); if (i < 0 || i >= (int)g_bookmarks.size()) return; path = g_bookmarks[i].path; }
    PIDLIST_ABSOLUTE p = ParsePath(path);
    if (!p) { MessageBoxW(f->hwnd, (L"Không tìm thấy thư mục:\n" + path).c_str(), L"MExplorer", MB_ICONWARNING); return; }
    if (newTab) AddTab(f, p, true);
    else { Browse(f, p); ILFree(p); }
}

static void ShowMarkMenu(Frame* f, int i, POINT scr)
{
    HMENU m = CreatePopupMenu();
    if (i >= 0)
    {
        AppendMenuW(m, MF_STRING, 1, L"Mở");
        AppendMenuW(m, MF_STRING, 2, L"Mở trong tab mới");
        AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
        AppendMenuW(m, MF_STRING, 3, L"Đổi tên…");
        AppendMenuW(m, MF_STRING, 4, L"Xoá bookmark");
        AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    }
    AppendMenuW(m, MF_STRING, 5, L"Thêm / bỏ bookmark thư mục đang mở\tCtrl+D");
    AppendMenuW(m, MF_STRING, 6, L"Quản lý bookmark…");
    int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, scr.x, scr.y, 0, f->bar, nullptr);
    DestroyMenu(m);
    switch (cmd)
    {
    case 1: OpenBookmark(f, i, false); break;
    case 2: OpenBookmark(f, i, true); break;
    case 3:
    {
        std::wstring old;
        { std::lock_guard<std::mutex> lk(g_mx); if (i < 0 || i >= (int)g_bookmarks.size()) break; old = g_bookmarks[i].name; }
        std::wstring nn = InputBox(f->hwnd, L"Đổi tên bookmark", old);
        if (nn.empty() || nn == old) break;
        { std::lock_guard<std::mutex> lk(g_mx); if (i < (int)g_bookmarks.size()) { g_bookmarks[i].name = nn; SaveBookmarksLocked(); } }
        BroadcastReload(); break;
    }
    case 4:
        { std::lock_guard<std::mutex> lk(g_mx); if (i >= 0 && i < (int)g_bookmarks.size()) { if (g_bookmarks[i].icon) DestroyIcon(g_bookmarks[i].icon); g_bookmarks.erase(g_bookmarks.begin() + i); SaveBookmarksLocked(); } }
        BroadcastReload(); break;
    case 5: ToggleBookmark(f); break;
    case 6: LaunchHost(L"--settings"); break;
    }
}

static void ShowMoreMenu(Frame* f, POINT scr)
{
    HMENU m = CreatePopupMenu();
    {
        std::lock_guard<std::mutex> lk(g_mx);
        for (int i = f->markVisible; i < (int)g_bookmarks.size(); i++) AppendMenuW(m, MF_STRING, 100 + i, g_bookmarks[i].name.c_str());
    }
    int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, scr.x, scr.y, 0, f->bar, nullptr);
    DestroyMenu(m);
    if (cmd >= 100) OpenBookmark(f, cmd - 100, false);
}

static void ShowLogoMenu(Frame* f)
{
    POINT scr = { f->logoRc.left, f->logoRc.bottom }; ClientToScreen(f->bar, &scr);
    std::wstring st = RegStr(L"UpdateStatus"), nv = RegStr(L"NewVersion");
    std::wstring upd = st == L"available" ? L"Cập nhật lên v" + nv + L" (bản mới)" : st == L"latest" ? L"Kiểm tra cập nhật\t✓ latest" : L"Kiểm tra cập nhật";
    HMENU m = CreatePopupMenu();
    AppendMenuW(m, MF_STRING, 1, L"Cài đặt…");
    AppendMenuW(m, MF_STRING, 2, L"Thêm / bỏ bookmark thư mục này\tCtrl+D");
    AppendMenuW(m, MF_STRING, 3, L"Phím tắt");
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(m, MF_STRING, 4, upd.c_str());
    AppendMenuW(m, MF_STRING, 5, L"What's new");
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    std::wstring ver = L"MExplorer v" + RegStr(L"Version") + L" · Created by Mondiro";
    AppendMenuW(m, MF_STRING | MF_GRAYED, 9, ver.c_str());
    int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_LEFTALIGN | TPM_TOPALIGN, scr.x, scr.y, 0, f->bar, nullptr);
    DestroyMenu(m);
    switch (cmd)
    {
    case 1: LaunchHost(L"--settings"); break;
    case 2: ToggleBookmark(f); break;
    case 3: LaunchHost(L"--shortcuts"); break;
    case 4: LaunchHost(L"--check-update"); break;
    case 5: LaunchHost(L"--whatsnew"); break;
    }
}

static LRESULT CALLBACK PreviewProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if (m == WM_NCHITTEST) return HTTRANSPARENT;
    return DefWindowProcW(h, m, w, l);
}

// ảnh thu nhỏ mờ của cửa sổ, đi theo chuột khi kéo tab ra ngoài (như Clover / Chrome)
static void ShowPreview(Frame* f, POINT s)
{
    HWND h = f->bar;
    if (!f->preview)
    {
        RECT wr; GetWindowRect(f->hwnd, &wr);
        RECT cr; GetClientRect(f->hwnd, &cr); MapWindowPoints(f->hwnd, nullptr, (POINT*)&cr, 2); OffsetRect(&cr, -wr.left, -wr.top);
        int W = wr.right - wr.left, H = wr.bottom - wr.top, CW = cr.right - cr.left, CH = cr.bottom - cr.top;
        if (W < 50 || H < 50 || CW < 50 || CH < 50) return;
        HDC sdc = GetDC(nullptr);
        HDC full = CreateCompatibleDC(sdc); HBITMAP fb = CreateCompatibleBitmap(sdc, W, H); HGDIOBJ of = SelectObject(full, fb);
        if (!PrintWindow(f->hwnd, full, PW_RENDERFULLCONTENT)) PrintWindow(f->hwnd, full, 0);
        int pw = Scale(h, 300), ph = min(Scale(h, 230), max(Scale(h, 80), MulDiv(pw, CH, CW)));
        int bd = Scale(h, 2), hd = Scale(h, 30), cw = pw + bd * 2, ch = ph + hd + bd * 2;
        BITMAPINFO bi{}; bi.bmiHeader.biSize = sizeof(bi.bmiHeader); bi.bmiHeader.biWidth = cw; bi.bmiHeader.biHeight = -ch; bi.bmiHeader.biPlanes = 1; bi.bmiHeader.biBitCount = 32;
        void* bits = nullptr;
        HBITMAP mb = CreateDIBSection(sdc, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
        HDC mdc = CreateCompatibleDC(sdc); HGDIOBJ om = SelectObject(mdc, mb);
        Palette p = Colors(true);
        RECT all = { 0, 0, cw, ch }; HBRUSH rb = CreateSolidBrush(RGB(0xE5, 0x38, 0x3B)); FillRect(mdc, &all, rb); DeleteObject(rb);
        RECT hr = { bd, bd, cw - bd, bd + hd }; HBRUSH hb = CreateSolidBrush(p.tabOn); FillRect(mdc, &hr, hb); DeleteObject(hb);
        if (f->dragIdx >= 0 && f->dragIdx < (int)f->tabs.size())
        {
            Tab& t = f->tabs[f->dragIdx];
            int is = Scale(h, 16);
            DrawIconEx(mdc, bd + Scale(h, 10), bd + (hd - is) / 2, t.icon ? t.icon : FolderIcon(), is, is, 0, nullptr, DI_NORMAL);
            HFONT font = UiFont(h, 12, FW_SEMIBOLD); HGDIOBJ ofo = SelectObject(mdc, font);
            SetBkMode(mdc, TRANSPARENT); SetTextColor(mdc, p.text);
            RECT tr = { bd + Scale(h, 34), bd, cw - bd - Scale(h, 8), bd + hd };
            DrawTextW(mdc, t.title.c_str(), -1, &tr, DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX);
            SelectObject(mdc, ofo); DeleteObject(font);
        }
        SetStretchBltMode(mdc, HALFTONE); SetBrushOrgEx(mdc, 0, 0, nullptr);
        StretchBlt(mdc, bd, bd + hd, pw, ph, full, cr.left, cr.top, CW, min(CH, MulDiv(ph, CW, pw)), SRCCOPY);
        f->preview = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, PREVIEW_CLASS, L"", WS_POPUP, 0, 0, cw, ch, nullptr, nullptr, g_inst, nullptr);
        f->previewOff = { Scale(h, 12) + min(f->dragX, Scale(h, 120)), Scale(h, 15) };
        if (f->preview)
        {
            POINT zero = { 0, 0 }, pos = { s.x - f->previewOff.x, s.y - f->previewOff.y }; SIZE sz = { cw, ch };
            BLENDFUNCTION bf = { AC_SRC_OVER, 0, 215, 0 };
            UpdateLayeredWindow(f->preview, sdc, &pos, &sz, mdc, &zero, 0, &bf, ULW_ALPHA);
        }
        SelectObject(mdc, om); DeleteObject(mb); DeleteDC(mdc);
        SelectObject(full, of); DeleteObject(fb); DeleteDC(full);
        ReleaseDC(nullptr, sdc);
        if (!f->preview) return;
    }
    SetWindowPos(f->preview, HWND_TOPMOST, s.x - f->previewOff.x, s.y - f->previewOff.y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
}
static void HidePreview(Frame* f) { if (f->preview && IsWindowVisible(f->preview)) ShowWindow(f->preview, SW_HIDE); }
static void KillPreview(Frame* f) { if (f->preview) { DestroyWindow(f->preview); f->preview = nullptr; } }

// báo cho cửa sổ đích biết tab đang rê qua hàng tab của nó (x = -1: đã rời đi) → nó chen tab "ma" vào
static void SendHint(Frame* f, HWND target, int x)
{
    if (!target) return;
    std::wstring title = f->dragIdx >= 0 && f->dragIdx < (int)f->tabs.size() ? f->tabs[f->dragIdx].title : L"";
    std::vector<BYTE> buf(4 + (title.size() + 1) * sizeof(wchar_t));
    memcpy(&buf[0], &x, 4); memcpy(&buf[4], title.c_str(), (title.size() + 1) * sizeof(wchar_t));
    COPYDATASTRUCT cd = { COPY_HINT, (DWORD)buf.size(), buf.data() };
    DWORD_PTR res = 0;
    SendMessageTimeoutW(target, WM_COPYDATA, (WPARAM)f->hwnd, (LPARAM)&cd, SMTO_ABORTIFHUNG, 150, &res);
}

// góc trên trái của cửa sổ sao cho tab nằm ngay dưới chuột như lúc đang cầm
static POINT TornTopLeft(Frame* f, POINT s)
{
    RECT wr, br; GetWindowRect(f->hwnd, &wr); GetWindowRect(f->bar, &br);
    int offX = br.left - wr.left, offY = br.top - wr.top;
    if (IsZoomed(f->hwnd)) offY = max(0, offY - Scale(f->hwnd, 7));
    POINT tl = { s.x - offX - Scale(f->hwnd, 44) - min(f->dragX, Scale(f->hwnd, 180)), s.y - offY - f->dragStart.y };
    MONITORINFO mi = { sizeof(mi) };
    if (GetMonitorInfoW(MonitorFromPoint(s, MONITOR_DEFAULTTONEAREST), &mi)) tl.y = max(tl.y, (LONG)mi.rcWork.top);
    return tl;
}

static void MoveFrameTo(HWND frame, POINT tl)
{
    if (IsZoomed(frame)) ShowWindow(frame, SW_RESTORE);
    SetWindowPos(frame, nullptr, tl.x, tl.y, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
    SetForegroundWindow(frame);
}

static void EndDrag(Frame* f)
{
    if (f->hintTarget) { SendHint(f, f->hintTarget, -1); f->hintTarget = nullptr; }
    KillPreview(f);
    f->dragging = false; f->torn = false; f->dragIdx = -1; f->dragDx = 0;
    if (GetCapture() == f->bar) ReleaseCapture();
    SetCursor(LoadCursor(nullptr, IDC_ARROW));
    Repaint(f);
}

static LRESULT CALLBACK BarProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    Frame* f = State(GetParent(h));
    switch (m)
    {
    case WM_PAINT:
    {
        PAINTSTRUCT ps; HDC real = BeginPaint(h, &ps);
        RECT rc; GetClientRect(h, &rc);
        HDC dc = nullptr;
        // vùng tiêu đề là "kính" của Windows: vẽ qua bộ đệm có kênh alpha
        HPAINTBUFFER pb = BeginBufferedPaint(real, &rc, BPBF_TOPDOWNDIB, nullptr, &dc);
        if (!pb) dc = real;
        if (f) Paint(f, h, dc, rc);
        if (pb) { BufferedPaintSetAlpha(pb, nullptr, 255); EndBufferedPaint(pb, TRUE); }
        EndPaint(h, &ps);
        return 0;
    }
    case WM_ERASEBKGND: return 1;
    case WM_NCHITTEST:
    {
        if (!f) return HTTRANSPARENT;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) }; ScreenToClient(h, &p);
        if (f->dragging) return HTCLIENT;
        int idx; Hit hit = HitTest(f, p, &idx);
        static int nlog = 0;
        if (nlog < 15 && hit != H_EMPTY) { nlog++; Log(L"bar hittest (%d,%d) hit=%d", p.x, p.y, (int)hit); }
        return DragZone(f, p, hit) ? HTTRANSPARENT : HTCLIENT;   // chỗ trống → kéo / double-click cửa sổ như thanh tiêu đề
    }
    case WM_MOUSEMOVE:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        if (!f->tracking) { TRACKMOUSEEVENT t = { sizeof(t), TME_LEAVE, h, 0 }; TrackMouseEvent(&t); f->tracking = true; }
        if (f->press != H_NONE && (f->press == H_TAB || f->press == H_MARK) && (w & MK_LBUTTON))
        {
            if (!f->dragging && (abs(p.x - f->dragStart.x) > Scale(h, 5) || abs(p.y - f->dragStart.y) > Scale(h, 5)))
            {
                f->dragging = true; f->dragMark = f->press == H_MARK; f->dragIdx = f->pressIdx; f->torn = false;
                RECT r = f->dragMark ? f->markRc[f->dragIdx] : f->tabRc[f->dragIdx];
                f->dragX = f->dragStart.x - r.left;
            }
            if (f->dragging)
            {
                RECT rc; GetClientRect(h, &rc);
                int tearLimit = TabH(f->hwnd) + Scale(h, 40);
                if (!f->dragMark && (p.y > tearLimit || p.y < -Scale(h, 30) || p.x < -Scale(h, 30) || p.x > rc.right + Scale(h, 30)))
                {
                    // tab bị kéo ra khỏi thanh: ảnh thu nhỏ đi theo chuột; rê qua hàng tab cửa sổ khác thì chen tab "ma" vào đó
                    bool first = !f->torn;
                    f->torn = true;
                    SetCursor(LoadCursor(nullptr, IDC_ARROW));
                    POINT s = p; ClientToScreen(h, &s);
                    HWND target = FrameStripAt(s, f->hwnd);
                    if (target != f->hintTarget) { if (f->hintTarget) SendHint(f, f->hintTarget, -1); f->hintTarget = target; }
                    if (target) { HidePreview(f); SendHint(f, target, s.x); }
                    else ShowPreview(f, s);
                    if (first) Repaint(f);
                    return 0;
                }
                else
                {
                    if (f->torn)
                    {
                        f->torn = false; HidePreview(f);
                        if (f->hintTarget) { SendHint(f, f->hintTarget, -1); f->hintTarget = nullptr; }
                        RECT rc0; GetClientRect(h, &rc0); Layout(f, h, rc0);   // tab quay về hàng: chừa lại chỗ cho nó
                    }
                    std::vector<RECT>& rs = f->dragMark ? f->markRc : f->tabRc;
                    int i = f->dragIdx;
                    int left = p.x - f->dragX;
                    f->dragDx = left - rs[i].left;
                    int mid = left + (rs[i].right - rs[i].left) / 2;
                    // đổi chỗ khi qua giữa tab bên cạnh
                    if (i > 0 && mid < (rs[i - 1].left + rs[i - 1].right) / 2) { if (f->dragMark) { std::lock_guard<std::mutex> lk(g_mx); std::swap(g_bookmarks[i], g_bookmarks[i - 1]); } else { std::swap(f->tabs[i], f->tabs[i - 1]); if (f->active == i) f->active = i - 1; else if (f->active == i - 1) f->active = i; } f->dragIdx = i - 1; }
                    else if (i + 1 < (int)rs.size() && mid > (rs[i + 1].left + rs[i + 1].right) / 2) { if (f->dragMark) { std::lock_guard<std::mutex> lk(g_mx); std::swap(g_bookmarks[i], g_bookmarks[i + 1]); } else { std::swap(f->tabs[i], f->tabs[i + 1]); if (f->active == i) f->active = i + 1; else if (f->active == i + 1) f->active = i; } f->dragIdx = i + 1; }
                    RECT rc2; GetClientRect(h, &rc2); Layout(f, h, rc2);
                    f->dragDx = left - rs[f->dragIdx].left;
                    if (!f->dragMark) f->tabs[f->dragIdx].ax = (float)left;   // thả ra thì trượt về chỗ
                }
                Repaint(f);
                return 0;
            }
        }
        int idx; Hit hit = HitTest(f, p, &idx);
        if (hit != f->hover || idx != f->hoverIdx) { f->hover = hit; f->hoverIdx = idx; Repaint(f); }
        return 0;
    }
    case WM_MOUSELEAVE:
        if (f) { f->tracking = false; if (f->hover != H_NONE) { f->hover = H_NONE; f->hoverIdx = -1; Repaint(f); } }
        return 0;
    case WM_LBUTTONDOWN:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        int idx; Hit hit = HitTest(f, p, &idx);
        f->press = hit; f->pressIdx = idx; f->dragStart = p;
        Log(L"mouse down (%d,%d) hit=%d idx=%d", p.x, p.y, (int)hit, idx);
        SetCapture(h);
        if (hit == H_TAB) ActivateTab(f, idx);
        if (hit == H_LOGO) { f->press = H_NONE; ReleaseCapture(); ShowLogoMenu(f); }
        Repaint(f);
        return 0;
    }
    case WM_LBUTTONUP:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        int idx; Hit hit = HitTest(f, p, &idx);
        Hit pr = f->press; int pi = f->pressIdx; f->press = H_NONE;
        Log(L"mouse up (%d,%d) hit=%d idx=%d press=%d drag=%d torn=%d", p.x, p.y, (int)hit, idx, (int)pr, f->dragging, f->torn);
        if (f->dragging)
        {
            bool torn = f->torn, mark = f->dragMark; int di = f->dragIdx;
            POINT s = p; ClientToScreen(h, &s);
            HWND t2 = torn && !mark ? FrameStripAt(s, f->hwnd) : nullptr;
            if (t2 && t2 == f->hintTarget) f->hintTarget = nullptr;   // giữ tab "ma" để tab mới chen đúng chỗ đó
            POINT tl = TornTopLeft(f, s);
            EndDrag(f);
            if (mark) { std::lock_guard<std::mutex> lk(g_mx); SaveBookmarksLocked(); }
            if (mark) BroadcastReload();
            else if (torn)
            {
                if (t2) SendTabTo(f, di, t2, -2);
                else if (f->tabs.size() > 1) TearTab(f, di, tl);
                else MoveFrameTo(f->hwnd, tl);   // chỉ có 1 tab: dời cả cửa sổ tới chỗ thả
            }
            DumpState(f, L"mouse");
            return 0;
        }
        if (GetCapture() == h) ReleaseCapture();
        if (hit == pr && idx == pi)
        {
            switch (hit)
            {
            case H_TABX: RemoveTab(f, idx, true); break;
            case H_NEW: AddTab(f, nullptr, true); break;
            case H_MIN: PostMessageW(f->hwnd, WM_SYSCOMMAND, SC_MINIMIZE, 0); break;
            case H_MAX: PostMessageW(f->hwnd, WM_SYSCOMMAND, IsZoomed(f->hwnd) ? SC_RESTORE : SC_MAXIMIZE, 0); break;
            case H_CLOSE: PostMessageW(f->hwnd, WM_SYSCOMMAND, SC_CLOSE, 0); break;
            case H_MARK: OpenBookmark(f, idx, (GetKeyState(VK_CONTROL) & 0x8000) != 0); break;
            case H_MORE: { POINT s = { f->moreRc.left, f->moreRc.bottom }; ClientToScreen(h, &s); ShowMoreMenu(f, s); break; }
            default: break;
            }
            if (State(f->hwnd) == f) DumpState(f, L"mouse");
        }
        Repaint(f);
        return 0;
    }
    case WM_LBUTTONDBLCLK:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        int idx; if (HitTest(f, p, &idx) == H_EMPTY) PostMessageW(f->hwnd, WM_SYSCOMMAND, IsZoomed(f->hwnd) ? SC_RESTORE : SC_MAXIMIZE, 0);
        return 0;
    }
    case WM_MBUTTONUP:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        int idx; Hit hit = HitTest(f, p, &idx);
        if (hit == H_TAB || hit == H_TABX) RemoveTab(f, idx, true);
        else if (hit == H_MARK) OpenBookmark(f, idx, true);
        return 0;
    }
    case WM_RBUTTONUP:
    {
        if (!f) break;
        POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) }, s = p; ClientToScreen(h, &s);
        int idx; Hit hit = HitTest(f, p, &idx);
        if (hit == H_TAB || hit == H_TABX) ShowTabMenu(f, idx, s);
        else if (hit == H_MARK) ShowMarkMenu(f, idx, s);
        else if (hit == H_MARKBAR || hit == H_MORE) ShowMarkMenu(f, -1, s);
        return 0;
    }
    case WM_CAPTURECHANGED:
        if (f && f->press != H_NONE && (HWND)l != h) Log(L"capture lost to %p", (HWND)l);
        if (f && f->dragging && (HWND)l != h) EndDrag(f);
        if (f) f->press = H_NONE;
        return 0;
    case WM_TIMER:
        if (f && w == 1) { f->pulse = !f->pulse; if (RegStr(L"UpdateStatus") == L"available") Repaint(f); }
        if (f && w == 2)
        {
            // tab trượt dần tới chỗ mới
            RECT rc; GetClientRect(h, &rc); Layout(f, h, rc);
            bool moving = false;
            auto ease = [&](float& a, float t) { if (a == NO_X) return; float d = t - a; if (fabsf(d) <= 0.6f) a = t; else { a += d * 0.32f; moving = true; } };
            for (int i = 0; i < (int)f->tabs.size() && i < (int)f->tabRc.size(); i++)
                if (!(f->dragging && !f->dragMark && i == f->dragIdx)) ease(f->tabs[i].ax, (float)f->tabRc[i].left);
            if (f->dropHint >= 0) ease(f->ghostAx, (float)f->ghostRc.left);
            if (!moving) { KillTimer(h, 2); f->animating = false; }
            Repaint(f);
        }
        if (f && w == 3) { KillTimer(h, 3); if (g_tearHook) { UnhookWinEvent(g_tearHook); g_tearHook = nullptr; } }
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

// ======================================================================= ô nhập tên (đổi tên bookmark)

struct InputState { std::wstring text; bool done = false, ok = false; HWND edit = nullptr; };

static LRESULT CALLBACK InputProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    auto* st = (InputState*)GetWindowLongPtrW(h, GWLP_USERDATA);
    switch (m)
    {
    case WM_COMMAND:
        if (!st) break;
        if (LOWORD(w) == IDOK || LOWORD(w) == IDCANCEL)
        {
            st->ok = LOWORD(w) == IDOK;
            if (st->ok) { int n = GetWindowTextLengthW(st->edit); st->text.assign(n, 0); GetWindowTextW(st->edit, &st->text[0], n + 1); }
            st->done = true;
        }
        return 0;
    case WM_CLOSE: if (st) st->done = true; return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

static std::wstring InputBox(HWND owner, const wchar_t* title, const std::wstring& init)
{
    static bool reg = false;
    if (!reg)
    {
        WNDCLASSW wc{}; wc.lpfnWndProc = InputProc; wc.hInstance = g_inst; wc.lpszClassName = INPUT_CLASS;
        wc.hCursor = LoadCursor(nullptr, IDC_ARROW); wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
        RegisterClassW(&wc); reg = true;
    }
    int W = Scale(owner, 380), H = Scale(owner, 150);
    RECT or_; GetWindowRect(owner, &or_);
    HWND dlg = CreateWindowExW(WS_EX_DLGMODALFRAME, INPUT_CLASS, title, WS_POPUP | WS_CAPTION | WS_SYSMENU,
        (or_.left + or_.right - W) / 2, or_.top + Scale(owner, 120), W, H, owner, nullptr, g_inst, nullptr);
    InputState st; st.text = init;
    SetWindowLongPtrW(dlg, GWLP_USERDATA, (LONG_PTR)&st);
    HFONT font = UiFont(owner, 12);
    RECT cr; GetClientRect(dlg, &cr);
    int pad = Scale(owner, 14);
    st.edit = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", init.c_str(), WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
        pad, pad, cr.right - pad * 2, Scale(owner, 26), dlg, (HMENU)100, g_inst, nullptr);
    HWND ok = CreateWindowExW(0, L"BUTTON", L"Lưu", WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON,
        cr.right - pad - Scale(owner, 170), cr.bottom - pad - Scale(owner, 28), Scale(owner, 80), Scale(owner, 28), dlg, (HMENU)IDOK, g_inst, nullptr);
    HWND cancel = CreateWindowExW(0, L"BUTTON", L"Huỷ", WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        cr.right - pad - Scale(owner, 82), cr.bottom - pad - Scale(owner, 28), Scale(owner, 80), Scale(owner, 28), dlg, (HMENU)IDCANCEL, g_inst, nullptr);
    for (HWND c : { st.edit, ok, cancel }) SendMessageW(c, WM_SETFONT, (WPARAM)font, TRUE);
    EnableWindow(owner, FALSE);
    ShowWindow(dlg, SW_SHOW);
    SetFocus(st.edit); SendMessageW(st.edit, EM_SETSEL, 0, -1);
    MSG msg;
    while (!st.done && GetMessageW(&msg, nullptr, 0, 0))
    {
        if (!IsDialogMessageW(dlg, &msg)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    }
    EnableWindow(owner, TRUE);
    SetForegroundWindow(owner);
    DestroyWindow(dlg);
    DeleteObject(font);
    if (!st.ok) return L"";
    std::wstring t = st.text;
    while (!t.empty() && iswspace(t.back())) t.pop_back();
    while (!t.empty() && iswspace(t.front())) t.erase(t.begin());
    return t;
}

// ======================================================================= đẩy giao diện Explorer xuống dưới thanh bookmark

static LRESULT CALLBACK ChildProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    WNDPROC old = OldProc(h, K_CHILD);
    if (m == WM_WINDOWPOSCHANGING)
    {
        auto* p = (WINDOWPOS*)l;
        HWND parent = GetParent(h);
        if (State(parent))
        {
            RECT pc; GetClientRect(parent, &pc);
            if (!(p->flags & SWP_NOMOVE))
            {
                // hàng ribbon (File / Home…) nằm ngay dưới vùng tiêu đề → biết được chiều cao vùng tiêu đề
                if (!(p->flags & SWP_NOSIZE) && p->cx > 0 && p->cy > 0 && p->cy < Scale(parent, 60) && IsClass(h, L"UIRibbonCommandBarDock") && p->y < Scale(parent, 60))
                {
                    if ((int)(INT_PTR)GetPropW(parent, L"MxCapH") != p->y)
                    {
                        SetPropW(parent, L"MxCapH", (HANDLE)(INT_PTR)p->y);
                        Frame* f = State(parent);
                        if (f && f->bar) SetWindowPos(f->bar, HWND_TOP, 0, BarTop(parent), pc.right, BarH(parent), SWP_NOACTIVATE);
                    }
                }
                p->y += ChildOffset(parent);
            }
            if (!(p->flags & SWP_NOSIZE))
            {
                int y = p->y;
                if (p->flags & SWP_NOMOVE) { RECT r; GetWindowRect(h, &r); MapWindowPoints(nullptr, parent, (POINT*)&r, 2); y = r.top; }
                if (y + p->cy > pc.bottom) p->cy = pc.bottom - y > 0 ? pc.bottom - y : 0;
            }
        }
    }
    if (m == WM_NCDESTROY) { LRESULT r = CallWindowProcW(old ? old : DefWindowProcW, h, m, w, l); RemovePropW(h, K_CHILD); return r; }
    return CallWindowProcW(old ? old : DefWindowProcW, h, m, w, l);
}

static void HookChildren(HWND frame, HWND bar)
{
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT))
        if (c != bar) Hook(c, K_CHILD, ChildProc);
}

static void Relayout(HWND frame)
{
    RECT rc; GetClientRect(frame, &rc);
    SendMessageW(frame, WM_SIZE, IsZoomed(frame) ? SIZE_MAXIMIZED : SIZE_RESTORED, MAKELPARAM(rc.right, rc.bottom));
}

// ======================================================================= cửa sổ Explorer

static void Detach(HWND frame);

static void Sync(Frame* f)
{
    PIDLIST_ABSOLUTE cur = CurrentPidl(f);
    if (!cur) return;
    if (!f->synced)
    {
        f->synced = true;
        if (f->tabs.empty()) { Tab t; SetTabPidl(t, cur); f->tabs.push_back(t); f->active = 0; cur = nullptr; }
        // cửa sổ Explorer mới mở → gộp thành tab của cửa sổ đang có
        if (f->merging)
        {
            HWND target = OtherFrame(f->hwnd);
            if (target)
            {
                Log(L"merge new window into %p", target);
                SendTabTo(f, 0, target, -1);
                if (cur) ILFree(cur);
                return;
            }
            f->merging = false;
            ShowWindow(f->hwnd, SW_SHOW);
        }
        Repaint(f);
        DumpState(f, L"attached");
    }
    if (cur)
    {
        if (f->active >= 0 && f->active < (int)f->tabs.size() && !ILIsEqual(cur, f->tabs[f->active].pidl))
        {
            SetTabPidl(f->tabs[f->active], cur); Repaint(f);
        }
        else ILFree(cur);
    }
}

static LRESULT CALLBACK FrameProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    WNDPROC old = OldProc(h, K_FRAME);
    auto Def = [&](UINT mm, WPARAM ww, LPARAM ll) { return CallWindowProcW(old ? old : DefWindowProcW, h, mm, ww, ll); };
    Frame* f = State(h);
    if (f)
    {
        if (m == WM_COPYDATA && l && ((COPYDATASTRUCT*)l)->dwData == COPY_ADDTAB)
        {
            auto* cd = (COPYDATASTRUCT*)l;
            if (cd->cbData < 8 + sizeof(USHORT)) return 0;
            int flags, idx; memcpy(&flags, cd->lpData, 4); memcpy(&idx, (BYTE*)cd->lpData + 4, 4);
            UINT sz = cd->cbData - 8;
            auto pidl = (PIDLIST_ABSOLUTE)CoTaskMemAlloc(sz);
            memcpy(pidl, (BYTE*)cd->lpData + 8, sz);
            if (flags & 2) idx = f->dropHint;
            int ins = idx < 0 || idx > (int)f->tabs.size() ? (int)f->tabs.size() : idx;
            float from = f->dropHint >= 0 ? f->ghostAx : NO_X;
            f->dropHint = -1; f->ghostAx = NO_X;
            AddTab(f, pidl, (flags & 1) != 0, idx);
            if (ins < (int)f->tabs.size()) f->tabs[ins].ax = from;   // tab "ma" hoá thành tab thật ngay tại chỗ
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            SetForegroundWindow(h);
            DumpState(f, L"addtab");
            return 1;
        }
        if (m == WM_COPYDATA && l && ((COPYDATASTRUCT*)l)->dwData == COPY_HINT)
        {
            auto* cd = (COPYDATASTRUCT*)l;
            if (cd->cbData < 4 || !f->bar) return 0;
            int x; memcpy(&x, cd->lpData, 4);
            int nh = -1;
            if (x != -1)
            {
                POINT p = { x, 0 }; ScreenToClient(f->bar, &p); nh = InsertIndexAt(f, p.x);
                size_t nc = (cd->cbData - 4) / sizeof(wchar_t);
                const wchar_t* t = (const wchar_t*)((BYTE*)cd->lpData + 4);
                std::wstring title(t, nc); size_t z = title.find(L'\0'); if (z != std::wstring::npos) title.resize(z);
                f->ghostTitle = title;
            }
            if (nh != f->dropHint)
            {
                if (f->dropHint < 0) f->ghostAx = NO_X;
                f->dropHint = nh; if (nh < 0) f->ghostAx = NO_X;
                Log(L"ghost at %d", nh);
                Repaint(f);
            }
            return 1;
        }
        if (m == WM_MX_DROPHINT)
        {
            int nh = -1;
            if ((int)w != -1) { POINT p = { (int)w, 0 }; ScreenToClient(f->bar, &p); nh = InsertIndexAt(f, p.x); }
            if (nh != f->dropHint) { f->dropHint = nh; Repaint(f); }
            return 0;
        }
        if (m == WM_MX_RELOAD) { { std::lock_guard<std::mutex> lk(g_mx); LoadBookmarksLocked(true); } Repaint(f); return 0; }
        if (m == WM_MX_DETACH) { Detach(h); return 0; }
        if (m == WM_MX_CMD)
        {
            switch (w)
            {
            case 1: AddTab(f, nullptr, true); break;
            case 2: RemoveTab(f, f->active, true); break;
            case 3: if (f->tabs.size() > 1) ActivateTab(f, (f->active + 1) % (int)f->tabs.size()); break;
            case 4: ToggleBookmark(f); break;
            case 5: break;
            case 6: ActivateTab(f, (int)l); break;
            case 8: { RECT r; GetWindowRect(h, &r); TearTab(f, f->active, POINT{ r.left + Scale(h, 120), r.top + Scale(h, 80) }); break; }
            case 9: { HWND t = OtherFrame(h); if (t) SendTabTo(f, f->active, t, -1); break; }
            case 10: Detach(h); return 0;
            }
            DumpState(f, L"cmd");
            return 0;
        }
    }
    switch (m)
    {
    case WM_MX_SYNC:
        if (f) Sync(f);
        return 0;
    case WM_NCHITTEST:
    {
        // Explorer coi vùng này là thanh tiêu đề của nó → báo là "nội dung" ở chỗ logo / tab / nút,
        // để Windows giao cú bấm cho thanh MExplorer. Chỗ trống vẫn để kéo cửa sổ như cũ.
        LRESULT r = Def(m, w, l);
        if (f && f->bar && IsWindowVisible(f->bar))
        {
            POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) }; ScreenToClient(f->bar, &p);
            RECT rc; GetClientRect(f->bar, &rc);
            if (PtInRect(&rc, p))
            {
                int idx;
                if (Compact(h) && !IsZoomed(h) && p.y < Scale(h, 4) && (r == HTTOP || r == HTTOPLEFT || r == HTTOPRIGHT)) return r;   // viền trên: kéo giãn
                if (f->dragging) return HTCLIENT;
                Hit hit = HitTest(f, p, &idx);
                return DragZone(f, p, hit) ? HTCAPTION : HTCLIENT;   // chỗ trống: kéo / double-click cửa sổ như Chrome
            }
        }
        return r;
    }
    case WM_NCRBUTTONUP:
        if (f && f->bar && w == HTCAPTION)
        {
            // chuột phải vào chỗ trống hàng bookmark: vẫn mở menu bookmark thay vì menu hệ thống
            POINT s = { GET_X_LPARAM(l), GET_Y_LPARAM(l) }, p = s; ScreenToClient(f->bar, &p);
            RECT rc; GetClientRect(f->bar, &rc);
            if (PtInRect(&rc, p) && p.y >= TabH(h)) { ShowMarkMenu(f, -1, s); return 0; }
        }
        break;
    case WM_TIMER:
        if (w == 0x4D58 && f) { Sync(f); return 0; }
        break;
    case WM_SETTEXT:
    {
        LRESULT r = Def(m, w, l);
        PostMessageW(h, WM_MX_SYNC, 0, 0);   // Explorer đổi tiêu đề mỗi lần đổi thư mục
        return r;
    }
    case WM_SIZE:
    {
        LRESULT r = Def(m, w, l);
        if (f && f->bar) SetWindowPos(f->bar, HWND_TOP, 0, BarTop(h), LOWORD(l), BarH(h), SWP_NOACTIVATE);
        return r;
    }
    case WM_PAINT:
    case WM_NCPAINT:
    case WM_NCACTIVATE:
    case WM_DWMCOMPOSITIONCHANGED:
    {
        // Explorer tự vẽ tiêu đề lên vùng này → vẽ lại hàng tab ngay sau đó
        LRESULT r = Def(m, w, l);
        if (f && f->bar) RedrawWindow(f->bar, nullptr, nullptr, RDW_INVALIDATE | RDW_UPDATENOW | RDW_NOCHILDREN);
        return r;
    }
    case WM_ACTIVATE:
    {
        LRESULT r = Def(m, w, l);
        if (f && f->bar) RedrawWindow(f->bar, nullptr, nullptr, RDW_INVALIDATE | RDW_UPDATENOW | RDW_NOCHILDREN);
        return r;
    }
    case WM_SETTINGCHANGE:
    case WM_THEMECHANGED:
    {
        LRESULT r = Def(m, w, l);
        if (f) Repaint(f);
        return r;
    }
    case WM_PARENTNOTIFY:
        if (LOWORD(w) == WM_CREATE && f) HookChildren(h, f->bar);
        if (f && f->bar && (LOWORD(w) == WM_LBUTTONDOWN || LOWORD(w) == WM_MBUTTONDOWN || LOWORD(w) == WM_RBUTTONDOWN || LOWORD(w) == WM_XBUTTONDOWN))
        {
            // bấm chuột trên thanh MExplorer: không cho Explorer hiểu nhầm là bấm vào thanh tiêu đề cũ của nó
            POINT p = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
            RECT br; GetWindowRect(f->bar, &br); MapWindowPoints(nullptr, h, (POINT*)&br, 2);
            if (PtInRect(&br, p)) return 0;
        }
        break;
    case WM_NCDESTROY:
    {
        LRESULT r = Def(m, w, l);
        if (f)
        {
            for (auto& t : f->tabs) FreeTab(t);
            if (f->sb) f->sb->Release();
            delete f;
        }
        for (auto k : { K_STATE, L"MxCapH", K_FRAME, L"MxNoMerge", L"MxTearX", L"MxTearY", L"MxCompact" }) RemovePropW(h, k);
        return r;
    }
    }
    return Def(m, w, l);
}

static LRESULT CALLBACK KeyProc(int code, WPARAM w, LPARAM l);

static void Attach(HWND frame)
{
    if (State(frame)) return;
    static bool once = false;
    if (!once)
    {
        once = true;
        BufferedPaintInit();
        Gdiplus::GdiplusStartupInput in; Gdiplus::GdiplusStartup(&g_gdipToken, &in, nullptr);
        WNDCLASSW wc{}; wc.lpfnWndProc = BarProc; wc.hInstance = g_inst; wc.lpszClassName = BAR_CLASS; wc.hCursor = LoadCursor(nullptr, IDC_ARROW); wc.style = CS_DBLCLKS;
        RegisterClassW(&wc);
        WNDCLASSW pc{}; pc.lpfnWndProc = PreviewProc; pc.hInstance = g_inst; pc.lpszClassName = PREVIEW_CLASS;
        RegisterClassW(&pc);
        std::lock_guard<std::mutex> lk(g_mx); LoadBookmarksLocked(true);
    }
    if (!t_kbd) t_kbd = SetWindowsHookExW(WH_GETMESSAGE, KeyProc, nullptr, GetCurrentThreadId());

    auto* f = new Frame(); f->hwnd = frame;
    bool others = false, tearing = false;
    for (HWND o : AllFrames())
    {
        if (o == frame || !IsWindowVisible(o)) continue;
        others = true;
        DWORD until = (DWORD)(INT_PTR)GetPropW(o, L"MxNoMerge");
        if (until && GetTickCount() < until)
        {
            // cửa sổ này mở ra do tách tab từ cửa sổ o
            tearing = true;
            f->tearPos = { (int)(INT_PTR)GetPropW(o, L"MxTearX"), (int)(INT_PTR)GetPropW(o, L"MxTearY") };
            RemovePropW(o, L"MxNoMerge");
        }
    }
    f->merging = others && !tearing && RegDword(L"AutoMerge", 1) != 0;
    SetPropW(frame, K_STATE, f);
    if (RegDword(L"TabsInTitle", 1)) SetPropW(frame, L"MxCompact", (HANDLE)1);
    if (f->merging) ShowWindow(frame, SW_HIDE);   // sắp gộp vào cửa sổ khác → giấu đi cho khỏi nháy

    // chiều cao vùng tiêu đề lấy từ hàng ribbon đang hiện
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT))
    {
        RECT r; GetWindowRect(c, &r); MapWindowPoints(nullptr, frame, (POINT*)&r, 2);
        if (IsClass(c, L"UIRibbonCommandBarDock") && IsWindowVisible(c) && r.bottom > r.top && r.right > r.left) { SetPropW(frame, L"MxCapH", (HANDLE)(INT_PTR)r.top); break; }
    }
    RECT rc; GetClientRect(frame, &rc);
    f->bar = CreateWindowExW(WS_EX_NOPARENTNOTIFY, BAR_CLASS, L"", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS, 0, BarTop(frame), rc.right, BarH(frame), frame, nullptr, g_inst, nullptr);
    Hook(frame, K_FRAME, FrameProc);
    SetWindowLongPtrW(frame, GWL_STYLE, GetWindowLongPtrW(frame, GWL_STYLE) | WS_CLIPCHILDREN);   // Explorer không vẽ đè lên thanh
    HookChildren(frame, f->bar);
    Relayout(frame);
    SetWindowPos(f->bar, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    if (f->tearPos.x != -1)
    {
        // cửa sổ vừa tách ra từ 1 tab → đặt ngay vào chỗ thả chuột (nếu chưa được đặt sẵn)
        RECT wr; GetWindowRect(frame, &wr);
        if (IsZoomed(frame) || abs(wr.left - f->tearPos.x) > 2 || abs(wr.top - f->tearPos.y) > 2)
        {
            if (IsZoomed(frame)) ShowWindow(frame, SW_RESTORE);
            SetWindowPos(frame, nullptr, f->tearPos.x, f->tearPos.y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        f->tearPos = { -1, -1 };
    }
    SetTimer(frame, 0x4D58, 1000, nullptr);
    SetTimer(f->bar, 1, 650, nullptr);
    PostMessageW(frame, WM_MX_SYNC, 0, 0);
    Log(L"attach %p merging=%d", frame, f->merging);
}

static void Detach(HWND frame)
{
    Frame* f = State(frame);
    if (!f) return;
    KillTimer(frame, 0x4D58);
    for (HWND c = GetWindow(frame, GW_CHILD); c; c = GetWindow(c, GW_HWNDNEXT)) if (c != f->bar) Unhook(c, K_CHILD, ChildProc);
    if (f->bar) DestroyWindow(f->bar);
    Unhook(frame, K_FRAME, FrameProc);
    for (auto& t : f->tabs) FreeTab(t);
    if (f->sb) f->sb->Release();
    delete f;
    for (auto k : { K_STATE, L"MxCapH", L"MxNoMerge", L"MxTearX", L"MxTearY", L"MxCompact" }) RemovePropW(frame, k);
    Relayout(frame);
    RedrawWindow(frame, nullptr, nullptr, RDW_INVALIDATE | RDW_FRAME | RDW_ALLCHILDREN);
    Log(L"detach %p", frame);
}

// ======================================================================= phím tắt (chỉ trong cửa sổ Explorer có MExplorer)

static LRESULT CALLBACK KeyProc(int code, WPARAM w, LPARAM l)
{
    if (code == HC_ACTION && w == PM_REMOVE)
    {
        MSG* msg = (MSG*)l;
        if (msg->message == WM_KEYDOWN && (GetKeyState(VK_CONTROL) & 0x8000) && !(GetKeyState(VK_MENU) & 0x8000))
        {
            HWND root = msg->hwnd ? GetAncestor(msg->hwnd, GA_ROOT) : nullptr;
            Frame* f = root ? State(root) : nullptr;
            if (f)
            {
                bool shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0, handled = true;
                switch (msg->wParam)
                {
                case 'T': AddTab(f, nullptr, true); break;
                case 'W': RemoveTab(f, f->active, true); break;
                case 'D': if (!shift) ToggleBookmark(f); else handled = false; break;
                case VK_TAB:
                    if (f->tabs.size() > 1) ActivateTab(f, (f->active + (shift ? (int)f->tabs.size() - 1 : 1)) % (int)f->tabs.size());
                    break;
                default:
                    if (msg->wParam >= '1' && msg->wParam <= '9' && !shift)
                    {
                        int i = msg->wParam == '9' ? (int)f->tabs.size() - 1 : (int)(msg->wParam - '1');
                        ActivateTab(f, i);
                    }
                    else handled = false;
                }
                if (handled) msg->message = WM_NULL;
            }
        }
    }
    return CallNextHookEx(t_kbd, code, w, l);
}

// ======================================================================= điểm vào: App gọi SetWindowsHookEx với hàm này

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
        HMODULE self;   // giữ DLL ở lại trong Explorer kể cả khi app gỡ hook
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&MxGetMsgProc, &self);
        EnumThreadWindows(GetCurrentThreadId(), FindFrames, 0);
    }
    else if (code == HC_ACTION)
    {
        MSG* msg = (MSG*)l;
        // cửa sổ Explorer mới trên cùng luồng
        if (msg->message == WM_NULL && msg->hwnd && IsClass(msg->hwnd, L"CabinetWClass") && !State(msg->hwnd)) Attach(msg->hwnd);
    }
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_inst = h;
        DisableThreadLibraryCalls(h);
        WM_MX_CMD = RegisterWindowMessageW(L"MExplorer.Cmd");
        WM_MX_DROPHINT = RegisterWindowMessageW(L"MExplorer.DropHint");
        WM_MX_RELOAD = RegisterWindowMessageW(L"MExplorer.Reload");
        WM_MX_DETACH = RegisterWindowMessageW(L"MExplorer.Detach");
    }
    return TRUE;
}
