# Hướng Dẫn Sử Dụng Pinyin VG (v1.1.0)

**Pinyin VG** là bộ gõ tiếng Trung **100% offline** (hỗ trợ cả **Windows** và **Linux**), tích hợp đầy đủ: gõ Pinyin thông minh (Giản thể & Phồn thể), dịch nhanh 2 chiều **Hoa ↔ Việt**, kho đoạn văn bản mẫu (**Snippets**), nhận dạng **viết tay**, nhập liệu **giọng nói (Whisper offline)**, **thống kê hiệu suất gõ phím**, 10 bộ giao diện (**Skin**) và hỗ trợ 3 ngôn ngữ hiển thị (**Tiếng Việt / English / 简体中文**).

---

## 1. Cài đặt & Khởi chạy

### Trên Windows (x64)
1. Tải file `PinyinVG-v1.1.0-win-x64.zip` và giải nén vào thư mục bất kỳ (ví dụ: `C:\Tools\PinyinVG`).
2. Chạy file **`PinyinIme.App.exe`** (không cần cài thêm .NET).
3. Biểu tượng **Pinyin VG** sẽ xuất hiện ở khay hệ thống (góc dưới bên phải màn hình).
4. *(Tùy chọn)* Mở **Cài đặt** → bật **Khởi động cùng Windows** để tự chạy mỗi khi mở máy.

### Trên Linux (Ubuntu / Debian amd64)
1. Mở Terminal và cài gói `.deb`:
   ```bash
   sudo apt install ./pinyin-vg_1.1.0_amd64.deb
   ```
2. Khởi động lại IBus và thêm bộ gõ **Pinyin VG**:
   ```bash
   ibus restart
   ```
   Vào **Settings → Keyboard → Input Sources → Add (+) → Chinese → Pinyin VG**.
3. Mở giao diện Cài đặt từ menu ứng dụng (**Pinyin VG Settings**) hoặc chạy lệnh `pinyin-vg --settings`.

---

## 2. Bảng Phím Tắt Nhanh

| Phím tắt | Chức năng | Nền tảng |
| :--- | :--- | :--- |
| **`Shift`** *(nhấn thả)* | Chuyển nhanh chế độ gõ **Trung ↔ Anh** | Windows & Linux |
| **`1` – `9`** | Chọn ứng viên chữ Hán theo số thứ tự | Windows & Linux |
| **`Space`** / **`Enter`** | Chọn ứng viên đầu tiên / Giữ nguyên chữ Latin | Windows & Linux |
| **`-`** / **`=`** hoặc **`PageUp`** / **`PageDown`** | Lật trang danh sách ứng viên | Windows & Linux |
| **`Ctrl + Shift + T`** | **Dịch nhanh 2 chiều Hoa ↔ Việt** (bôi đen chữ bất kỳ rồi nhấn) | Windows & Linux |
| **Giữ `Alt` + di chuột** | **Dịch nhanh tại chỗ (Hover Translate)** | Windows |
| **`/` + mã tắt** | Bung nhanh đoạn văn bản mẫu (**Snippets**) ngay khi đang gõ | Windows & Linux |
| **`Ctrl + Shift + P`** | Mở bảng tìm & chèn nhanh **Snippets** | Windows & Linux |
| **`Ctrl + Shift + H`** | Mở bảng **Viết tay chữ Hán** (offline) | Windows & Linux |
| **`Ctrl + Shift + V`** | Mở nhập liệu **Giọng nói** (Whisper offline) | Windows & Linux |

---

## 3. Hướng Dẫn Chi Tiết Từng Tính Năng

### 3.1. Gõ Pinyin & Tùy chỉnh bộ gõ
- **Chế độ chữ:** Chuyển đổi nhanh giữa **Giản thể (简体)** và **Phồn thể (繁體)** trong Cài đặt hoặc menu khay hệ thống.
- **Kiểu gõ:** Hỗ trợ **Quanpin (Toàn âm)** và **Shuangpin (Song âm)**.
- **Fuzzy Pinyin (Âm gần đúng):** Bật trong Cài đặt nếu bạn hay nhầm `z/zh`, `c/ch`, `s/sh`, `an/ang`, `en/eng`, `in/ing`, `l/n`, `f/h`...
- **Tự học từ vựng:** Pinyin VG tự động ghi nhớ các cụm từ bạn hay gõ và ưu tiên đưa lên vị trí đầu tiên ở các lần gõ sau.
- **Chế độ học tập:** Hiển thị kèm **Pinyin có dấu thanh**, **âm Hán-Việt** và **nghĩa tiếng Việt** ngay trên khung gợi ý.

---

### 3.2. Dịch nhanh 2 chiều Hoa ↔ Việt

#### Cách 1: Phím tắt `Ctrl + Shift + T` (Hoạt động trên 100% mọi ứng dụng)
1. **Bôi đen** một từ, cụm từ hoặc cả câu tiếng Trung hoặc tiếng Việt ở bất kỳ đâu (Synology Chat, trình duyệt, Word, Excel, PDF...).
2. Nhấn **`Ctrl + Shift + T`**.
3. Cửa sổ **Dịch nhanh** bật lên với chế độ **Tự động (Hoa ↔ Việt)**:
   - Nếu là **tiếng Trung** → dịch nguyên câu sang **tiếng Việt**, kèm Pinyin, Hán-Việt và phân tích từng từ.
   - Nếu là **tiếng Việt** → dịch sang **tiếng Trung** (Giản thể hoặc Phồn thể theo chế độ đang dùng), kèm tự động tra **Pinyin có dấu** và **Hán-Việt** cho câu tiếng Trung vừa dịch.
4. Bạn có thể sửa trực tiếp nội dung trong ô nhập, nhấn **`Ctrl + Enter`** để dịch lại, bấm **Sao chép bản dịch**, hoặc nhấn **`Esc`** để đóng.

#### Cách 2: Hover Translate — Giữ `Alt` + di chuột *(Windows)*
- Chỉ cần **giữ phím `Alt`** (có thể đổi sang `Ctrl` hoặc `Shift` trong Cài đặt) và **di chuột** qua chữ Hán hoặc câu tiếng Việt trên màn hình để xem bản dịch ngay lập tức.
- Nếu muốn dịch chính xác cả câu dài, hãy **bôi đen câu đó** rồi giữ `Alt`.
- **Mẹo cho app Electron (Synology Chat, Slack, Discord...):** Nếu di chuột không hiện chữ do app tắt Accessibility, chuột phải vào Shortcut của app → **Properties** → thêm ` --force-renderer-accessibility` vào cuối ô **Target** rồi mở lại app (hoặc dùng `Ctrl + Shift + T` luôn hoạt động không cần chỉnh gì).

---

### 3.3. Kho đoạn văn bản mẫu (Snippets)
Giúp chèn nhanh chữ ký email, câu chào, mẫu lịch họp, thông báo lặp đi lặp lại:
- **Gõ trực tiếp:** Ở bất kỳ ô nhập liệu nào, gõ `/mã-tắt` (ví dụ `/thx`, `/sig`, `/meet`) rồi chọn để bung nội dung.
- **Mở bảng tìm nhanh:** Nhấn **`Ctrl + Shift + P`**, gõ từ khóa tìm kiếm và nhấn `Enter` để chèn.
- **Tự gợi ý mã tắt:** Khi thêm mới snippet trong tab **Snippets**, chỉ cần nhập **Tiêu đề** hoặc **Nội dung**, app sẽ tự sinh mã tắt gọn gàng (bạn vẫn có thể sửa lại tùy ý).
- **Biến động hỗ trợ:**
  - `{date}` → Ngày hiện tại (`2026-12-03`)
  - `{date_vn}` → Ngày kiểu Việt Nam (`03/12/2026`)
  - `{date_cn}` → Ngày kiểu Trung Quốc (`2026年12月03日`)
  - `{time}` → Giờ hiện tại (`09:30`)
  - `{clipboard}` → Chèn nội dung đang copy trong clipboard
  - `{cursor}` → Đặt vị trí con trỏ sau khi bung văn bản
- **Quản lý nhóm:** Bấm nút **`⚙`** cạnh ô Nhóm để thêm, đổi tên hoặc xóa nhóm phân loại. Có hỗ trợ **Nhập / Xuất file JSON** để sao lưu hoặc chia sẻ với đồng nghiệp.

---

### 3.4. Viết tay chữ Hán (`Ctrl + Shift + H`)
- Vẽ trực tiếp chữ Hán bằng chuột hoặc bút cảm ứng (không cần nhớ Pinyin).
- Nhận dạng hoàn toàn offline, hiển thị danh sách chữ khớp nhất kèm Pinyin và nghĩa để bấm chèn ngay vào ứng dụng đang mở.

---

### 3.5. Nhập liệu giọng nói (`Ctrl + Shift + V`)
- Sử dụng mô hình **Whisper AI offline** (không gửi âm thanh lên mạng).
- Chọn kích thước model (`Tiny` / `Base` / `Small`) trong Cài đặt, bấm giữ hoặc nhấn ghi âm để nói tiếng Trung và tự động chuyển thành chữ Hán.

---

### 3.6. Thống kê hiệu suất gõ phím (Typing Analytics)
Mở tab **Thống kê** trong Cài đặt để theo dõi:
- Tổng số chữ Hán đã gõ, tốc độ gõ trung bình (**CPM**), chuỗi ngày gõ liên tiếp (**Streak**), tỷ lệ chọn đúng ứng viên đầu tiên (**1st-hit %**).
- Biểu đồ hoạt động **7 ngày / 30 ngày** và **Top 10 cụm từ hay dùng nhất**.

---

### 3.7. Giao diện (Skin) & Ngôn ngữ
- **10 bộ Skin** thiết kế sẵn (Sáng, Tối, Hệ thống, Thanh Nhã, Mặc Ngọc, Trầm Tĩnh...) — đổi trực tiếp trong tab **Giao diện** hoặc menu chuột phải khay hệ thống.
- **3 ngôn ngữ giao diện:** Tiếng Việt, English, 简体中文 — chuyển đổi tức thì không cần khởi động lại app.

---

## 4. Xử lý sự cố thường gặp (FAQ)

- **Không gõ được trong ứng dụng chạy quyền Administrator (Windows):**
  Chuột phải vào biểu tượng Pinyin VG dưới khay hệ thống → chọn **Khởi động lại với quyền Admin (Restart as Admin)**.
- **Dịch nguyên câu không ra nghĩa tiếng Việt:**
  Dịch nguyên câu cần kết nối Internet (tra từ điển đơn và Pinyin vẫn hoạt động 100% offline). Nếu mạng công ty chặn Google, app tự động chuyển sang máy chủ dự phòng.
- **Linux không hiện Pinyin VG trong danh sách bộ gõ:**
  Chạy `ibus restart` trong Terminal, hoặc đăng xuất rồi đăng nhập lại phiên Desktop.

