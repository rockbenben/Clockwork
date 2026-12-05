<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Để những việc lặp đi lặp lại trên máy tính tự chạy**

Tự mở ứng dụng khi đăng nhập · nhắc nhở đúng giờ · một cú nhấp chạy cả chuỗi thao tác

**[⬇ Tải về cho Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · **Tiếng Việt** · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Danh sách khởi động Clockwork với tham chiếu tới thao tác dùng chung](../../assets/screenshot.png)

## Nó làm được gì

- 🚀 **Danh sách khởi động** — mở lần lượt các ứng dụng thường dùng khi đăng nhập, mỗi bước có độ trễ, điều kiện ngày trong tuần và kiểu cửa sổ riêng; tiện thể đóng, đưa ra trước hoặc tắt tiếng. Các bước còn có thể phụ thuộc vào trạng thái máy: chỉ khi một ứng dụng đang chạy (hoặc không chạy), chỉ khi cắm sạc hoặc chỉ khi dùng pin, chỉ khi một tệp hay thư mục tồn tại.
- ⏰ **Tác vụ theo lịch** — Lên lịch nhắc hoặc chạy thao tác dùng chung hay thao tác có thể sửa được lưu cùng tác vụ. Các lựa chọn tương tự cũng có sau khi nhấn **Có**. Dùng thời gian hoặc sự kiện như mở khóa, thức dậy hay không hoạt động; tác vụ mới mặc định chỉ chạy một lần. Nhắc nhanh trong khay hệ thống cho phép chọn 5–60 phút.
- 🎛️ **Hành động** — danh sách chính hiển thị định nghĩa dùng chung từ thư viện. Tạo, sửa, sao chép hoặc kết hợp hành động tổng hợp bằng tham chiếu. Bảng, phím tắt, khởi động và tác vụ theo lịch dùng cùng bộ máy thực thi; hiển thị trong menu khay thêm mục độc lập. Biến, liên kết tham số, If/Else và vòng lặp tạo luồng dữ liệu. Có sẵn mẫu.
- 🧹 **Mục khởi động hệ thống** — mọi thứ tự khởi động trên máy gom vào một danh sách: tắt những gì bạn không cần (vô hiệu hóa chứ không xóa) hoặc tiếp quản vào danh sách khởi động của riêng bạn.
- 🔌 **Cổng** — mọi cổng TCP đang lắng nghe, cùng tiến trình đang giữ nó và dự án nơi nó sinh ra: nhấp đúp một dòng để mở `localhost:3000` trong trình duyệt, nhấp chuột phải để giải phóng cổng, kết thúc mọi tiến trình đang giữ nó cùng các tiến trình con. Mặc định chỉ hiện các dịch vụ khởi chạy từ thư mục dự án của bạn, nên dev server bạn quên tắt không bị vùi dưới các ứng dụng chat và dịch vụ hệ thống.
- ⚡ **Bảng nhanh** — một phím tắt (mặc định `Ctrl+Alt+Space`) bật lưới ô vuông ngay chỗ con trỏ đang ở: các tác vụ của bạn, thêm chạy lại danh sách, dừng, không làm phiền và mở cửa sổ. Bấm vào một ô, hoặc dùng phím mũi tên chọn rồi nhấn Enter; **Esc** hay bấm ra ngoài là đóng. Menu khay hệ thống cũng có, nên xoá phím tắt chỉ tắt phím tắt chứ không tắt tính năng. Thích dùng chuột hơn? Bật **giữ nút giữa** là mở được mà không cần bàn phím — nhấp chuột giữa như thường vẫn dùng được. Các trang của bảng là do bạn tự tạo và tự sắp trong trình quản lý bảng, và mỗi ô trên một trang là một thao tác đơn: khóa màn hình, tắt tiếng, mở ứng dụng, mở URL và «chạy cả một nhóm hành động» nhờ vậy nằm cạnh nhau. Khi trang nhiều lên thì phân loại: **hàng trên chọn một phân loại, cột trái liệt kê các trang của phân loại đó**, cả hai đều kéo thả để sắp xếp; không phân loại gì thì tất cả nằm trong *Chưa phân loại* và hàng phân loại không hề xuất hiện. Không dùng hẳn? **Cài đặt → Dùng bảng nhanh** tắt chính tính năng đó, cả phím tắt và nút giữa.
- 🖱️ **Cử chỉ chuột** — hình tám hướng dùng chung tham chiếu hành động trong thư viện theo ngữ cảnh chung hoặc chương trình. Vẽ hình, gắn hành động rồi lưu. Quy tắc chương trình có thể ghi đè hoặc chặn kế thừa; xóa sẽ khôi phục quy tắc chung. Công tắc chính mặc định tắt. Có kiểu nét, loại trừ chương trình và trạng thái lắng nghe. Chờ khoảng 0,2 giây trước khi kéo bằng nút phải.

> **Dừng bất cứ lúc nào** — nút dừng ở cuối thanh thẻ (chỉ hiện khi có thứ gì đang chạy), khay hệ thống → **Dừng hành động đang chạy**, hoặc phím dừng khẩn toàn cục (mặc định `Ctrl+Alt+Q`). Các khoảng chờ dài bị cắt ngắn chứ không phải ngồi đợi.

## Yêu cầu

| Hạng mục | Chi tiết |
| --- | --- |
| **Hệ thống** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Cài đặt** | Bộ cài x64 hoặc ZIP di động cho x64 và ARM64 |
| **Quyền admin** | Chỉ cần cho «Khởi động cùng hệ thống» và các bước bạn đánh dấu **Chạy với quyền quản trị** |
| **Cấu hình của bạn** | `clockwork.settings.json` + `clockwork.actions.json` cạnh tệp exe (hoặc `%APPDATA%\Clockwork\` nếu ở lần chạy đầu thư mục đó chỉ đọc; sau đó nó ở nguyên chỗ đã chọn) — không có gì rời khỏi máy |
| **Giao diện** | 18 ngôn ngữ và giao diện sáng / tối. Ngôn ngữ theo Windows ở lần chạy đầu; giao diện mặc định tối, có thể đặt theo Windows |

**Giới hạn.** Để cập nhật bản đã cài đặt, hãy chạy bộ cài mới. Với bản di động, thoát Clockwork rồi thay tệp thực thi bằng tệp mới. Clockwork có thể tải bản cập nhật di động giúp bạn (mặc định tắt; bật **Kiểm tra cập nhật khi khởi động** trong **Cài đặt**). Trình khởi chạy dạng sandbox chặn gửi phím, thao tác chuột, thao tác cửa sổ, kích hoạt-nếu-đang-chạy và âm lượng (bạn sẽ nhận thông báo rõ ràng; «chạy chương trình» thuần túy vẫn hoạt động). Gán lại phím và mở rộng văn bản nằm ngoài phạm vi — đó là việc của AutoHotkey.

## Bắt đầu

1. Chọn gói phù hợp trong danh sách tệp của bản phát hành trên [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<phiên bản>-setup.exe`** — Cài đặt Clockwork cho người dùng hiện tại trên x64, có sẵn môi trường chạy .NET.
   - **`Clockwork-<phiên bản>-win-{x64,arm64}.zip`** — Đã kèm môi trường chạy. Tải và giải nén tệp ZIP phù hợp với kiến trúc máy.
   - **`Clockwork-<phiên bản>-win-{x64,arm64}-needs-dotnet10.zip`** — Gói ZIP nhỏ gọn. Trước tiên, hãy cài [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) phù hợp với kiến trúc máy.
2. Nhấp đúp để mở Cài đặt. Mẫu lời nhắc và công tắc tổng của cử chỉ chuột ban đầu đều tắt. Tạo thao tác trong thư viện hoặc từ mẫu, rồi cấu hình các mục khởi chạy.
3. Để chạy mỗi lần khởi động máy: ở tab **Cài đặt**, tick **Khởi động cùng hệ thống** (đăng ký một tác vụ theo lịch với quyền admin, để không phải chịu một loạt hộp thoại UAC khi khởi động).

Sau đó nó nằm trong khay hệ thống: nhấp đúp biểu tượng để mở cửa sổ, còn nút đóng chỉ thu nó lại. Muốn thoát hẳn, nhấp chuột phải vào khay và chọn **Thoát**.

> [!IMPORTANT]
> **Tệp exe không được ký số**, nên ở lần chạy đầu SmartScreen hiện «Windows đã bảo vệ PC của bạn» — bấm **More info → Run anyway**. Phần mềm diệt virus cũng có thể báo: ghi khoá Run trong registry và tác vụ theo lịch đúng là việc mà một trình quản lý khởi động phải làm — và cũng là việc mà mã độc hay làm; từ bên ngoài không phân biệt được. Nếu không muốn chấp nhận bằng niềm tin, hãy [tự build lấy](../../CONTRIBUTING.md) — kết quả như nhau, tệp nhị phân là của bạn. Mỗi bản phát hành cũng kèm `SHA256SUMS.txt` và chứng thực bản dựng của GitHub: `gh attestation verify <tệp> -R rockbenben/Clockwork` chứng minh tệp tải về được dựng bởi CI của kho này, chứ không phải trên laptop của ai đó.

**Hướng dẫn đầy đủ** — từng trường, từng trường hợp biên: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Mẹo

- **Sửa hành động đã lưu** từ trang hành động. Lời nhắc dùng định nghĩa chung hoặc nội dung riêng.
- **Kéo các hàng để đổi thứ tự.** Dùng các lệnh di chuyển trong trình sửa tổ hợp để sắp xếp bước và khối.
- **Chạy thử bản nháp trước khi lưu.** Lưu thư viện để áp dụng định nghĩa mới cho các mục dùng chung.
- **Nhân bản tạo nội dung độc lập.** Có thể xóa riêng tham chiếu từ bảng, phím tắt, khởi động và cử chỉ; hệ thống liệt kê phụ thuộc trước khi xóa định nghĩa.
- Nhấp đúp `Clockwork.exe` chỉ mở cửa sổ; nó **không** chạy lại danh sách khởi động. Dùng **Chạy lại danh sách khởi động** ở khay cho việc đó. — hỏi trước và cho biết lần chạy này sẽ lặp lại những gì.

## Giới thiệu về 365 Open Source Plan

Dự án **#020** của [365 Open Source Plan](https://github.com/rockbenben/365opensource) — một người + AI, hơn 300 dự án mã nguồn mở trong một năm.

[Gửi ý tưởng của bạn →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
