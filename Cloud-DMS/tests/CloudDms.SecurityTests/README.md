# CloudDms.SecurityTests

Bộ kiểm thử quét bảo mật động (DAST) tự động kết hợp giữa **Selenium WebDriver** và **OWASP ZAP** cho hệ thống Cloud-DMS.

## 1. Kiến trúc luồng hoạt động

```
[ Selenium WebDriver (Chrome/Edge) ]
       │
       │ (1. Đăng nhập admin@clouddms.com / tenant@acme.com)
       │ (2. Duyệt qua /files, /departments, /tenants, /quotas)
       ▼
[ OWASP ZAP Proxy (Port 8090) ]
       │
       │ (3. Bắt các API call và Session Token)
       │ (4. Fuzzing Active Scan: XSS, SQLi, IDOR, Misconfig)
       ▼
[ Frontend React (:3000) & Backend .NET 8 (:5000) ]
```

## 2. Các tệp tin trong dự án

- [`ZapSecurityScanTests.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/tests/CloudDms.SecurityTests/ZapSecurityScanTests.cs): Kịch bản Selenium mở trình duyệt đi qua ZAP Proxy (mặc định port 8090), tự động điền form đăng nhập, click duyệt qua các trang giao diện trọng yếu để ZAP nhận diện toàn bộ API endpoints, sau đó kích hoạt ZAP Active Scan và tải báo cáo HTML về máy.
- [`CustomSecurityTests.cs`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/tests/CloudDms.SecurityTests/CustomSecurityTests.cs): Các bài test kiểm tra bảo mật phía client (kiểm tra rò rỉ password thô trong `localStorage`/`sessionStorage`, kiểm tra cơ chế chặn truy cập trái phép khi chưa đăng nhập).
- [`run-security-scan.ps1`](file:///d:/Ky%209/DoAn_2/Cloud-DMS/tests/CloudDms.SecurityTests/run-security-scan.ps1): PowerShell script tự động khởi chạy Docker container ZAP, set các biến môi trường và kích hoạt `dotnet test`.

## 3. Cách chạy kiểm thử

### Cách 1: Sử dụng Script tự động (Khuyên dùng)

Mở PowerShell tại thư mục này và chạy:

```powershell
cd "d:\Ky 9\DoAn_2\Cloud-DMS\tests\CloudDms.SecurityTests"

# Chạy hiển thị trình duyệt trực tiếp (để theo dõi quá trình duyệt)
.\run-security-scan.ps1

# Hoặc chạy chế độ ngầm (Headless)
.\run-security-scan.ps1 -Headless $true
```

### Cách 2: Chạy thủ công qua .NET CLI

1. Khởi động OWASP ZAP (ví dụ dùng Docker trên port 8090):
   ```bash
   docker run -d --name clouddms-zap -u zap -p 8090:8080 -i zaproxy/zap-stable zap.sh -daemon -host 0.0.0.0 -port 8080 -config api.disablekey=true -config api.addrs.addr.name=".*" -config api.addrs.addr.regex=true
   ```

2. Đảm bảo Backend API và Frontend React đang chạy:
   - Frontend: `http://localhost:3000`
   - Backend: `http://localhost:5000`

3. Chạy test:
   ```powershell
   $env:ZAP_PORT = "8090"
   $env:TARGET_URL = "http://localhost:3000"
   dotnet test --logger "console;verbosity=normal"
   ```

## 4. Xem báo cáo kết quả

Sau khi test hoàn tất, tệp báo cáo chi tiết về các lỗ hổng (High, Medium, Low, Informational) cùng khuyến nghị vá lỗi sẽ nằm tại:
- `TestResults/SecurityReport_ZAP.html`

