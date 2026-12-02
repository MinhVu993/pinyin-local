# Pinyin VG cho Linux (Ubuntu / Debian / Linux Mint)

**Pinyin VG** là bộ gõ tiếng Trung (Pinyin) hỗ trợ hiển thị **Pinyin có dấu thanh**, **âm Hán-Việt**, **nghĩa tiếng Việt**, **Pinyin mờ (Fuzzy Pinyin)**, **Shuangpin**, **từ điển cá nhân**, và **gõ nhanh `/snippet`**, chạy trên **IBus** với giao diện cài đặt **Avalonia Fluent**.

---

## 1. Đóng gói file `.deb` (từ mã nguồn)

Yêu cầu trên máy build Linux (`amd64`):
- .NET 8 SDK (`dotnet --version` >= 8.0)
- `dpkg-deb` (có sẵn trên Ubuntu / Debian / Linux Mint)

Chạy lệnh từ thư mục gốc của repo:

```bash
chmod +x packaging/linux/build-deb.sh
./packaging/linux/build-deb.sh
```

File cài đặt sẽ được tạo tại:

```text
artifacts/pinyin-vg_1.0.0_amd64.deb
```

---

## 2. Cài đặt trên Ubuntu 20.04 / 22.04 / 24.04, Debian 11 / 12 và Linux Mint 20 / 21 / 22

```bash
sudo apt update
sudo apt install ./artifacts/pinyin-vg_1.0.0_amd64.deb
```

Sau khi cài xong, khởi động lại IBus (không cần `sudo`):

```bash
ibus restart
```

---

## 3. Kích hoạt bộ gõ Pinyin VG

### Trên Ubuntu (GNOME)
1. Mở **Settings → Keyboard → Input Sources** → nhấn **+ (Add Input Source)**.
2. Chọn **Chinese** → **Pinyin VG (Chinese + Hán-Việt)**.
3. Dùng tổ hợp phím **Super + Space** để chuyển qua lại giữa các bộ gõ.

### Trên Linux Mint (Cinnamon / MATE / Xfce) & Debian
1. Mở **Input Method** (hoặc chạy `im-config`), đảm bảo đang chọn **IBus**.
2. Chạy `ibus-setup` → tab **Input Method** → **Add** → **Chinese** → **Pinyin VG (Chinese + Hán-Việt)**.
3. Đăng xuất và đăng nhập lại (hoặc chạy `ibus restart`) nếu chưa thấy biểu tượng IBus trên khay hệ thống.

### Dùng chung với `ibus-bamboo` (gõ tiếng Việt)
**Pinyin VG** hoạt động hoàn toàn độc lập và tương thích tốt với **`ibus-bamboo`** trên cùng một IBus daemon:
- Bạn có thể thêm cả **Vietnamese (Bamboo)** và **Pinyin VG (Chinese + Hán-Việt)** trong **IBus Input Sources**.
- Chuyển nhanh giữa Tiếng Việt (`ibus-bamboo`) và Tiếng Trung (`Pinyin VG`) bằng **Super + Space** (hoặc phím tắt IBus bạn đã cấu hình).
- Khi đang ở trong `Pinyin VG`, nhấn nhanh **Shift** (hoặc **Ctrl + Space**) để chuyển tạm giữa Trung / Anh.

---

## 4. Mở giao diện Cài đặt (Avalonia UI)

- Tìm **Pinyin VG Settings** trong menu ứng dụng, hoặc chạy:

```bash
/usr/lib/pinyin-vg/PinyinIme.Linux --settings
```

Mọi thay đổi được lưu vào `~/.config/PinyinIme/settings.json` và tự động áp dụng ngay khi bạn chuyển cửa sổ gõ.

---

## 5. Gỡ cài đặt

```bash
sudo apt remove pinyin-vg
ibus restart
```
