# Đặc tả Thiết kế: Ứng dụng Gõ Pinyin Tiếng Trung cho Người Việt (Pinyin Việt IME)

**Ngày tạo:** 2026-12-01  
**Trạng thái:** Chờ duyệt lần cuối trước khi lập kế hoạch triển khai  
**Nền tảng:** Windows 10 / 11 Desktop — C# WPF (.NET 8)  
**Thư mục dự án:** `D:\source\pinyin`

---

## 1. Tổng quan & Mục tiêu sản phẩm

**Pinyin Việt IME** là ứng dụng bộ gõ chữ Hán bằng Pinyin chạy toàn hệ thống trên Windows (cơ chế khay hệ thống gọn nhẹ tương tự UniKey/EVKey), hoạt động **100% offline** và **không cần cài đặt Windows Chinese Language Pack**.

### Giá trị cốt lõi
1. **Gõ chữ Hán trên mọi ứng dụng Windows:** Hoạt động trong Word, Chrome/Edge, Zalo, VS Code, Notepad và các ứng dụng desktop thông thường thông qua Global Low-Level Keyboard Hook (`WH_KEYBOARD_LL`) và `SendInput(KEYEVENTF_UNICODE)`.
2. **Thiết kế riêng cho người Việt học & dùng tiếng Trung:** Khung gợi ý nổi mặc định hiển thị đầy đủ **Chữ Hán + Pinyin có dấu thanh + Âm Hán-Việt + Nghĩa tiếng Việt ngắn** (*Chế độ Học tập*), và có thể chuyển tức thì sang *Chế độ Gọn* (thanh ngang tốc độ như Sogou/MS Pinyin) chỉ bằng 1 phím tắt (`Ctrl+Shift+L`).
3. **Thông minh & thích ứng:** Hỗ trợ tách âm tiết liên tục (`woxiangqubeijing` → `我想去北京`), gõ tắt thanh mẫu (`nh` → `你好`, `zg` → `中国`), dấu nháy tách âm (`xi'an` → `西安`), chọn từng phần (partial commit), tự học tần suất từ hay dùng và quản lý từ điển cá nhân.
4. **Đầy đủ Giản thể / Phồn thể & Dấu câu thông minh:** Chuyển đổi Giản thể (简体) ↔ Phồn thể (繁體) theo ngữ cảnh từ ghép bằng `OpenccNetLib`, kết hợp ánh xạ dấu câu tiếng Trung thông minh (tự đóng mở ngoặc kép/đơn, giữ nguyên dấu thập phân sau số).
5. **Giao diện Windows 11 hiện đại & tùy biến:** Hỗ trợ chủ đề Sáng / Tối / Theo hệ thống, cỡ chữ, số từ gợi ý mỗi trang, HiDPI và đa màn hình.

---

## 2. Kiến trúc tổng thể & Cấu trúc Solution

Solution `D:\source\pinyin\pinyin.sln` sẽ thay thế template WinForms trống ban đầu (`Form1.cs`, `Form1.Designer.cs`, `Form1.resx`, `Program.cs`, `pinyin.csproj`) bằng cấu trúc 3 project C# (.NET 8) và 1 script biên dịch từ điển offline:

```text
D:\source\pinyin\
├── pinyin.sln
├── docs\superpowers\specs\2026-12-01-pinyin-ime-design.md
├── tools\
│   └── build_dict.py                 # Script 1 lần: tải & biên dịch Rime-Ice + CVDICT + Hán-Việt → pinyin_dict.db
├── data\
│   └── pinyin_dict.db                # SQLite chỉ đọc đóng gói sẵn cùng ứng dụng
├── src\
│   ├── PinyinIme.Core\               # Class Library (net8.0) — thuần logic, không phụ thuộc Win32/WPF
│   │   ├── Models\                   # Candidate, InputState, UserSettings, CustomWord, KeyEventInput
│   │   ├── Pinyin\                   # PinyinTable, ToneConverter, SyllableSegmenter
│   │   ├── Engine\                   # CandidateEngine, SentenceBuilder (Viterbi/DAG), InputSession
│   │   ├── Storage\                  # DictionaryRepository, UserLexiconStore (SQLite)
│   │   └── Text\                     # ScriptConverter (OpenccNetLib), PunctuationMapper
│   └── PinyinIme.App\                # WPF Desktop App (net8.0-windows)
│       ├── Native\                   # KeyboardHookService, MouseFocusMonitor, UnicodeTextInjector, CaretLocator, Win32Native
│       ├── Services\                 # ImeCoordinator, SettingsService, StartupService, SingleInstanceGuard
│       ├── ViewModels\               # CandidateViewModel, SettingsViewModel, CustomDictViewModel
│       ├── Views\                    # CandidateWindow, SettingsWindow, TrayIconController
│       └── Themes\                   # LightTheme.xaml, DarkTheme.xaml, SharedStyles.xaml
└── tests\
    └── PinyinIme.Tests\              # xUnit Test Project (net8.0)
```

### Luồng dữ liệu mỗi lần gõ phím

```mermaid
flowchart TD
    KB["Bàn phím vật lý"] --> HOOK["KeyboardHookService (WH_KEYBOARD_LL)"]
    HOOK -->|"LLKHF_INJECTED, EN mode hoặc phím hệ thống"| PASS["Cho phím đi qua ứng dụng đích"]
    HOOK -->|"CN mode / Phím tắt IME"| COORD["ImeCoordinator"]
    COORD --> SESSION["InputSession (PinyinIme.Core)"]
    SESSION --> SEG["SyllableSegmenter"]
    SEG --> ENGINE["CandidateEngine + SentenceBuilder"]
    ENGINE <--> DICT["DictionaryRepository (pinyin_dict.db + LRU Cache)"]
    ENGINE <--> USER["UserLexiconStore (user_data.db)"]
    ENGINE --> OPENCC["ScriptConverter (OpenccNetLib)"]
    SESSION -->|"Action: UpdatePopup"| CARET["CaretLocator (UIA -> GUIThreadInfo -> Fallback)"]
    CARET --> POPUP["CandidateWindow (WPF, WS_EX_NOACTIVATE)"]
    SESSION -->|"Action: CommitText"| INJECT["UnicodeTextInjector (SendInput + Tag PYIM)"]
    INJECT --> APP["Ứng dụng đích (Word, Chrome, Zalo...)"]
    SESSION -->|"Async queue"| LEARN["Cập nhật tần suất học vào user_data.db"]
```

### Ranh giới module (Boundaries)
* **`PinyinIme.Core`** hoàn toàn độc lập với WPF và Win32. Mọi đầu vào bàn phím được biểu diễn qua DTO `ImeKeyEvent` (phím, trạng thái Shift/Ctrl/Alt, sự kiện KeyDown/KeyUp) và trả về `InputResult` (`Handled`, `CommitText`, `ShowPopup`, `Candidates`, `SegmentedPinyin`, `ModeChanged`).
* **`PinyinIme.App`** chỉ làm nhiệm vụ cầu nối hệ điều hành (hook phím, định vị caret, chèn Unicode, hiển thị WPF & System Tray) và chuyển tiếp sự kiện sang `InputSession`.

---

## 3. Thiết kế Chi tiết Pinyin Engine & Dữ liệu Offline

### 3.1. Bộ tách âm tiết (`SyllableSegmenter`)
* **Bảng âm tiết chuẩn (`PinyinTable`):** Chứa đầy đủ ~410 âm tiết hợp lệ của tiếng Trung phổ thông, danh sách thanh mẫu hợp lệ (`b, p, m, f, d, t, n, l, g, k, h, j, q, x, zh, ch, sh, r, z, c, s, y, w`), và quy tắc chuẩn hóa `v` → `ü` cho các âm đi kèm (`lv`, `lve`, `nv`, `nve`, đồng thời chấp nhận `u` cho `ju/qu/xu/yu`).
* **Dấu tách âm `'`:** Cưỡng bức ranh giới âm tiết (`xi'an` → `["xi", "an"]`, tránh hiểu nhầm thành `["xian"]`).
* **Quy hoạch động tách chuỗi (DP Segmentation):**
  * Với chuỗi nhập không dấu (tối đa 64 ký tự), tìm Top-K (mặc định K=4) phân tách hợp lệ theo thứ tự ưu tiên:
    1. Ít số âm tiết nhất trong khi bao phủ 100% ký tự.
    2. Ưu tiên âm tiết đầy đủ trước âm tiết viết tắt thanh mẫu.
  * **Hỗ trợ viết tắt thanh mẫu (Initials) và pha trộn:** Mỗi token có thể là âm tiết đầy đủ (`ni`, `hao`) hoặc thanh mẫu đơn/kép (`n`, `h`, `zh`, `ch`, `sh`). Ví dụ:
    * `nh` → `["n", "h"]` (viết tắt thuần → khớp `你好`, `男孩`, `暖和`...)
    * `nih` → `["ni", "h"]` (pha trộn → khớp `你好`, `你很`...)
    * `zg` → `["z", "g"]` (khớp `中国`, `整个`, `职工`...)

### 3.2. Ghép câu & Xếp hạng ứng viên (`CandidateEngine` & `SentenceBuilder`)
Khi người dùng gõ một chuỗi âm tiết $S = [s_1, s_2, \dots, s_n]$:

1. **Tầng 1 — Từ điển cá nhân (`custom_words`):** Nếu khớp chính xác `pinyin_plain`, đưa lên đầu danh sách theo `priority DESC`.
2. **Tầng 2 — Ghép câu tự động (`SentenceBuilder` — DAG + Viterbi):**
   * Áp dụng khi $n \ge 2$ và các token đều là âm tiết đầy đủ (hoặc chuỗi dài không khớp 1 cụm từ đơn lẻ có tần suất cao).
   * Xây dựng đồ thị có hướng không chu trình (DAG) trên vị trí $0 \dots n$: với mỗi đoạn con $[i, j)$ dài $1 \dots 6$ âm tiết, lấy ứng viên có điểm cao nhất từ `DictionaryRepository` + `UserLexiconStore` làm cạnh nối có trọng số $-\log(P(\text{word}))$ (kèm thưởng nhẹ cho cụm dài để ưu tiên từ ghép thay vì tách chữ đơn).
   * Tìm đường đi tối ưu (Viterbi) sinh câu ứng viên #1 (ví dụ `wo xiang qu bei jing` → `我想去北京`), tự động ghép Pinyin có dấu, âm Hán-Việt từng chữ và chú thích ngắn.
3. **Tầng 3 — Từ ghép khớp toàn chuỗi, Viết tắt & Tiền tố:**
   * Truy vấn các từ khớp toàn bộ $S$ (cả Full Pinyin và Initials).
   * Với $n \ge 2$, bổ sung các ứng viên **tiền tố** ($s_1 \dots s_k$ với $k < n$, và chữ đơn cho $s_1$) ở các vị trí sau để người dùng có thể **chọn từng phần (Partial Commit)**.
4. **Công thức chấm điểm tổng hợp:**
   $$\text{Score} = \log_{10}(\text{BaseFreq} + 10) + 2.5 \cdot \log_{10}(\text{UserCount} + 1) + \text{RecencyBonus} + \text{MatchTypeBonus}$$
   * `RecencyBonus`: $+1.5$ nếu dùng trong 24 giờ qua, giảm tuyến tính về $0$ sau 30 ngày.
   * `MatchTypeBonus`: Khớp toàn chuỗi Full Pinyin ($+4.0$) > Câu ghép Viterbi ($+3.5$) > Khớp toàn chuỗi Viết tắt ($+2.0$) > Khớp tiền tố ($+0.5 \cdot k / n$).
5. **Cơ chế Chọn từng phần (Partial Commit):**
   * Nếu ứng viên được chọn chỉ tiêu thụ $k < n$ âm tiết đầu, `InputSession` lưu phần chữ Hán đã chọn vào `PendingCommittedText`, cắt bỏ $k$ âm tiết đầu khỏi chuỗi nhập và tiếp tục hiển thị gợi ý cho $n - k$ âm tiết còn lại.
   * Khi tiêu thụ hết chuỗi, chèn trọn câu (`PendingCommittedText + LastPickedText`) qua `SendInput` và ghi nhận cả từng vế lẫn câu ghép (nếu $\le 8$ chữ) vào `user_freq`.

### 3.3. Pipeline & Lược đồ Từ điển Offline

#### Nguồn dữ liệu biên dịch (`tools/build_dict.py`)
Script Python chạy 1 lần lúc chuẩn bị build để tạo file `data/pinyin_dict.db` đóng gói sẵn:
1. **Rime-Ice (`iDvel/rime-ice`):** `cn_dicts/8105.dict.yaml` (8.105 chữ Hán chuẩn) và `cn_dicts/base.dict.yaml` (từ ghép hiện đại kèm trọng số tần suất chuẩn).
2. **CVDICT (`ph0ngp/CVDICT`):** `CVDICT.u8` (~122.000 mục từ Giản/Phồn + Pinyin số + nghĩa tiếng Việt).
3. **Hán-Việt (`ph0ngp/hanviet-pinyin-wordlist`):** ánh xạ từng chữ Hán → âm Hán-Việt, chuẩn hóa về chữ thường, gộp biến thể Giản↔Phồn để độ phủ Hán-Việt đạt tối đa.
4. **Quy tắc rút gọn nghĩa tiếng Việt:** Làm sạch ký hiệu phân tách của CVDICT, chọn 1–2 nghĩa phổ biến nhất, cắt gọn $\le 45$ ký tự để hiển thị đẹp trên 1 dòng khung gợi ý.

#### Lược đồ `data/pinyin_dict.db` (SQLite chỉ đọc)
```sql
CREATE TABLE entries (
    id           INTEGER PRIMARY KEY,
    simplified   TEXT    NOT NULL,          -- VD: 你好
    pinyin_plain TEXT    NOT NULL,          -- VD: ni hao (dùng v thay ü)
    pinyin_tone  TEXT    NOT NULL,          -- VD: nǐ hǎo
    initials     TEXT    NOT NULL,          -- VD: n h
    char_len     INTEGER NOT NULL,          -- VD: 2
    freq         INTEGER NOT NULL,          -- Tần suất chuẩn hóa từ Rime-Ice
    hanviet      TEXT    NOT NULL DEFAULT '', -- VD: nễ hảo
    meaning_vi   TEXT    NOT NULL DEFAULT ''  -- VD: xin chào
);
CREATE INDEX idx_entries_pinyin   ON entries (pinyin_plain, freq DESC);
CREATE INDEX idx_entries_initials ON entries (initials, char_len, freq DESC);
CREATE INDEX idx_entries_text     ON entries (simplified);

CREATE TABLE char_readings (
    char         TEXT    NOT NULL,
    pinyin_plain TEXT    NOT NULL,
    pinyin_tone  TEXT    NOT NULL,
    hanviet      TEXT    NOT NULL DEFAULT '',
    meaning_vi   TEXT    NOT NULL DEFAULT '',
    freq         INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (char, pinyin_plain)
);
CREATE INDEX idx_char_pinyin ON char_readings (pinyin_plain, freq DESC);
```
* **Hiệu năng truy vấn:** Mở kết nối ở chế độ `ReadOnly`, kết hợp bộ nhớ đệm RAM (`ConcurrentDictionary` / LRU 4.096 truy vấn gần nhất + nạp sẵn bảng chữ đơn vào RAM khi khởi động) đảm bảo độ trễ truy vấn `< 5ms` mỗi phím.

#### Lược đồ `%AppData%\PinyinIme\user_data.db` (SQLite đọc/ghi)
```sql
CREATE TABLE user_freq (
    phrase        TEXT    NOT NULL,
    pinyin_plain  TEXT    NOT NULL,
    use_count     INTEGER NOT NULL DEFAULT 1,
    last_used_utc INTEGER NOT NULL,         -- Unix epoch seconds
    PRIMARY KEY (phrase, pinyin_plain)
);
CREATE INDEX idx_user_freq_pinyin ON user_freq (pinyin_plain, use_count DESC);

CREATE TABLE custom_words (
    id            INTEGER PRIMARY KEY AUTOINCREMENT,
    pinyin_plain  TEXT    NOT NULL,
    phrase        TEXT    NOT NULL,
    hanviet       TEXT    NOT NULL DEFAULT '',
    meaning_vi    TEXT    NOT NULL DEFAULT '',
    priority      INTEGER NOT NULL DEFAULT 100
);
CREATE INDEX idx_custom_pinyin ON custom_words (pinyin_plain, priority DESC);
```

### 3.4. Chuyển đổi Giản ↔ Phồn & Dấu câu thông minh
* **`ScriptConverter`:** Sử dụng gói NuGet **`OpenccNetLib`** cấu hình `"s2t"` (Giản → Phồn chuẩn ngữ cảnh). Khi ở chế độ Phồn thể, mọi ứng viên từ `CandidateEngine` được chuyển sang Phồn thể trước khi hiển thị và chèn (ví dụ `头发` → `頭髮`, `发现` → `發現`).
* **`PunctuationMapper`:** Khi bật chế độ dấu câu tiếng Trung (`Ctrl+.`), ánh xạ các phím dấu câu toàn chiều rộng:
  * `,` → `，` | `.` → `。` | `?` → `？` | `!` → `！` | `:` → `：` | `;` → `；` | `\` → `、`
  * `(` `)` → `（` `）` | `[` `]` → `【` `】` | `<` `>` → `《` `》` | `^` → `……` | `_` → `——`
  * `"` luân phiên tự động `“` / `”`; `'` (khi phiên gõ Pinyin đang trống) luân phiên `‘` / `’`.
  * **Khi đang gõ dở Pinyin:** Nhấn dấu câu thông thường (`, . ? ! ; : \ ( ) [ ] < > "`) sẽ tự động **commit ứng viên đang highlight** rồi chèn ngay dấu câu tiếng Trung tương ứng (ví dụ gõ `nihao` rồi nhấn `,` → xuất `你好，`). Riêng `'` là dấu tách âm tiết (`xi'an`), còn `-` và `=` là phím lật trang.
  * **Quy tắc số thập phân:** Theo dõi ký tự vừa nhập trước đó — nếu ngay trước phím `.` hoặc `,` là chữ số `0`–`9` (và phiên gõ Pinyin đang trống), giữ nguyên `.` hoặc `,` kiểu ASCII (gõ `3.14` hay `1,000` không bị biến thành `3。14`).

---

## 4. Giao diện Người dùng (UI/UX) & Điều khiển

### 4.1. Khung gợi ý nổi (`CandidateWindow`)
* **Thuộc tính Win32:** Cửa sổ WPF `WindowStyle="None"`, `AllowsTransparency="True"`, `ShowActivated="False"`, `Topmost="True"`, gắn extended style `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` qua `HwndSource` để **không bao giờ cướp focus** khỏi cửa sổ đang soạn thảo.
* **2 Chế độ hiển thị (chuyển tức thì bằng `Ctrl+Shift+L`):**
  1. **Chế độ Học tập (Mặc định — Dọc):**
     * Dòng tiêu đề: chuỗi Pinyin đã tách (`ni'hao`) kèm phần đã chọn tạm (nếu partial commit), huy hiệu nhỏ `简`/`繁`, `。`/`En.`, số trang `1/4 ‹ ›`.
     * Danh sách dọc 5–9 dòng: `[STT] [Chữ Hán]  [Pinyin có dấu] · [Hán-Việt] · [Nghĩa Việt]` (từng cột Pinyin / Hán-Việt / Nghĩa Việt có thể bật/tắt độc lập trong Cài đặt).
  2. **Chế độ Gọn (Tốc độ — Ngang):**
     * Danh sách ứng viên nằm trên 1 hàng ngang (`1 你好  2 拟好  3 妮好  4 你  5 泥`).
     * Thanh chân mỏng bên dưới chỉ hiện chú thích (`nǐ hǎo · nễ hảo · xin chào`) cho duy nhất mục đang highlight (có thể tắt hẳn nếu muốn tối giản tuyệt đối).
* **Tương tác chuột:** Click trực tiếp ứng viên để chọn; click `‹`/`›` hoặc cuộn con lăn chuột để lật trang; kéo thả thanh tiêu đề để neo vị trí thủ công trên các app không hỗ trợ Caret.
* **Định vị Caret 3 tầng (`CaretLocator`):**
  1. **UI Automation** (`AutomationElement.FocusedElement` → `TextPattern2.GetCaretRange` / `TextPattern.GetSelection`), bọc trong tác vụ timeout `30ms` để chống treo khi app đích không phản hồi.
  2. **`GetGUIThreadInfo`** (`rcCaret` + `ClientToScreen`) cho Notepad và Win32 truyền thống.
  3. **Fallback:** vị trí chuột lúc bắt đầu gõ hoặc vị trí neo cuối cùng người dùng kéo thả.
  * Sau khi có tọa độ vật lý (pixel), chuyển sang tọa độ DIP theo DPI thực tế của màn hình chứa con trỏ (`MonitorFromPoint` + `GetDpiForMonitor`) và tự động lật lên trên/sang trái nếu popup sắp tràn mép màn hình.

### 4.2. Khay hệ thống (`TrayIconController`) & Cửa sổ Cài đặt (`SettingsWindow`)
* **Tray Icon:** Dùng `System.Windows.Forms.NotifyIcon` (bật `<UseWindowsForms>true</UseWindowsForms>` trong `PinyinIme.App.csproj`, không cần phụ thuộc NuGet ngoài) với 2 biểu tượng sắc nét vẽ động: `中` (nền xanh `#2563EB`) khi đang bật tiếng Trung, `EN` (nền xám `#64748B`) khi đang ở tiếng Anh. Click trái bật/tắt ngay; click phải mở menu nhanh (*Chuyển Trung/Anh*, *Giản/Phồn*, *Học tập/Gọn*, *Dấu câu Trung*, *Cài đặt...*, *Khởi động lại với quyền Admin*, *Thoát*).
* **Cửa sổ Cài đặt (4 tab giao diện Windows 11 Fluent):**
  1. **Chung & Phím tắt:** Chọn mặc định Giản/Phồn, dấu câu Trung, bật/tắt học tần suất, bật/tắt phím `Shift` chuyển nhanh, khởi động cùng Windows (Registry `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), nút khởi động lại với quyền Administrator.
  2. **Giao diện:** Theme (`Theo hệ thống` / `Sáng` / `Tối`), chế độ hiển thị (`Học tập` / `Gọn`), 3 checkbox hiển thị (`Pinyin có dấu`, `Âm Hán-Việt`, `Nghĩa tiếng Việt`), thanh trượt cỡ chữ (`12–24px`), số ứng viên mỗi trang (`5–9`), kèm **khung Xem trước trực tiếp** cập nhật ngay khi chỉnh.
  3. **Từ điển cá nhân:** Ô tìm kiếm, danh sách từ tùy chỉnh, thêm/sửa/xóa từ (`Pinyin`, `Chữ Hán`, `Hán-Việt`, `Nghĩa Việt`), Nhập/Xuất file CSV UTF-8, nút xóa lịch sử học tần suất (có hộp thoại xác nhận).
  4. **Thử gõ & Trợ giúp:** Ô soạn thảo lớn để thử gõ ngay tại chỗ, bảng tra nhanh phím tắt, và lưu ý khi dùng song song UniKey/EVKey.

### 4.3. Bảng Phím tắt chuẩn
| Phím / Tổ hợp | Hành vi |
| :--- | :--- |
| `Shift` *(nhấn-nhả đơn lẻ < 400ms)* hoặc `Ctrl+Space` | Chuyển **Trung ↔ Anh** (nếu đang có chuỗi Pinyin dở, commit nguyên chữ Latinh trước khi chuyển) |
| `a`–`z`, `'` | Nhập Pinyin vào phiên gõ khi đang ở chế độ Trung |
| `Space` | Chọn ứng viên đang highlight |
| `1`–`9` | Chọn nhanh ứng viên tương ứng trên trang hiện tại (trong phạm vi `PageSize`) |
| `↑` / `↓` (Dọc) hoặc `←` / `→` (Ngang) | Di chuyển highlight qua lại giữa các ứng viên |
| `-` / `=` hoặc `PageUp` / `PageDown` | Lật trang gợi ý trước / sau |
| `Enter` | Commit nguyên chuỗi Latinh Pinyin đang gõ |
| `Backspace` | Xóa 1 ký tự Pinyin (nếu có partial commit thì hoàn tác bước partial gần nhất) |
| `Esc` | Hủy toàn bộ phiên gõ hiện tại và ẩn khung gợi ý |
| `Ctrl+Shift+F` | Chuyển **Giản thể (简) ↔ Phồn thể (繁)** |
| `Ctrl+.` | Chuyển **Dấu câu tiếng Trung ↔ Tiếng Anh** |
| `Ctrl+Shift+L` | Chuyển **Chế độ Học tập ↔ Chế độ Gọn** |

---

## 5. Xử lý Lỗi, An toàn Hook & Tương thích Windows

1. **Chống vòng lặp `SendInput` (Anti-feedback loop):**
   * `UnicodeTextInjector` đóng gói từng `char` (hỗ trợ cả cặp surrogate UTF-16 cho chữ Hán mở rộng CJK Extension B+) thành 2 bản ghi `INPUT` (`KEYEVENTF_UNICODE` KeyDown + KeyUp) mang `dwExtraInfo = 0x5059494D` (`"PYIM"`).
   * `KeyboardHookService` kiểm tra ngay đầu callback: nếu `(flags & LLKHF_INJECTED) != 0` hoặc `dwExtraInfo == 0x5059494D`, lập tức gọi `CallNextHookEx` và trả về không xử lý.
2. **Bảo vệ hiệu năng callback Hook (`< 15ms`):**
   * Callback `WH_KEYBOARD_LL` chỉ chạy logic đồng bộ siêu nhẹ trong RAM (`InputSession` + cache).
   * Cập nhật UI WPF (`CandidateWindow`), truy vấn UI Automation Caret và ghi SQLite `user_data.db` đều chạy bất đồng bộ qua `Dispatcher.BeginInvoke` và một `Channel<LearningEvent>` nền — tránh tuyệt đối bị Windows gỡ hook do quá `LowLevelHooksTimeout`.
3. **Không xung đột phím tắt hệ thống:**
   * Khi bất kỳ phím bổ trợ `Ctrl`, `Alt`, `Win` đang nhấn (trừ đúng 4 tổ hợp đã đăng ký: `Ctrl+Space`, `Ctrl+Shift+F`, `Ctrl+.`, `Ctrl+Shift+L`), hook cho qua nguyên vẹn.
   * Phím `Shift` chỉ kích hoạt chuyển chế độ khi nhận `KeyDown(LShift/RShift)` theo sau trực tiếp bởi `KeyUp` của chính nó trong `< 400ms` mà không có phím khác chen vào.
   * Khi **`CapsLock` đang bật** ở chế độ Trung (và không đang trong phiên gõ Pinyin), cho phím chữ cái hoa đi qua thẳng để người dùng gõ mã/chữ viết tắt tiếng Anh (`API`, `HTML`) mà không phải tắt bộ gõ.
4. **Dọn dẹp trạng thái khi chuyển ngữ cảnh:**
   * `MouseFocusMonitor` lắng nghe `EVENT_SYSTEM_FOREGROUND` (`SetWinEventHook`) và click chuột ngoài vùng `CandidateWindow` → tự động reset phiên gõ dang dở và ẩn popup.
5. **Single Instance & Khởi động lại quyền Admin:**
   * Dùng `Mutex("Local\\PinyinVietIme_SingleInstance")` ngăn chạy trùng 2 hook trong cùng phiên Windows; khi mở lần 2 sẽ kích hoạt `EventWaitHandle("Local\\PinyinVietIme_ShowSettings")` để tiến trình đang chạy đưa `SettingsWindow` lên trước.
   * Hỗ trợ nút "Chạy với quyền Administrator" (`ProcessStartInfo { Verb = "runas", UseShellExecute = true }`) để vượt qua giới hạn UIPI khi người dùng cần gõ vào cửa sổ Elevated.
6. **Chịu lỗi dữ liệu & Cấu hình:**
   * File `settings.json` và `user_data.db` bị hỏng: tự sao lưu sang `.bak.<timestamp>`, tái tạo bản mặc định sạch và hiện thông báo nhỏ ở System Tray thay vì crash.
   * Thiếu `data/pinyin_dict.db`: hiện hộp thoại thông báo rõ nguyên nhân kèm hướng dẫn kiểm tra thư mục cài đặt, không crash ngoại lệ chưa xử lý.

---

## 6. Chiến lược Kiểm thử & Tiêu chí Hoàn thành

### 6.1. Kiểm thử tự động (`PinyinIme.Tests` — xUnit)
Toàn bộ `PinyinIme.Core` được kiểm thử bằng bộ dữ liệu SQLite test fixture xác định (nhanh, độc lập Internet):
* **`SyllableSegmenterTests`:** Tách âm chuẩn (`nihao`, `woxiangqubeijing`), `v`→`ü` (`lvse`, `nvren`), dấu `'` (`xi'an` vs `xian`), viết tắt (`nh`, `zg`, `zhg`, `nih`), chuỗi dài & ký tự biên.
* **`CandidateEngineTests`:** Xếp hạng theo tần suất từ điển, ưu tiên tuyệt đối từ điển cá nhân, ghép câu Viterbi cho chuỗi dài, kiểm tra Partial Commit (chọn `我想` giữ lại `qubeijing`), kiểm tra tăng hạng sau khi học `user_freq`.
* **`ScriptAndPunctuationTests`:** `OpenccNetLib` chuyển ngữ cảnh (`头发`→`頭髮`, `发现`→`發現`), dấu câu tiếng Trung, đóng mở cặp ngoặc `“”`/`‘’`, giữ nguyên `3.14` và `1,000`.
* **`InputSessionTests`:** Kiểm thử máy trạng thái hoàn chỉnh (gõ → chọn `Space`/`1-9`, lật trang `-`/`=`/`PageUp`/`PageDown`, `Enter` xuất Latinh, `Esc` hủy, `Backspace` hoàn tác từng ký tự và hoàn tác partial commit, `Shift` tap vs `Shift+A`).
* **`UserLexiconStoreTests`:** CRUD từ điển cá nhân, Import/Export CSV UTF-8, phục hồi khi file DB hỏng.

### 6.2. Kiểm thử tích hợp & thủ công trên Windows
* Build thành công `dotnet build` và vượt qua 100% `dotnet test`.
* Chạy thực tế ứng dụng WPF trên Windows:
  * Gõ chữ Hán vào **Tab Thử gõ**, **Notepad**, **Chrome/Edge** (chữ đơn, từ ghép, câu dài `woxiangqubeijing`, gõ tắt `nh`).
  * Xác minh popup bám đúng vị trí con trỏ, không cướp focus, không tràn mép màn hình.
  * Xác minh chuyển đổi mượt giữa **Học tập ↔ Gọn**, **Sáng ↔ Tối**, **Giản ↔ Phồn**, **Dấu câu Trung ↔ Anh**, **Trung ↔ Anh** bằng cả phím tắt và System Tray.
  * Xác minh thêm từ vào Từ điển cá nhân và kiểm tra ứng viên mới xuất hiện ngay ở vị trí #1.
