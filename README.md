# Hệ thống xử lý tệp bất đồng bộ (AsyncFileProcessingSystem)

**Đề tài 05 — Học phần Phát triển ứng dụng phân tán**  
Nền tảng: **.NET 10 (C#)**, **ASP.NET Core Minimal API**, **Worker Service**, **PostgreSQL 17**, **RabbitMQ**, **Web Frontend (Tailwind CSS + Vanilla JS + Nginx)**, **Docker Compose**.

**Sinh viên**

- Họ và tên Trần Tuấn Anh
- Mã sinh viên `dtc245310224`

---

## 1. Kiến trúc hệ thống

Hệ thống tách biệt hoàn toàn giữa giao diện người dùng, khâu tiếp nhận yêu cầu (API) và khâu xử lý tệp tốn thời gian (Background Worker) thông qua hàng đợi tin nhắn **RabbitMQ** cùng kho lưu trữ dùng chung:

```text
 ┌──────────────────────┐       ┌──────────────────────┐
 │    web-frontend      │       │ FileProcessing.Client│
 │ (Nginx :3000 -> :80) │       │    (Console App)     │
 └──────────┬───────────┘       └──────────┬───────────┘
            └──────────────┬───────────────┘
                           │ HTTP REST (port 5001)
                           ▼
                  ┌─────────────────┐     Lưu metadata / trạng thái     ┌──────────────────┐
                  │    file-api     │ ────────────────────────────────► │    postgres      │
                  │ (Minimal API)   │                                   │ (PostgreSQL 17)  │
                  └────────┬────────┘                                   └────────▲─────────┘
                           │                                                     │
                           │ Publish FileJobSubmittedEvent                       │ Cập nhật Processing /
                           ▼                                                     │ Completed / Failed
                  ┌─────────────────┐     Consume queue (manual Ack)    ┌────────┴─────────┐
                  │    rabbitmq     │ ────────────────────────────────► │processing-worker │
                  │ (Broker 5672)   │                                   │ (Worker Service) │
                  └─────────────────┘                                   └────────┬─────────┘
                           ▲                                                     │
                           └────────────── Shared Volume (/app/storage) ─────────┘
                                           ├── uploads/ (file-api ghi, worker đọc)
                                           └── results/ (worker ghi, file-api trả tải về)
```

### Cấu trúc thư mục
1. **`FileProcessing.Contracts`**: Class Library định nghĩa Enum (`JobStatus`, `FileOperationType`), DTO (`FileMetadataDto`, `JobDto`, `CreateJobRequest`) và sự kiện RabbitMQ (`FileJobSubmittedEvent`).
2. **`FileProcessing.FileApi`**: ASP.NET Core Minimal API tiếp nhận upload tệp, tạo Job, publish sự kiện lên RabbitMQ, cung cấp API tra cứu trạng thái và tải tệp kết quả (đã bật CORS cho Web Frontend).
3. **`FileProcessing.ProcessingWorker`**: Worker Service lắng nghe queue `file-processing-jobs`, thực hiện nén `.zip` (`System.IO.Compression`) hoặc tạo ảnh thu nhỏ `200x200` (`SixLabors.ImageSharp`) / tóm tắt chữ hoa cho `.txt`, `.md`.
4. **`FileProcessing.WebFrontend`**: Giao diện Web tối giản 2 cột (HTML5 + Tailwind CSS CDN + Vanilla JavaScript đóng gói trên `nginx:alpine`) chạy ở cổng `3000`.
5. **`FileProcessing.Client`**: Ứng dụng Console cung cấp menu dòng lệnh tiếng Việt để test từ terminal.

---

## 2. Cổng dịch vụ & API Endpoints

| Dịch vụ | Địa chỉ truy cập | Ghi chú |
| :--- | :--- | :--- |
| **Web Frontend** | http://localhost:3000 | Giao diện Web demo trực quan (auto-polling 2s) |
| **File API** | http://localhost:5001 | RESTful Minimal API (`GET /health` để kiểm tra) |
| **RabbitMQ Management** | http://localhost:15672 | Giao diện quản trị Queue (Tài khoản: `guest` / `guest`) |
| **PostgreSQL 17** | `localhost:5432` | Database `file_processing_db` (`postgres` / `postgres`) |

### Các Endpoint chính trên `FileApi` (`http://localhost:5001`)
- `POST /files`: Upload tệp (`multipart/form-data`, trường `file`), lưu vào `uploads/` và bảng `Files`.
- `POST /jobs`: Tạo Job mới với trạng thái `Pending` và gửi `FileJobSubmittedEvent` lên RabbitMQ.
- `GET /jobs`: Lấy danh sách toàn bộ Job (sắp xếp mới nhất lên đầu) kèm thông tin tệp.
- `GET /jobs/{id}`: Tra cứu chi tiết trạng thái và kết quả của 1 Job.
- `GET /files/{id}/result`: Trả luồng tải tệp kết quả từ `results/` với đúng `Content-Type` và tên tệp.

---

## 3. Khởi chạy toàn bộ hệ thống bằng Docker Compose

Mở terminal tại thư mục gốc của solution (nơi đặt `docker-compose.yml`) và chạy một lệnh duy nhất:

```powershell
docker compose up --build -d
```

Sau khi lệnh hoàn tất, mở trình duyệt truy cập ngay:
- **Giao diện Web Demo**: http://localhost:3000

Kiểm tra trạng thái các container hoặc xem log thời gian thực (nếu cần):
```powershell
docker compose ps
docker compose logs -f file-api processing-worker web-frontend
```

---

## 4. Hướng dẫn sử dụng Web Frontend (`http://localhost:3000`) & Console Client

### Cách 1: Sử dụng trên Giao diện Web (`http://localhost:3000`)
Giao diện được chia làm 2 cột rõ ràng:
1. **Cột 1 — Gửi tệp & Tạo yêu cầu xử lý**:
   - Nhấn chọn hoặc kéo-thả tệp từ máy tính vào khung upload.
   - Chọn loại xử lý: **"Nén tệp (.ZIP)"** hoặc **"Tạo ảnh thu nhỏ (Thumbnail 200x200)"**.
   - Nhấn **"Gửi & Bắt đầu xử lý"**: ứng dụng tự động gọi `POST /files` rồi gọi tiếp `POST /jobs` và hiển thị mã `JobId` vừa tạo.
2. **Cột 2 — Theo dõi danh sách Job & Tải kết quả**:
   - Bảng tự động làm mới mỗi **2 giây** (`GET /jobs`), hiển thị badge màu theo trạng thái: `Pending` (vàng) -> `Processing` (xanh dương) -> `Completed` (xanh lá) hoặc `Failed` (đỏ).
   - Khi Job đạt trạng thái **`Completed`**, nhấn nút **"Tải kết quả"** để tải trực tiếp tệp `.zip` hoặc ảnh thumbnail từ `GET /files/{fileId}/result` về máy.

### Cách 2: Sử dụng Console Client trên máy host (tùy chọn)
```powershell
dotnet run --project FileProcessing.Client
```
Chọn các mục `1 -> 2 -> 3/4 -> 5` trên menu để upload tệp, tạo job, xem trạng thái và tải tệp kết quả về thư mục `./downloads`.

---

## 5. Kịch bản kiểm thử khả năng chịu lỗi & phục hồi (Resilience Test)

Kịch bản này minh họa trực quan tính **bất đồng bộ** và **độ bền tin nhắn** khi Worker tạm ngừng hoạt động:

1. **Tạm dừng `processing-worker`**:
   ```powershell
   docker compose stop processing-worker
   ```
2. **Gửi tác vụ mới trên Web Frontend (`http://localhost:3000`)**:
   - Chọn 1–2 tệp và nhấn **"Gửi & Bắt đầu xử lý"**.
   - `file-api` vẫn tiếp nhận tệp và đẩy sự kiện vào RabbitMQ bình thường. Trên bảng theo dõi ở **Cột 2**, các Job mới xuất hiện với badge màu vàng **`Pending`**.
   - Mở http://localhost:15672 (`guest` / `guest`) -> tab **Queues** -> `file-processing-jobs` để quan sát các message **Ready** đang được lưu giữ an toàn trong hàng đợi bền vững.
3. **Khởi động lại `processing-worker`**:
   ```powershell
   docker compose start processing-worker
   ```
4. **Quan sát tự động phục hồi**:
   - Nhìn trực tiếp trên trang Web http://localhost:3000 (nhờ cơ chế auto-polling 2 giây): các Job đang `Pending` sẽ tự động chuyển sang **`Processing`** rồi **`Completed`** kèm nút **"Tải kết quả"** mà không mất bất kỳ yêu cầu nào.

---

## 6. Dừng và dọn dẹp hệ thống

```powershell
# Dừng các container (giữ lại dữ liệu DB và tệp trong Docker volumes)
docker compose down

# Dừng và xóa sạch toàn bộ dữ liệu volumes
docker compose down -v
```
