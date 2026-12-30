# Bắt đầu nhanh

## Tải và mở ứng dụng

1. Tải gói có chữ **full**: `VietHoa-WuWa-vX.Y.Z-full.zip` từ mục **Releases** trên GitHub chính thức. Gói không có chữ full chỉ dành cho nút tự cập nhật.
2. Giải nén toàn bộ ZIP vào thư mục cố định, chẳng hạn `D:\Apps\WuWa-Viet-Hoa`. **Không chạy EXE ngay trong ZIP.**
3. Mở `VHWuWa.exe` từ thư mục vừa giải nén. Ứng dụng tạo lối tắt trên Desktop.

Đây là bản **portable**, không dùng Setup.exe. Xem thư mục hiện tại tại **Cài đặt → Mở thư mục ứng dụng**.

## Cài Việt hóa R66 trong ba bước

1. **Tắt game**, mở **Trang chủ → Tự tìm**. Nếu không nhận diện được game, dùng **Chọn game** hoặc **Chọn thư mục** và chọn đúng thư mục chứa `Client`.
2. Bấm **Cài Việt hóa**. Nếu chưa có game, ứng dụng sẽ cho chọn thư mục trước; sau khi chọn, bấm **Cài Việt hóa** lần nữa. **R66 hiện chỉ phát hành biến thể giữ tên EN canonical; mặc định cài Lexend 660 qua Mount font WAHU riêng.** Hán Việt R66 chưa có gói đã QA.
3. Khi trạng thái xác nhận đã cài, mở launcher chính thức rồi vào game và chọn **Text Language = English**.

Trước khi sửa file game, ứng dụng kiểm tra **SHA-256 gói R66** và đường dẫn Client. Với R66, bộ cài chỉ thay các tệp Việt hóa/font do WAHU quản lý và các xung đột đã nhận diện rõ; không xóa tệp game gốc. Nếu báo lỗi, không ghi PAK thủ công; kiểm tra thư mục, quyền và gói cập nhật.

## Cập nhật và gỡ

- Chỉ cập nhật từ bản chính thức. Updater xác minh SHA-256 ZIP, giữ cấu hình và có rollback nếu ứng dụng mới không khởi động thành công.
- Muốn gỡ bản dịch, vào **Trang chủ → Gỡ Việt hóa** (nút chỉ hiện sau khi ứng dụng xác nhận bản dịch đang cài).

> Đây là ứng dụng cộng đồng, không thuộc Kuro Games. Không tắt Defender để cài phần mềm từ nguồn không xác minh.
