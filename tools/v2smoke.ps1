# Tự kiểm tra MExplorer 2 trên Explorer thật (chạy trên máy build Windows Server 2022 ≈ Windows 10).
param([string]$Exe, [string]$Dir)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string cls, string title);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint f, UIntPtr e);
  [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; }
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(PT p);
  [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
  public static string ClassAt(int x, int y) { var p = new PT { X = x, Y = y }; var h = WindowFromPoint(p); var sb = new StringBuilder(64); GetClassName(h, sb, 64); return sb.ToString(); }
  public static bool MenuOpen() { bool f = false; EnumWindows((h, l) => { var sb = new StringBuilder(64); GetClassName(h, sb, 64); if (sb.ToString() == "#32768" && IsWindowVisible(h)) f = true; return true; }, IntPtr.Zero); return f; }
  public static bool ClassVisible(string cls) { bool f = false; EnumWindows((h, l) => { var sb = new StringBuilder(64); GetClassName(h, sb, 64); if (sb.ToString() == cls && IsWindowVisible(h)) f = true; return true; }, IntPtr.Zero); return f; }
  public static List<IntPtr> Frames() {
    var list = new List<IntPtr>();
    EnumWindows((h, l) => { var sb = new StringBuilder(64); GetClassName(h, sb, 64); if (sb.ToString() == "CabinetWClass" && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
    return list;
  }
}
"@
$CMD = [W]::RegisterWindowMessage('MExplorer.Cmd')
$hookLog = Join-Path $env:APPDATA 'MExplorer\hook.log'
$script:fail = @()

function Shot([IntPtr]$h, [string]$label, [switch]$NoFocus) {
  if (-not ([W]::Frames() -contains $h)) { Write-Host "(skip screenshot ${label} - window closed)"; return }
  if (-not $NoFocus) {
    [W]::ShowWindow($h, 9) | Out-Null
    [W]::SetWindowPos($h, [IntPtr](-1), 0, 0, 0, 0, 0x3) | Out-Null
    [W]::SetForegroundWindow($h) | Out-Null
    Start-Sleep -Milliseconds 900
  }
  $r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
  $w = $r.R - $r.L; $hh = [Math]::Min(330, $r.B - $r.T)
  $bmp = New-Object System.Drawing.Bitmap $w, $hh
  $g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size); $g.Dispose()
  $sw = 900; $sh = [int]($hh * $sw / $w)
  $small = New-Object System.Drawing.Bitmap $bmp, $sw, $sh
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
  $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
  $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 60L
  $ms = New-Object System.IO.MemoryStream; $small.Save($ms, $codec, $ep)
  Write-Host "-----IMG $label BEGIN-----"
  Write-Host ([Convert]::ToBase64String($ms.ToArray()))
  Write-Host "-----IMG $label END-----"
  if (-not $NoFocus) { [W]::SetWindowPos($h, [IntPtr](-2), 0, 0, 0, 0, 0x3) | Out-Null }
}
function Cmd([IntPtr]$h, [int]$c, [int]$arg = 0) { [W]::PostMessage($h, $CMD, [IntPtr]$c, [IntPtr]$arg) | Out-Null; Start-Sleep -Milliseconds 1800 }
function LastState() { if (Test-Path $hookLog) { (Get-Content $hookLog | Select-String 'STATE' | Select-Object -Last 1).Line } else { '' } }
function Tabs([string]$line) { if ($line -match 'tabs=\[(.*)\]') { if ($Matches[1] -eq '') { 0 } else { ($Matches[1] -split ' \| ').Count } } else { -1 } }
function Check([bool]$ok, [string]$what) { if ($ok) { Write-Host "OK   $what" } else { Write-Host "FAIL $what"; $script:fail += $what } }

# 1. chạy app nền (gắn add-on vào Explorer)
New-Item -ItemType Directory -Force $Dir | Out-Null
$hostProc = Start-Process -FilePath $Exe -ArgumentList '--background', '--smoke', "`"$Dir`"" -PassThru
for ($i = 0; $i -lt 40 -and -not ((Test-Path "$Dir\log.txt") -and (Select-String -Path "$Dir\log.txt" -Pattern 'HOST READY' -Quiet)); $i++) { Start-Sleep -Milliseconds 500 }
Get-Content "$Dir\log.txt" -ErrorAction SilentlyContinue

# 2. mở Explorer
Start-Process explorer.exe -ArgumentList 'C:\Windows'
$h = [IntPtr]::Zero
for ($i = 0; $i -lt 30 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 500; $f = [W]::Frames(); if ($f.Count) { $h = $f[0] } }
if ($h -eq [IntPtr]::Zero) { throw 'no explorer window' }
[W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null
Start-Sleep -Seconds 3
$s = LastState; Write-Host $s
Check ((Tabs $s) -eq 1) 'gắn thanh tab vào cửa sổ Explorer (1 tab)'

# 3. tab mới + quay lại tab đầu
Cmd $h 1; $s = LastState; Write-Host $s; Check ((Tabs $s) -eq 2) 'Ctrl+T: tab mới'
Cmd $h 6 0; $s = LastState; Write-Host $s; Check ($s -match 'tabs=\[Windows\*') 'bấm tab 1: quay về thư mục Windows'

# 4. mở cửa sổ Explorer thứ 2 → tự gộp thành tab
Start-Process explorer.exe -ArgumentList 'C:\Users'
Start-Sleep -Seconds 5
$frames = [W]::Frames(); $s = LastState; Write-Host "frames=$($frames.Count) $s"
Check ($frames.Count -eq 1) 'cửa sổ Explorer mới tự gộp (chỉ còn 1 cửa sổ)'
Check ((Tabs $s) -eq 3 -and $s -match 'Users\*') 'cửa sổ mới thành tab thứ 3 và đang được chọn'

# 5. bookmark
Cmd $h 4; $s = LastState; Write-Host $s
$bm = Join-Path $env:APPDATA 'MExplorer\bookmarks.txt'
Check ((Test-Path $bm) -and ((Get-Content $bm -Raw) -match 'Users')) 'Ctrl+D: thêm bookmark vào file'
Shot $h 'tabs'

# 6. tách tab ra cửa sổ mới rồi gộp lại
Cmd $h 8; Start-Sleep -Seconds 3
$frames = [W]::Frames(); Write-Host "after tear frames=$($frames.Count)"; Write-Host (LastState)
Check ($frames.Count -eq 2) 'tách tab ra cửa sổ riêng'
$other = $frames | Where-Object { $_ -ne $h } | Select-Object -First 1
if ($other) { Shot $other 'torn'; Cmd $other 9; Start-Sleep -Seconds 2 }
$frames = [W]::Frames()
$s = (Get-Content $hookLog | Select-String 'STATE addtab' | Select-Object -Last 1).Line
Write-Host "after merge frames=$($frames.Count) $s"
Check ($frames.Count -eq 1 -and (Tabs $s) -eq 3) 'gộp tab trở lại cửa sổ chính'

# 7. đóng tab
Cmd $h 2; $s = LastState; Write-Host $s; Check ((Tabs $s) -eq 2) 'Ctrl+W: đóng tab'
[W]::ShowWindow($h, 3) | Out-Null; Start-Sleep -Seconds 2
Shot $h 'maximized'

# 8. bấm chuột THẬT trên hàng tab (nút +, nút x, kéo đổi chỗ, tách tab, logo)
[W]::ShowWindow($h, 9) | Out-Null
[W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null
[W]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Seconds 1
$bar = [W]::FindWindowEx($h, [IntPtr]::Zero, 'MExplorerBar', $null)
$br = New-Object W+RECT; [W]::GetWindowRect($bar, [ref]$br) | Out-Null
Write-Host "bar=($($br.L),$($br.T) $($br.R - $br.L)x$($br.B - $br.T)) under logo: $([W]::ClassAt($br.L + 22, $br.T + 18)) under tab: $([W]::ClassAt($br.L + 150, $br.T + 18)) under bookmark row: $([W]::ClassAt($br.L + 150, $br.T + 45))"
function Click([int]$x, [int]$y) { [W]::SetCursorPos($br.L + $x, $br.T + $y) | Out-Null; Start-Sleep -Milliseconds 150; [W]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80; [W]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 900 }
function Drag([int]$x0, [int]$y0, [int]$x1, [int]$y1) {
  [W]::SetCursorPos($br.L + $x0, $br.T + $y0) | Out-Null; Start-Sleep -Milliseconds 150
  [W]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
  for ($k = 1; $k -le 20; $k++) { [W]::SetCursorPos($br.L + $x0 + ($x1 - $x0) * $k / 20, $br.T + $y0 + ($y1 - $y0) * $k / 20) | Out-Null; Start-Sleep -Milliseconds 25 }
  Start-Sleep -Milliseconds 150; [W]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 1500
}
$before = Tabs (LastState)
Click 494 18
$s = LastState; Write-Host "click +: $s"; Check ((Tabs $s) -eq $before + 1) 'chuột: bấm nút + mở tab mới'
$t0 = (Get-Content $hookLog | Select-String 'STATE').Count
Click 667 18
$s = LastState; Write-Host "click x: $s"; Check ((Get-Content $hookLog | Select-String 'STATE').Count -gt $t0 -and (Tabs $s) -eq $before) 'chuột: bấm nút x đóng tab'
function FirstTab([string]$line) { if ($line -match 'tabs=\[(.*)\]') { (($Matches[1] -split ' \| ')[0]).TrimEnd('*') } else { '' } }
$first = FirstTab (LastState)
Drag 100 18 400 18
$s = LastState; Write-Host "drag: first before=$first after=$(FirstTab $s) $s"; Check ((FirstTab $s) -ne $first -and $first -ne '') 'chuột: kéo tab đổi chỗ'
# kéo tab ra ngoài: giữa chừng phải có ảnh thu nhỏ đi theo chuột, thả ra thì cửa sổ mới hiện ngay chỗ thả
function DragHold([int]$x0, [int]$y0, [int]$x1, [int]$y1, [scriptblock]$mid) {
  [W]::SetCursorPos($x0, $y0) | Out-Null; Start-Sleep -Milliseconds 150
  [W]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100
  for ($k = 1; $k -le 30; $k++) { [W]::SetCursorPos($x0 + ($x1 - $x0) * $k / 30, $y0 + ($y1 - $y0) * $k / 30) | Out-Null; Start-Sleep -Milliseconds 25 }
  Start-Sleep -Milliseconds 300
  & $mid
  [W]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 1500
}
$dropX = $br.L + 300; $dropY = $br.T + 320
DragHold ($br.L + 120) ($br.T + 18) $dropX $dropY { $script:pv = [W]::ClassVisible('MExplorerPreview') }
Write-Host "preview visible while dragging out=$script:pv"
Check $script:pv 'chuột: kéo tab ra ngoài có ảnh thu nhỏ đi theo'
Start-Sleep -Seconds 2
$frames = [W]::Frames(); Write-Host "after mouse tear frames=$($frames.Count) $(LastState)"
Check ($frames.Count -eq 2) 'chuột: kéo tab ra ngoài thành cửa sổ riêng'
Check (-not [W]::ClassVisible('MExplorerPreview')) 'ảnh thu nhỏ biến mất sau khi thả'
$torn = $frames | Where-Object { $_ -ne $h } | Select-Object -First 1
if ($torn) {
  $tr = New-Object W+RECT; [W]::GetWindowRect($torn, [ref]$tr) | Out-Null
  Write-Host "torn window at ($($tr.L),$($tr.T)) drop=($dropX,$dropY)"
  Check ($tr.L -le $dropX -and $tr.L -gt $dropX - 320 -and $tr.T -le $dropY -and $tr.T -gt $dropY - 80) 'cửa sổ tách ra hiện đúng chỗ thả chuột'
}
[W]::SetForegroundWindow($h) | Out-Null; Start-Sleep -Milliseconds 500
Click 22 18
$menu = [W]::MenuOpen(); Write-Host "logo menu open=$menu"
Check $menu 'chuột: bấm logo mở menu'
[W]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero); [W]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
Shot $h 'mouse'

# 9. kiểu gọn: 3 nút cửa sổ tự vẽ + kéo cửa sổ bằng chỗ trống trên hàng tab
Start-Sleep -Milliseconds 500
function RefreshBar() { $script:br = New-Object W+RECT; [W]::GetWindowRect($bar, [ref]$script:br) | Out-Null }
RefreshBar
$bw = $br.R - $br.L
Write-Host "bar top=$($br.T) (window top 40 → kiểu gọn nếu bằng nhau) width=$bw"
Check ($br.T -le 45) 'kiểu gọn: hàng tab nằm ngay chỗ thanh tiêu đề'
Click ($bw - 69) 15
Start-Sleep -Milliseconds 800
$zoomed = [W]::IsZoomed($h); Write-Host "after max click zoomed=$zoomed"
Check $zoomed 'chuột: nút phóng to'
RefreshBar; $bw = $br.R - $br.L
Click ($bw - 69) 12
Start-Sleep -Milliseconds 800
Check (-not [W]::IsZoomed($h)) 'chuột: nút thu về'
[W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null; Start-Sleep -Milliseconds 500
RefreshBar; $bw = $br.R - $br.L
$r0 = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r0) | Out-Null
Drag ($bw - 220) 14 ($bw - 120) 74
$r1 = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r1) | Out-Null
Write-Host "window moved from ($($r0.L),$($r0.T)) to ($($r1.L),$($r1.T))"
Check (($r1.L - $r0.L) -gt 50 -and ($r1.T - $r0.T) -gt 30) 'chuột: kéo chỗ trống trên hàng tab để di chuyển cửa sổ'
function MoveTest([int]$x, [int]$y, [string]$what) {
  [W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null; [W]::SetForegroundWindow($h) | Out-Null; Start-Sleep -Milliseconds 600
  RefreshBar
  $a = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$a) | Out-Null
  Drag $x $y ($x + 100) ($y + 60)
  $b = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$b) | Out-Null
  Write-Host "$what : ($($a.L),$($a.T)) -> ($($b.L),$($b.T))"
  Check (($b.L - $a.L) -gt 50 -and ($b.T - $a.T) -gt 30) $what
}
RefreshBar; $bw = $br.R - $br.L; $bh = $br.B - $br.T
MoveTest ($bw - 160) ($bh - 10) 'chuột: kéo chỗ trống hàng bookmark để di chuyển cửa sổ'
MoveTest 150 6 'chuột: kéo dải mỏng phía trên tab để di chuyển cửa sổ'
[W]::SetWindowPos($h, [IntPtr]::Zero, 40, 40, 1100, 700, 0x4) | Out-Null; Start-Sleep -Milliseconds 500
RefreshBar

# 10. kéo tab của cửa sổ kia thả vào hàng tab cửa sổ chính → gộp (có tab "ma" chen vào lúc rê)
if ($torn) {
  [W]::SetWindowPos($torn, [IntPtr]::Zero, 650, 420, 800, 500, 0x4) | Out-Null
  [W]::SetForegroundWindow($torn) | Out-Null; Start-Sleep -Milliseconds 800
  $tbar = [W]::FindWindowEx($torn, [IntPtr]::Zero, 'MExplorerBar', $null)
  $tb = New-Object W+RECT; [W]::GetWindowRect($tbar, [ref]$tb) | Out-Null
  RefreshBar
  $g0 = (Get-Content $hookLog | Select-String 'ghost at').Count
  DragHold ($tb.L + 100) ($tb.T + 16) ($br.L + 200) ($br.T + 16) { Start-Sleep -Milliseconds 200; Shot $h 'ghost-tab' -NoFocus }
  Start-Sleep -Seconds 1
  $frames = [W]::Frames()
  $s = (Get-Content $hookLog | Select-String 'STATE addtab' | Select-Object -Last 1).Line
  $g1 = (Get-Content $hookLog | Select-String 'ghost at').Count
  Write-Host "after mouse merge frames=$($frames.Count) ghosts=$($g1 - $g0) $s"
  Check ($g1 -gt $g0) 'chuột: rê tab qua hàng tab cửa sổ khác hiện tab "ma"'
  Check ($frames.Count -eq 1) 'chuột: thả tab vào hàng tab cửa sổ khác để gộp'
}

Write-Host '----- hook.log -----'
if (Test-Path $hookLog) { Get-Content $hookLog | Select-Object -Last 90 }
Write-Host '----- host log -----'
Get-Content "$Dir\log.txt" -ErrorAction SilentlyContinue | Select-Object -Last 20
Stop-Process -Id $hostProc.Id -Force -ErrorAction SilentlyContinue
if ($script:fail.Count) { Write-Host "V2 SMOKE FAILED: $($script:fail -join '; ')"; exit 1 }
Write-Host 'V2 SMOKE OK'
