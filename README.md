# M Explorer

Thanh tab và thanh bookmark kiểu Clover cho Explorer gốc của Windows 10.

- Tab nằm ngay chỗ thanh tiêu đề, Explorer mới mở tự gộp thành tab.
- Thanh bookmark ngay dưới, Ctrl + D để ghim thư mục đang mở.
- Tải bản cài mới nhất ở mục **Releases** (file `MExplorer-win-Setup.exe`). App tự cập nhật.

Cấu trúc:
- `src/MExplorerHook` — add-on C++ chạy bên trong cửa sổ Explorer.
- `src/MExplorer` — app nền (gắn add-on, Cài đặt, tự cập nhật).

Created by Mondiro
