# Xử lý mod cũ và xung đột

## Cài Việt hóa R65

Đóng game và launcher, chọn đúng thư mục chứa `Client`, rồi bấm **Cài Việt hóa**. R65 hiện chỉ phát hành biến thể **giữ tên EN canonical** và cài kèm bộ font Việt B119/Lexend.

Trước khi can thiệp, ứng dụng kiểm tra thư mục và SHA-256 gói R65. Chỉ file mod cũ/xung đột đã nhận diện rõ mới được xử lý theo cơ chế an toàn của ứng dụng; tệp game gốc không bị coi là mod.

Nếu phát hiện mod/file lạ có thể xung đột, ứng dụng sẽ giữ nguyên hoặc cách ly an toàn thay vì ghi đè. Người dùng không cần xử lý file kỹ thuật thủ công.

## Quy tắc xử lý file mod

- Mod được xác minh sẽ được cách ly bên ngoài thư mục game, không bị xóa vĩnh viễn.
- Mod không rõ nguồn, file gốc và bản sao lưu người dùng được giữ nguyên.
- Nếu thiếu gói/sai SHA-256, đường dẫn không hợp lệ, game đang chạy hoặc thiếu quyền ghi, quá trình cài sẽ dừng an toàn.
- Nếu quá trình gặp lỗi, hãy đọc log và kiểm tra vùng cách ly trước khi thử lại.

## Cài lại và cập nhật

Chỉ bấm **Cài lại Việt hóa** sau khi ứng dụng xác minh R65 và thư mục game hợp lệ. Với cập nhật ứng dụng, chỉ dùng gói đúng phiên bản từ nguồn chính thức; updater xác minh checksum và có cơ chế khôi phục khi khởi động bản mới lỗi.

## Khi không thể cài

Chọn đúng thư mục chứa `Client`, đóng game rồi bấm **Cài Việt hóa**. Ứng dụng tự chuẩn bị các file cần thiết, tự xử lý mod cũ/xung đột và không sửa file game gốc.

Vào **Trợ giúp → Hỗ trợ Discord** để gửi ảnh lỗi, phiên bản game, phiên bản ứng dụng và log đã ẩn thông tin cá nhân.
