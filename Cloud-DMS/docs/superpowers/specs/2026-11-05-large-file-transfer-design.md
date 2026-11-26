# Truyền file dung lượng lớn (đến hàng trăm GB): upload chia phần, tải tiếp, tải về trực tiếp

- **Ngày:** 2026-11-05
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:** luồng upload trực tiếp lên cloud hiện có (`MultipartUploadService`, `CloudDirectUploader`), tính năng nén zip khi upload (`storageZip.ts`, `ZipPackageBuilder`, `TransparentArchiveInspector`), quét virus và đánh chỉ mục (`DocumentIndexProcessor`).

Các điểm đánh dấu *(Quyết định của Claude)* là do Claude chọn trong lúc làm rõ yêu cầu. Chủ dự án đang tìm hiểu lĩnh vực này nên đã giao cho Claude tự đề xuất "nếu tốt và bảo mật", và sẽ đọc rồi duyệt lại. Chủ dự án chưa trực tiếp quyết các điểm đó.

## 1. Mục đích

Người dùng cần upload và tải về được file rất lớn, ví dụ 100GB, với **bất kỳ loại file nào**. Hệ thống không thể biết trước người dùng sẽ upload loại gì. Theo lời chủ dự án:

- File lớn phải được **chia thành nhiều phần** để upload và tải về. **Chỉ khi tất cả các phần upload thành công thì file mới được hoàn thiện** và xuất hiện trong hệ thống.
- Lý do: nếu truyền nguyên một file lớn trong một lượt sẽ **nghẽn băng thông** và **làm nặng server**. Chủ dự án muốn xử lý tận gốc vấn đề tài nguyên, đặc biệt là RAM server.
- Mục tiêu phụ: giảm dung lượng truyền đi trên đường truyền nếu có cách làm hợp lý.

### 1.1. Hiện trạng (đọc từ code ngày 2026-11-05)

Phần nền đã có, và tốt hơn nhiều so với "upload một lượt":

- **Upload theo phiên, trực tiếp lên cloud.** FE gọi `POST /files/upload-sessions`. BE đặt trước quota, mở phiên ở nhà cung cấp và trả về cách upload. Với S3, FE xin link ký sẵn cho từng phần (`POST .../parts/{n}/url`) rồi `PUT` thẳng lên S3. Với Google Drive và OneDrive, BE trả về URL phiên resumable và FE `PUT` từng đoạn thẳng lên nhà cung cấp. Cuối cùng FE gọi `POST .../complete`. Dữ liệu file **không đi qua server .NET**.
- **File chỉ xuất hiện khi hoàn tất.** `CompleteAsync` kiểm tra object trên cloud, sau đó mới tạo `FileEntry` và `FileContentVersion`. Phiên bị bỏ dở được `MultipartUploadRecoveryWorker` dọn: đánh dấu `Expired`, hoàn quota, xoá object hoặc huỷ multipart trên cloud.
- Có idempotency key, khoá "đang hoàn tất" (lease 30 phút) và cơ chế đối soát khi mất phản hồi. Phần này đã chắc chắn, cần giữ nguyên.

Những gì đang **chặn** file lớn:

| # | Chỗ chặn | Vị trí | Hậu quả |
|---|---|---|---|
| H1 | FE luôn nén zip trước khi upload. `packageForStorage` đọc toàn bộ file vào RAM trình duyệt (`file.arrayBuffer()`) và giới hạn tổng 100 MiB. | `Cloud-DMS-FE/src/services/upload/storageZip.ts`, `driveApi.uploadDirectFiles` | File lớn nhất upload được hiện là khoảng 100 MiB. |
| H2 | Controller tự gán `ArchiveKind ?? "file"`, nên mọi phiên upload đều bị coi là gói zip. BE từ chối gói zip > 100 MiB. | `FilesController.cs:132`, `MultipartUploadService.cs:73` | BE đã hỗ trợ file thô (`ArchiveKind = null`) nhưng không đường nào gọi tới được. |
| H3 | FE gửi từng phần **lần lượt**, phần 5 MiB (S3) hoặc 3,2 MB (Google/OneDrive). | `CloudDirectUploader.ts` | File 100GB với phần 5 MiB cần khoảng 20.480 phần, vượt giới hạn 10.000 phần của S3. |
| H4 | Phiên upload sống **1 giờ**. Link mỗi phần sống 10 phút. | `MultipartUploadService.cs:66` | 100GB qua mạng 100 Mbps mất khoảng 2,3 giờ, nên phiên hết hạn giữa chừng. |
| H5 | Lỗi một phần thì FE **huỷ cả phiên**. Không có tải tiếp. | `CloudDirectUploader.upload` (khối `catch`) | Rớt mạng ở 90% là mất trắng, phải gửi lại từ đầu. |
| H6 | Giới hạn mặc định mỗi file 50 GiB, giới hạn "đang upload dở" mỗi nhà cung cấp 200 GiB. | `Upload:MaxStorageBytes`, `Upload:MaxStagingBytesPerProvider` | Không up được 100GB+, và hai phiên lớn chạy cùng lúc sẽ chặn nhau. |
| H7 | **Chỉ tải được file đã quét virus sạch** (`ScanStatus == Clean`). Giới hạn quét là 25 MiB với file thô và 100 MiB với gói zip. Cấu hình bị chặn cứng ở mức < 2 GiB. | `DownloadFileQuery`, `GetFileReadAccessQuery`, `DocumentIndexProcessor.cs:57`, `DependencyInjection.cs:87` | File lớn upload xong sẽ nằm mãi ở "chờ quét", **không ai tải về được**. |
| H8 | FE tải về bằng `axios` với `responseType: 'blob'`, tức nạp nguyên file vào RAM của tab. | `driveApi.downloadFile` | File vài GB đã có thể làm treo tab. |
| H9 | OneDrive `DownloadFileAsync` **chép nguyên file vào `MemoryStream`** trên server. | `OneDriveStorageService.cs:307` | Tải 100GB từ OneDrive qua server sẽ làm server hết RAM. |
| H10 | Link tải trực tiếp chỉ hỗ trợ S3. Google Drive và OneDrive luôn đi qua server. | `ObjectReadUrlService.cs` | Băng thông server bị dùng cho mọi lượt tải từ Google/OneDrive. |

Các **lỗ hổng bảo mật** phát hiện trên đường upload hiện có (spec này phải sửa, vì đường file lớn đi qua đúng chỗ này):

| # | Lỗ hổng | Vị trí |
|---|---|---|
| B1 | Với Google Drive và OneDrive, lúc hoàn tất BE **tin ID file do trình duyệt gửi lên** (`ExternalCloudFileId`) rồi ghi đè `ObjectKey` bằng ID đó. BE chỉ kiểm tra kích thước ≤ phần đã đặt trước. Người dùng có thể khai ID của một file khác trong cùng tài khoản cloud (kể cả file của tổ chức khác dùng chung nhà cung cấp) và "nhận" file đó thành của mình. | `MultipartUploadService.CompleteAsync` (dòng 298, 347) |
| B2 | Phiên Google Drive được tạo **không khai báo kích thước** (`BeginAsync` truyền `sizeBytes = 0`, nên không có `X-Upload-Content-Length`). Google không chặn việc gửi vượt dung lượng đã khai. | `GoogleDriveStorageService.BeginAsync` |
| B3 | Đường file thô **không kiểm tra đuôi file bị cấm** khi mở phiên. Danh sách cấm (`.exe`, `.msi`, `.ps1`…) chỉ được áp cho file nằm trong gói zip. | `MultipartUploadService.BeginAsync`, `UploadFileCommandValidator.BlockedExtensions` |
| B4 | Lúc hoàn tất chỉ kiểm tra `kích thước thực ≤ kích thước đặt trước`, không bắt buộc **bằng đúng** kích thước đã khai. | `CompleteAsync` (dòng 395) |

## 2. Mục tiêu

1. **G1 – Upload file lớn:** upload được một file đơn có dung lượng đến `Upload:MaxStorageBytes` (mặc định mới **250 GiB**) lên cả S3, Google Drive và OneDrive.
2. **G2 – Hoàn thiện khi đủ phần:** file chỉ xuất hiện trong hệ thống khi mọi phần đã lên cloud, đã kiểm tra toàn vẹn, và kích thước đúng bằng kích thước đã khai. Trước đó, người dùng khác không thấy gì.
3. **G3 – RAM server không phụ thuộc kích thước file:** không có đường xử lý nào (upload, hoàn tất, quét, tải về) đọc cả file vào RAM server. Dung lượng RAM server dùng cho một lượt truyền phải có giới hạn trên cố định (vài MiB bộ đệm), dù file 1 MiB hay 250 GiB.
4. **G4 – Không gửi lại thứ đã gửi:** rớt mạng, đóng tab hoặc tải lại trang thì người dùng có thể **tải tiếp** từ phần còn thiếu, trong thời gian phiên còn sống.
5. **G5 – Tận dụng đường truyền mà không chiếm hết:** với S3, gửi song song có giới hạn (mặc định 4 phần cùng lúc). Với Google Drive/OneDrive, gửi lần lượt (do giao thức của họ bắt buộc).
6. **G6 – Tải về không qua RAM trình duyệt:** trình duyệt tự tải file xuống đĩa như tải file thường, có thanh tiến trình của trình duyệt. Với S3 và OneDrive, dữ liệu đi thẳng từ cloud. Với Google Drive, dữ liệu đi qua server theo kiểu chuyển tiếp từng đoạn, RAM server không đổi.
7. **G7 – File quá lớn để quét virus vẫn dùng được, có kiểm soát:** áp dụng chính sách ở mục 6.
8. **G8 – Giữ nguyên đường zip cho file nhỏ:** upload ≤ 100 MiB (file đơn, nhiều file, thư mục) chạy y như hiện tại, kể cả xem trước, tìm kiếm, duyệt nội dung gói và tải từng file trong gói.
9. **G9 – Sửa B1–B4.**

## 3. Ngoài phạm vi (không làm trong spec này)

- **Nén tự thích ứng để giảm dung lượng truyền.** *(Quyết định của Claude)* Để giai đoạn sau, kèm một bản thử nghiệm riêng. Lý do: nén làm phức tạp đáng kể việc tải về (trình duyệt phải giải nén), tải tiếp, đọc theo đoạn, xem trước và hiển thị trên Google Drive/OneDrive, trong khi lợi ích với file không rõ loại là không chắc chắn. Video, ảnh, zip, docx, pdf gần như không nhỏ đi. Trong giai đoạn này, khoản tiết kiệm băng thông lớn nhất đến từ **tải tiếp** (G4).
- **Chống trùng bằng hash ("file đã có thì không cần upload").** *(Quyết định của Claude)* Không làm. Lý do: người biết hash của một file có thể "nhận" file đó mà không sở hữu nó (đây là lỗ hổng đã được biết đến ở các dịch vụ lưu trữ). Muốn chống được thì cần giao thức chứng minh sở hữu phức tạp, trong khi lợi ích nhỏ.
- **Chỉ gửi đoạn thay đổi khi upload phiên bản mới** (kiểu Dropbox). Cách này cần lưu file thành nhiều khối, mà Google Drive/OneDrive không hỗ trợ.
- Xem trước, trích văn bản và tìm kiếm nội dung bên trong file đi đường file lớn. Chỉ tìm được theo tên.
- Quét virus file lớn hơn giới hạn quét (xem mục 6 để biết lý do).
- Giới hạn băng thông theo người dùng hoặc tổ chức. Nút điều chỉnh duy nhất là số phần gửi song song.
- Tự động tải tiếp mà không cần người dùng chọn lại file sau khi tải lại trang. Trình duyệt không cho trang web tự mở lại file trên máy, trừ File System Access API vốn chỉ có ở Chrome/Edge.
- Tải tiếp phía tải về với Google Drive vượt quá những gì trình duyệt tự làm.
- Ứng dụng desktop hoặc mobile, upload chạy nền khi đã đóng trình duyệt.
- Upload file lớn lên kho `Local` (đường này vốn đã không hỗ trợ upload trực tiếp).
- Tải tiếp ở cấp **cả lô** khi upload nhiều file hoặc thư mục, sau khi đã tải lại trang (xem mục 5.1). Chỉ từng phiên file lớn mới tải tiếp được.
- Quét virus lại file `TooLargeToScan`, hoặc cho phép quản trị viên đánh dấu tay một file là "sạch".

## 4. Không được xảy ra (nếu xảy ra thì coi là thất bại dù tính năng "chạy được")

- Có bất kỳ chỗ nào trên server mà RAM dùng tăng theo kích thước file.
- Người dùng (hoặc người được chia sẻ) nhìn thấy hay tải được một file chưa hoàn tất, thiếu phần, sai kích thước, hoặc có phần bị hỏng.
- File chưa quét virus được tải về **mà không có cảnh báo**, hoặc lượt tải đó không được ghi nhật ký.
- Đường zip ≤ 100 MiB hiện có bị thay đổi hành vi.
- Server dùng một ID file do trình duyệt khai báo mà không tự xác minh (B1).
- Quota bị trừ hai lần hoặc không được hoàn lại khi phiên bị huỷ hay hết hạn.
- Tab trình duyệt bị treo vì đọc cả file vào bộ nhớ, khi upload hoặc khi tải về.

## 5. Thiết kế

### 5.1. Phân luồng: đường zip và đường file lớn

*(Quyết định của Claude)* Ngưỡng là **100 MiB**, đặt trong cấu hình `Upload:LargeFileThresholdBytes` (mặc định `104857600`). Chọn mốc này vì đó chính là nơi đường zip hiện tại dừng hoạt động.

Quy tắc phía BE tại `POST /files/upload-sessions`:

- `SizeBytes ≤ ngưỡng`: **bắt buộc** có `ArchiveKind` (`file`/`folder`/`batch`), tức hành vi hiện tại.
- `SizeBytes > ngưỡng`: **bắt buộc** `ArchiveKind = null`. Đây là đường file lớn, lưu file thô.
- Bỏ phép gán mặc định `ArchiveKind ?? "file"` ở controller. Thiếu hoặc sai so với quy tắc trên thì trả 400 kèm thông báo rõ ràng.

Quy tắc phía FE khi người dùng chọn file:

| Người dùng chọn | Đường đi |
|---|---|
| 1 file ≤ 100 MiB | Đường zip như hiện tại. |
| 1 file > 100 MiB | Đường file lớn. |
| Nhiều file hoặc thư mục, tổng ≤ 100 MiB **và** 1.000 file trở xuống | Đường zip như hiện tại (một gói). |
| Nhiều file hoặc thư mục, tổng > 100 MiB (hoặc hơn 1.000 file) | *(Quyết định của Claude)* Tạo cây thư mục trên hệ thống bằng API `POST /folders` có sẵn, sau đó upload **từng file** vào đúng thư mục. File ≤ 100 MiB đi đường zip dạng `file` (một file một gói), file > 100 MiB đi đường file lớn. Hiển thị chung một danh sách tiến trình. Số file upload cùng lúc có giới hạn (mặc định 3). |

**Trùng tên khi upload nhiều file hoặc thư mục** *(Quyết định của Claude)*:

- `POST /folders` hiện từ chối thư mục trùng tên với thư mục cùng cấp. Nếu thư mục gốc của lần upload đã tồn tại ở nơi đích, FE tạo thư mục mới tên `X (1)`, `X (2)`… (thử tăng dần đến khi `POST /folders` thành công, tối đa 100 lần). Hệ thống **không gộp** vào thư mục cũ, để không trộn lẫn file của hai lần upload. Các thư mục con được tạo mới bên trong nên không bị trùng.
- Upload một hay nhiều file rời vào thư mục đã có file cùng tên: giữ đúng hành vi hiện tại của từng đường upload, không đổi trong spec này.

**Tải lại trang giữa chừng khi upload nhiều file hoặc thư mục** *(Quyết định của Claude)*: tải tiếp ở cấp **cả lô** **không** thuộc phạm vi spec này (xem mục 3). Sau khi tải lại trang:

- File đã xong vẫn còn.
- File lớn đang dở có thể tải tiếp riêng lẻ qua mục "Upload đang dở" (mục 5.6).
- File chưa bắt đầu thì không được tự upload. Cây thư mục đã tạo vẫn giữ nguyên, người dùng tự upload bổ sung hoặc xoá đi.
- Trước khi rời trang, cảnh báo `beforeunload` phải nói rõ: *"Còn N tệp chưa được upload, nếu rời trang các tệp này sẽ không được upload."*

**Mọi điểm vào upload** trên FE đều phải dùng bộ phân luồng chung này, không được gọi thẳng `/files/upload` (đường qua server, giới hạn 100 MiB) với file lớn. Ít nhất gồm: `driveApi.uploadFiles`, `driveApi.uploadDirectFiles`, `fileApi.uploadTenantFilesApi`, `fileApi.uploadDirectTenantFilesApi`, `SharedStoreView`, `DepartmentFilesView`, `UserPortal`. Builder cần rà lại toàn bộ để không sót điểm vào nào.

### 5.2. Mở phiên upload file lớn

`POST /files/upload-sessions` (giữ endpoint, mở rộng hành vi). Với đường file lớn, ngoài các kiểm tra quyền, quota, khoá bàn giao như hiện tại, BE phải:

1. **Kiểm tra đuôi file bị cấm** bằng `UploadFileCommandValidator.IsAllowedExtension(FileName)` (sửa B3).
2. Kiểm tra `SizeBytes ≤ Upload:MaxStorageBytes` và ≤ giới hạn tối đa của nhà cung cấp đích: S3 5 TiB, Google Drive 5 TiB, OneDrive 250 GiB.
3. Kiểm tra số phiên file lớn đang mở của người dùng (trạng thái `Pending`) < `Upload:MaxActiveLargeSessionsPerUser` (mặc định **3**) *(Quyết định của Claude, để tránh một người giữ chỗ quota và dung lượng "đang upload dở" quá lâu)*.
4. Mở phiên ở nhà cung cấp **có khai báo kích thước**:
   - S3: `InitiateMultipartUpload` có bật kiểm tra toàn vẹn từng phần (xem 5.5).
   - Google Drive: gửi `X-Upload-Content-Length = SizeBytes` (sửa B2).
   - OneDrive: `createUploadSession` như hiện tại, giữ lại `expirationDateTime` mà Graph trả về.
5. **Tính kích thước phần** và trả về cho FE (thay cho `RecommendedChunkSizeBytes` cố định 3,2 MB):
   - S3: `partSize = max(8 MiB, làm tròn lên bội số của 1 MiB(ceil(SizeBytes / 9000)))`. Như vậy số phần luôn ≤ 9.000, chừa khoảng an toàn so với 10.000. File 100 GiB ra khoảng 12 MiB một phần.
   - Google Drive: bội số của 256 KiB. Mặc định **16 MiB**.
   - OneDrive: bội số của 320 KiB và nhỏ hơn 60 MiB mỗi lần gửi. Mặc định **10 MiB** (= 32 × 320 KiB).
   - `partSize` được lưu vào phiên. Mọi lần tải tiếp đều dùng đúng giá trị này.
6. Lưu phiên với các trường mới (mục 5.8) và trả về:

```jsonc
{
  "sessionId": "…", "fileId": "…", "documentVersion": 1,
  "protocol": "S3Multipart" | "ResumableUri",
  "directUploadUrl": "…" /* chỉ với Google/OneDrive */,
  "partSizeBytes": 12582912,
  "totalParts": 8534          /* chỉ với S3 */,
  "maxConcurrency": 4         /* 1 với Google/OneDrive */,
  "idleExpiresAt": "…", "absoluteExpiresAt": "…",
  "reservedBytes": 107374182400
}
```

URL phiên resumable của Google/OneDrive là **một dạng chìa khoá**: ai có URL là ghi được vào phiên đó. URL này không được ghi vào log, không được trả cho người nào khác ngoài chủ phiên, và không xuất hiện trong thông báo lỗi.

### 5.3. Gửi các phần

**S3** (song song có giới hạn):

- FE xin link ký sẵn theo **lô**: `POST /files/upload-sessions/{id}/parts/urls` với `{ "partNumbers": [1..N] }`, tối đa 50 số một lần. Endpoint một-phần cũ vẫn giữ để tương thích. Mỗi link sống 10 phút như hiện tại.
- FE chạy tối đa `maxConcurrency` phần cùng lúc (mặc định `Upload:S3PartConcurrency = 4`). Mỗi phần đọc bằng `file.slice(start, end)`, **không bao giờ** đọc cả file. RAM trình duyệt dùng cho upload xấp xỉ `maxConcurrency × partSize` (khoảng 50 MiB với file 100 GiB).
- Mỗi phần gửi kèm mã kiểm tra toàn vẹn (5.5). Phần lỗi thì thử lại tối đa 5 lần, chờ tăng dần (1s, 2s, 4s, 8s, 16s). Link hết hạn thì xin link mới. Hết số lần thử thì **tạm dừng** phiên chứ không huỷ (mục 5.6).

**Google Drive / OneDrive** (lần lượt, giao thức bắt buộc):

- FE `PUT` từng đoạn `partSize` với header `Content-Range` như hiện tại. Google trả 308 cho đoạn giữa chừng, OneDrive trả 202.
- Lỗi mạng hoặc 5xx thì hỏi nhà cung cấp xem đã nhận đến byte nào rồi gửi tiếp từ đó. Google: `PUT` rỗng với `Content-Range: bytes */{total}` và đọc header `Range`. OneDrive: `GET` vào URL phiên và đọc `nextExpectedRanges`.
- **Bỏ** việc đọc ID file từ phản hồi của đoạn cuối để gửi lên BE (xem 5.4).

**Nhà cung cấp tạm từ chối vì giới hạn của họ** *(Quyết định của Claude)*: các nhà cung cấp có giới hạn riêng không phụ thuộc hệ thống. Ví dụ Google Drive giới hạn khoảng 750 GB upload mỗi ngày cho mỗi tài khoản, và tài khoản này **dùng chung cho mọi tổ chức** trong cùng nhà cung cấp. Ngoài ra còn giới hạn tốc độ (429/403 `rateLimitExceeded`, `userRateLimitExceeded`) và hết dung lượng tài khoản. Khi gặp các lỗi này:

- FE **không huỷ** phiên mà chuyển sang trạng thái "Tạm dừng – nhà cung cấp tạm từ chối", hiện thông báo dễ hiểu và cho thử lại sau. Với lỗi tốc độ, FE tự thử lại theo `Retry-After` nếu có.
- Phiên vẫn chịu đúng vòng đời ở mục 5.6.
- BE ghi `AuditLog`/log cảnh báo để System Admin biết tài khoản cloud nào đang chạm giới hạn.

**Giữ phiên sống:** FE gọi `POST /files/upload-sessions/{id}/heartbeat` với `{ "uploadedBytes": … }` mỗi 60 giây khi đang gửi. Với S3, mỗi lần xin link cũng tính là có hoạt động. BE cập nhật `LastActivityAt` và trả về `idleExpiresAt` mới.

### 5.4. Hoàn tất

`POST /files/upload-sessions/{id}/complete`. Giữ nguyên toàn bộ khoá lease, idempotency và cơ chế đối soát hiện có. Thay đổi:

1. **Server tự xác định object, không tin trình duyệt** (sửa B1):
   - S3: server gọi `ListParts` để lấy danh sách phần và ETag/checksum **thật** trên S3, rồi so với danh sách FE gửi (nếu có). FE được phép không gửi danh sách phần. Server dùng kết quả `ListParts` để `CompleteMultipartUpload`. Cách này cũng xử lý được trường hợp trình duyệt không đọc được header `ETag` do CORS (hiện FE đang ghép ETag giả `etag-part-N` trong trường hợp này).
   - Google Drive: server tự truy vấn URL phiên đã lưu (`PUT` rỗng với `Content-Range: bytes */{total}`). Phiên đã xong thì Google trả về metadata có `id`. Server dùng `id` này làm `ObjectKey`.
   - OneDrive: server tìm item theo đường dẫn đã dùng khi tạo phiên (`ItemWithPath(key)`) để lấy `id`.
   - `ExternalCloudFileId` từ FE (nếu còn gửi) chỉ là gợi ý. Khác với kết quả server tự tìm thì từ chối hoàn tất và ghi nhật ký cảnh báo bảo mật.
2. **Kích thước phải bằng đúng** `ReservedBytes` (với đường file lớn), không chỉ ≤ (sửa B4).
3. **Soi đầu file** (mục 6.2) trước khi tạo `FileEntry`. Server đọc tối đa 64 KiB đầu bằng `IRangeObjectStorage.OpenRangeAsync`. Cả ba nhà cung cấp đã có hàm này.
4. Ghi hash toàn file của nhà cung cấp nếu có (`md5Checksum` của Google, `quickXorHash` của OneDrive, checksum tổng hợp của S3) vào `FileContentVersion.Hash`. Không tự tính hash toàn file trên server, vì làm vậy phải đọc lại toàn bộ file.
5. Với file lớn hơn `SearchIndex:MaxScanBytes`, đặt thẳng `ScanStatus = TooLargeToScan` (mục 6.1) và **không** đưa vào hàng đợi quét.

### 5.5. Toàn vẹn dữ liệu từng phần

*(Quyết định của Claude)* Mỗi phần phải được nhà cung cấp kiểm tra checksum. Phần nào hỏng trên đường truyền thì bị từ chối ngay, thay vì đến lúc hoàn tất mới phát hiện file hỏng.

- S3: mở multipart với `ChecksumAlgorithm = CRC32C` (hoặc SHA256 nếu kho S3 tương thích không hỗ trợ CRC32C). FE tính checksum của phần và gửi kèm header `x-amz-checksum-…`. Header này phải được ký vào link. Thư viện tính checksum phía FE do builder chọn, miễn là tính theo luồng và không đọc cả file.
- Google Drive / OneDrive: giao thức resumable không có checksum từng đoạn. Hai nhà cung cấp này dựa vào TLS, cộng với việc so kích thước và lấy hash toàn file lúc hoàn tất.
- Kho S3 tương thích (MinIO…) đang được dùng phải được kiểm tra xem có hỗ trợ checksum bổ sung hay không. Nếu không, builder ghi rõ vào tài liệu triển khai và chỉ dựa vào `Content-MD5` từng phần.

### 5.6. Tạm dừng, tải tiếp, huỷ

**Vòng đời phiên** *(Quyết định của Claude)*:

- Phiên bị coi là bỏ dở nếu **24 giờ** không có hoạt động (`Upload:SessionIdleTimeout`).
- Phiên sống tối đa **7 ngày** kể từ lúc mở, dù vẫn có hoạt động (`Upload:SessionMaxLifetime`). Google giữ URL phiên resumable khoảng 1 tuần.
- Với OneDrive, nếu `expirationDateTime` của Graph đến sớm hơn thì lấy mốc đó.
- Trong suốt thời gian phiên sống, **quota và dung lượng "đang upload dở" vẫn bị giữ chỗ**. Người dùng có thể huỷ để trả lại ngay.

**Endpoint mới `GET /files/upload-sessions/{id}`**: chỉ chủ phiên gọi được. Trả về trạng thái phiên, `partSizeBytes`, các mốc hết hạn, và **tiến độ thật lấy từ nhà cung cấp**: S3 dùng `ListParts` để trả danh sách số phần đã nhận, Google/OneDrive trả số byte đã nhận. FE dùng kết quả này làm nguồn chính khi tải tiếp, không tin bộ nhớ cục bộ.

**Endpoint mới `GET /files/upload-sessions?status=Pending`**: liệt kê các phiên đang dở của người dùng (tên file, kích thước, tiến độ, thời điểm hết hạn), để hiển thị mục "Upload đang dở".

**Phía FE:**

- Khi mở phiên, lưu vào IndexedDB: `sessionId`, tên file, kích thước, `lastModified`, `partSizeBytes`, và **dấu nhận dạng file** gồm SHA-256 của 1 MiB đầu và 1 MiB cuối. Truy cập IndexedDB phải bọc `try/catch` (trình duyệt riêng tư có thể chặn). Mất dữ liệu này thì vẫn tải tiếp được qua danh sách phiên từ server, chỉ là không đối chiếu sẵn được file.
- Rớt mạng: tự thử lại theo 5.3. Vẫn lỗi thì chuyển sang trạng thái "Tạm dừng", có nút "Tiếp tục".
- Người dùng bấm "Tạm dừng" hoặc "Tiếp tục" bất kỳ lúc nào.
- Đóng tab hay tải lại trang: lần sau vào trang, mục "Upload đang dở" hiện danh sách. Người dùng bấm "Tiếp tục" rồi **chọn lại file**. FE so tên, kích thước, `lastModified` và dấu nhận dạng. Khớp thì gọi `GET /files/upload-sessions/{id}` và chỉ gửi phần còn thiếu. Không khớp thì báo "Đây không phải file đang upload dở" và không gửi gì.
- Đang upload mà người dùng định đóng tab thì hiện cảnh báo của trình duyệt (`beforeunload`).
- "Huỷ" gọi `DELETE /files/upload-sessions/{id}` như hiện tại (hoàn quota, xoá dữ liệu dở trên cloud) và xoá bản ghi IndexedDB.

**Worker dọn dẹp:** `MultipartUploadRecoveryWorker` đổi điều kiện hết hạn từ `ExpiresAt <= now` sang "quá hạn không hoạt động **hoặc** quá hạn tối đa". Việc dọn object mồ côi trên S3 hiện chỉ xét upload cũ hơn 2 giờ không có phiên, cần nâng lên lớn hơn hạn tối đa của phiên, để không vô tình huỷ một phiên còn sống.

### 5.7. Tải về

**Endpoint mới `POST /files/{id}/download-link`**, xác thực bằng Bearer như mọi API khác. Body `{ "acknowledgeUnscanned": false }`. BE kiểm tra quyền đọc như `GetFileReadAccessQuery` hiện có, kiểm tra chính sách quét virus (mục 6), ghi nhật ký, rồi trả về `{ "url": "…", "expiresAt": "…", "mode": "direct" | "proxied" }`:

- **S3** (`direct`): link ký sẵn `GET` có `Content-Disposition: attachment`. *(Quyết định của Claude)* Riêng file lớn thì link sống **60 phút** (hiện chặn tối đa 10 phút). S3 chỉ kiểm tra hạn lúc bắt đầu request nên lượt tải đang chạy không bị cắt. Trình duyệt tự tải tiếp trong thời hạn link, quá hạn thì người dùng bấm tải lại.
- **OneDrive** (`direct`): dùng `@microsoft.graph.downloadUrl`. Đây là link xác thực sẵn, sống ngắn và hỗ trợ `Range`. Link chỉ được trả cho người đã qua kiểm tra quyền, không ghi vào log.
  - **Tên file khi tải về:** hiện item trên OneDrive được tạo theo đường dẫn `ObjectKey` (`objects/{tenant}/{file}/{ver}/{guid}`), nên tên item là GUID không có đuôi. Thuộc tính `download` của thẻ `<a>` bị bỏ qua khi link khác domain, nên người dùng sẽ nhận file tên GUID. *(Quyết định của Claude)* Với **phiên file lớn trên OneDrive**, item được tạo ở đường dẫn `objects/{tenant}/{file}/{ver}/{guid}/{tên-file-đã-làm-sạch}`. Thư mục `{guid}` là duy nhất cho mỗi phiên bản nên không bao giờ trùng tên. "Làm sạch" nghĩa là bỏ các ký tự OneDrive cấm (`" * : < > ? / \ |`, ký tự điều khiển, khoảng trắng hoặc dấu chấm ở cuối) và cắt ngắn để toàn đường dẫn không vượt giới hạn của OneDrive.
  - Khi người dùng **đổi tên** file lớn trên hệ thống (API đổi tên hiện có), BE đổi tên item trên OneDrive theo (Graph `PATCH name`). Việc này là cố gắng tối đa: nếu đổi tên trên OneDrive thất bại, hệ thống vẫn đổi tên trong DB và ghi một cờ để `download-link` của file đó chuyển sang chế độ `proxied` (qua server, giống Google) với `Content-Disposition` đúng tên.
  - **Việc builder phải kiểm chứng sớm**, trước khi làm phần còn lại của mục tải về: link `downloadUrl` của Graph có thật sự đặt tên file tải về theo tên item hay không. Nếu không, OneDrive cũng đi chế độ `proxied` như Google, và tiêu chí 8 áp dụng cho OneDrive giống Google.
- **Google Drive** (`proxied`): Google không có link xác thực sẵn, nên dữ liệu bắt buộc đi qua server. BE tạo một **vé tải** ngẫu nhiên (≥ 128 bit), gắn với `userId`, `fileId`, `documentVersion`, sống 5 phút để bắt đầu, và lưu dạng hash (dùng cơ chế giống `IOAuthTicketStore`). Trả về `url = /api/files/{id}/download?ticket=…`.
  - Endpoint tải nhận vé (không cần header Bearer, vì đây là điều hướng thường của trình duyệt), kiểm tra lại quyền tại thời điểm tải, rồi **chuyển tiếp từng đoạn** từ Google sang trình duyệt với bộ đệm cố định. Hỗ trợ `Range` để trình duyệt tải tiếp được.
  - Mỗi người dùng chỉ được tối đa 2 lượt tải qua server cùng lúc, mỗi tổ chức tối đa 10 *(Quyết định của Claude)*, để một người không chiếm hết băng thông server.
  - Một vé dùng được cho nhiều request `Range` của cùng một lượt tải trong vòng 24 giờ sau lần dùng đầu. Nếu chỉ cho dùng một lần thì trình duyệt không tải tiếp được.

**FE:** với file đi đường file lớn (`archiveKind == null` và kích thước > ngưỡng), bấm "Tải về" sẽ gọi `download-link` rồi cho trình duyệt **điều hướng tới URL** (tạo thẻ `<a href download>` và click), **không** dùng `axios` với `blob`. File đi đường zip giữ nguyên cách tải hiện tại.

**Sửa RAM server khi tải qua server** (sửa H9): `OneDriveStorageService.DownloadFileAsync` không được chép vào `MemoryStream`. Phải trả luồng đọc thẳng (giống cách `GoogleDriveStorageService` và `S3StorageService` đang làm). Builder rà toàn bộ `DownloadFileAsync`/`OpenRangeAsync` của mọi nhà cung cấp để chắc không còn chỗ nào đọc dồn vào RAM.

### 5.8. Thay đổi dữ liệu

`FileUploadSession`, các cột mới (cần migration):

| Cột | Kiểu | Ý nghĩa |
|---|---|---|
| `IsLargeFile` | bool | Phiên đi đường file lớn. |
| `PartSizeBytes` | int | Kích thước phần cố định cho phiên. |
| `TotalParts` | int? | Số phần (S3). |
| `LastActivityAt` | DateTimeOffset | Lần cuối có hoạt động (heartbeat hoặc xin link). |
| `AbsoluteExpiresAt` | DateTimeOffset | Hạn tối đa của phiên. |
| `ProviderSessionExpiresAt` | DateTimeOffset? | Hạn do nhà cung cấp đặt (OneDrive). |
| `ChecksumAlgorithm` | string? | Thuật toán checksum từng phần (S3). |
| `ReportedUploadedBytes` | long | Số byte FE báo đã gửi, chỉ để hiển thị, không dùng để quyết định gì. |

`ExpiresAt` hiện có tiếp tục được dùng, mang giá trị `min(LastActivityAt + idle, AbsoluteExpiresAt, ProviderSessionExpiresAt)` và được cập nhật mỗi lần có hoạt động. Nhờ vậy các truy vấn hiện có dùng `ExpiresAt` vẫn đúng.

`FileEntry` thêm cột `ProviderNameOutOfSync` (bool, mặc định `false`). Cột này được bật khi đổi tên item trên OneDrive thất bại (mục 5.7), và khi bật thì `download-link` đi chế độ `proxied`.

`FileScanStatus` thêm giá trị **`TooLargeToScan`**. Phải thêm vào **cuối** enum để không đổi giá trị số của các trạng thái cũ đã lưu trong DB. `FileEntry.ScanStatus` (dạng chuỗi) nhận thêm giá trị tương ứng.

Cài đặt cấp tổ chức: **`AllowUnscannedLargeFileDownload`** (bool, mặc định `true`). Builder đặt vào nơi đang lưu cài đặt của Tenant. Chỉ Tenant Admin sửa được. Mỗi lần đổi đều ghi `AuditLog`.

Cấu hình mới hoặc đổi mặc định (`appsettings.json`):

| Khoá | Mặc định | Ghi chú |
|---|---|---|
| `Upload:LargeFileThresholdBytes` | 104857600 (100 MiB) | Ngưỡng phân luồng. |
| `Upload:MaxStorageBytes` | 268435456000 (250 GiB) | Trước đây mặc định 50 GiB. |
| `Upload:MaxStagingBytesPerProvider` | 1099511627776 (1 TiB) | Trước đây 200 GiB, nhỏ hơn cả một file tối đa. Phải ≥ `MaxStorageBytes`, BE kiểm tra lúc khởi động. |
| `Upload:SessionIdleTimeout` | 24:00:00 | |
| `Upload:SessionMaxLifetime` | 7.00:00:00 | |
| `Upload:MaxActiveLargeSessionsPerUser` | 3 | |
| `Upload:S3PartConcurrency` | 4 | |
| `Download:LargeFileLinkLifetime` | 01:00:00 | |
| `Download:MaxProxiedPerUser` / `PerTenant` | 2 / 10 | |

### 5.9. Giao diện

- **Bảng tiến trình upload** (mới hoặc mở rộng cái hiện có): mỗi file một dòng gồm tên, kích thước, % hoàn thành, tốc độ, thời gian còn lại ước tính, trạng thái (Đang gửi / Tạm dừng / Đang hoàn tất / Xong / Lỗi), và các nút Tạm dừng, Tiếp tục, Huỷ.
- **Mục "Upload đang dở"**: hiện khi người dùng còn phiên chưa xong (lấy từ `GET /files/upload-sessions?status=Pending`). Mỗi dòng có tên file, tiến độ, hạn chót, nút "Tiếp tục (chọn lại file)" và nút "Huỷ".
- **File "Quá lớn để quét virus"** trong danh sách: có biểu tượng/nhãn cảnh báo. Bấm tải thì hiện hộp xác nhận: *"Tệp này quá lớn để quét virus. Hệ thống đã chặn các loại tệp thực thi, nhưng không thể đảm bảo tệp an toàn. Chỉ mở nếu bạn tin người gửi."* với hai nút "Tôi hiểu, tải về" và "Huỷ".
- **Cài đặt tổ chức** (Tenant Admin): thêm công tắc "Cho phép tải tệp quá lớn để quét virus (kèm cảnh báo)".
- Bố cục, màu và câu chữ chi tiết do builder quyết, theo phong cách giao diện hiện có.

## 6. Chính sách bảo mật cho file quá lớn để quét virus

### 6.1. Lý do

ClamAV không quét thực tế được file hàng chục đến hàng trăm GB: giới hạn luồng của ClamAV khoảng 4 GiB, và cấu hình hiện tại chặn ở mức < 2 GiB. Nếu giữ quy tắc "chỉ tải file đã quét sạch" thì tính năng file lớn trở nên vô dụng. Còn bỏ hẳn quy tắc thì hệ thống dễ thành nơi phát tán mã độc. *(Quyết định của Claude)* Chính sách là **cho tải nhưng có kiểm soát nhiều lớp**:

1. File có kích thước ≤ `SearchIndex:MaxScanBytes` vẫn được quét như cũ. Quản trị viên có thể nâng giới hạn này (vẫn < 2 GiB).
2. File lớn hơn giới hạn quét được gán trạng thái riêng **`TooLargeToScan`**. Trạng thái này khác "đang chờ quét" (`Pending`) và "nhiễm virus" (`Infected`), để người dùng hiểu lý do và hệ thống không thử quét lại mãi. Hiện `DocumentIndexProcessor` ném `SCAN_AWAITING_VERIFICATION` và thử lại mãi với file vượt giới hạn. Đường file lớn phải không rơi vào vòng lặp đó.
3. Hướng "chỉ quét phần đầu và phần cuối file" bị **cố ý loại bỏ**. Mã độc có thể nằm ở giữa, nên cách này tạo cảm giác an toàn giả.

### 6.2. Các lớp kiểm soát

| Lớp | Khi nào | Nội dung |
|---|---|---|
| Đuôi file | Mở phiên | Chặn các đuôi trong `BlockedExtensions` (sửa B3). |
| Soi đầu file | Hoàn tất | Server đọc ≤ 64 KiB đầu và nhận dạng theo chữ ký: PE/`MZ` (exe, dll), ELF, Mach-O, MSI/OLE có stream thực thi, script có shebang (`#!`), file `.lnk`, APK/JAR (zip có `META-INF/MANIFEST.MF` hoặc `classes.dex` ở phần đầu). Khớp thì **từ chối hoàn tất**: xoá object, hoàn quota, báo lỗi cho người dùng, ghi `AuditLog`. Danh sách chữ ký và thư viện nhận dạng do builder chọn, nhưng phải chặn **ít nhất** các nhóm trên, kể cả khi file bị đổi đuôi. |
| Soi đầu file phía FE | Trước khi mở phiên | FE kiểm tra cùng các chữ ký trên vài KB đầu để báo lỗi sớm, đỡ người dùng mất công upload 100GB rồi mới bị từ chối. Đây **chỉ** là để trải nghiệm tốt hơn, lớp phía server vẫn là lớp quyết định. |
| Công tắc tổ chức | Tải về | `AllowUnscannedLargeFileDownload = false` thì file `TooLargeToScan` không tải được. Chủ sở hữu file vẫn thấy file và vẫn xoá được. |
| Xác nhận | Tải về | `download-link` với file `TooLargeToScan` bắt buộc có `acknowledgeUnscanned = true`, nếu không thì trả 409 với mã lỗi riêng để FE hiện hộp xác nhận. |
| Nhật ký | Tải về | Mỗi lượt cấp link tải cho file `TooLargeToScan` ghi một `AuditLog` (`Action = "UnscannedLargeFileDownload"`) gồm người tải, file, phiên bản, thời điểm, IP. |
| Chia sẻ | Mọi lúc | Hiện hệ thống chỉ có chia sẻ trong nội bộ tổ chức (cho người dùng và cho Kho chung phòng ban), chưa có link công khai. *(Quyết định của Claude)* Ràng buộc cho tương lai: nếu sau này thêm link công khai ra ngoài tổ chức thì file `TooLargeToScan` **không** được chia sẻ bằng link công khai. |

### 6.3. Ai nhìn thấy và ai tải được file `TooLargeToScan`

Hiện trạng: quy tắc "chưa sạch thì không đọc được" nằm ở **lõi phân quyền**, không chỉ ở truy vấn tải về:

- `FileAccessService` (dòng 30) từ chối `FileRead` với **mọi người, kể cả chủ file**, khi phiên bản hiện tại không `VerifiedClean`.
- `FileAclQuery.ReadScopeAsync` chỉ trả về file sạch. Danh sách file của tổ chức, "được chia sẻ với tôi", chia sẻ thư mục, Kho chung phòng ban và tìm kiếm theo tên đều đi qua hàm này.
- Hiện chỉ `GetMyFiles` hiển thị file chưa sạch, và chỉ cho chủ file.

Nếu giữ nguyên thì file lớn **chỉ chủ file nhìn thấy, và chính chủ file cũng không tải được**. Điều này làm mất ý nghĩa của tính năng (ví dụ không chia sẻ được file lớn vào Kho chung).

*(Quyết định của Claude)* Áp dụng **ba trạng thái hiển thị** nhưng **khoanh vùng thay đổi** như sau:

| Trạng thái quét | Hiện trong danh sách, tìm kiếm, Kho chung, mục được chia sẻ | `FileRead` thông thường (xem trước, trích văn bản, phát trực tiếp, tải đường cũ, tải từng file trong gói) | Tải về qua `download-link` |
|---|---|---|---|
| `Clean` | Có (như hiện tại) | Có (như hiện tại) | Có |
| `TooLargeToScan` | **Có**, với mọi người có quyền đọc theo chia sẻ/phân quyền hiện có, kèm nhãn cảnh báo | **Không** | **Có**, nếu công tắc tổ chức bật **và** người dùng đã xác nhận |
| `Pending`, `Failed`, `Infected` | Không (giữ như hiện tại, riêng chủ file vẫn thấy trong "Tài liệu của tôi") | Không | Không |

Cách làm để không đụng vào các đường đọc hiện có:

- **Không** nới lỏng `FileRead`. Thêm một hành động phân quyền mới, ví dụ `FileDownloadUnscanned`. Hành động này được đánh giá bằng **cùng một bộ quyền** như `FileRead` (ai có quyền đọc file qua chia sẻ hay phân quyền thì có quyền này), nhưng chỉ chấp nhận phiên bản ở trạng thái `TooLargeToScan`. Chỉ `download-link` dùng hành động mới này. Mọi truy vấn đang dùng `FileRead` giữ nguyên.
- `FileAclQuery.ReadScopeAsync` (và các truy vấn liệt kê dựa trên nó) được mở rộng để **trả thêm** file `TooLargeToScan`, kèm cờ trạng thái để FE hiện nhãn. Đây là thay đổi duy nhất ở lõi đọc. Nó không ảnh hưởng đường zip, vì file đường zip (≤ 100 MiB, giới hạn quét gói là 100 MiB) không bao giờ rơi vào trạng thái `TooLargeToScan`, nên tiêu chí 10 vẫn giữ được.
- **Công tắc tổ chức tắt:** file vẫn **hiện** trong danh sách (để người dùng biết nó tồn tại và chủ file vẫn quản lý, xoá, di chuyển được), nhưng nút tải bị vô hiệu kèm dòng chú thích *"Tổ chức của bạn không cho phép tải tệp chưa được quét virus."* `download-link` trả 403 với mã lỗi riêng.
- Các thao tác quản lý (đổi tên, di chuyển, xoá, chia sẻ) với file `TooLargeToScan` theo đúng quyền hiện có. Chúng không đọc nội dung file nên không bị ảnh hưởng bởi trạng thái quét. Builder phải rà các thao tác này: chỗ nào đang vô tình đòi `FileRead` (và do đó đòi file sạch) thì xử lý cho đúng.
- Thay đổi này là **phần nhạy cảm bảo mật nhất** của spec. Cần có test riêng chứng minh: (a) `FileRead` vẫn từ chối file `TooLargeToScan` ở mọi đường cũ; (b) người không có quyền đọc thì không thấy và không tải được; (c) công tắc tổ chức và bước xác nhận có hiệu lực.

## 7. Tiêu chí hoàn thành

1. Upload một file 20 GiB (thử thật trên MinIO/S3 và ít nhất một trong Google Drive/OneDrive): file xuất hiện đúng kích thước. Trong suốt quá trình, RAM tiến trình server .NET không tăng quá 100 MiB so với lúc nghỉ.
2. Upload cùng file đó và **ngắt mạng ở khoảng 50%** rồi bật lại: upload tự tiếp tục. Tổng dữ liệu gửi đi ≤ kích thước file + 2 × `partSize` × `maxConcurrency`.
3. **Tải lại trang ở khoảng 50%**, vào lại, chọn lại file: upload tiếp tục từ phần còn thiếu. Chọn một file khác thì bị từ chối.
4. Không quay lại trong 24 giờ: phiên hết hạn, quota và dung lượng "đang upload dở" được hoàn lại, dữ liệu dở trên cloud bị xoá.
5. Trước khi hoàn tất, file không xuất hiện ở bất kỳ danh sách nào, kể cả với người được chia sẻ thư mục.
6. Gửi `ExternalCloudFileId` của một file khác lúc hoàn tất (Google/OneDrive): bị từ chối, có nhật ký cảnh báo.
7. Upload một file `.exe` đổi đuôi thành `.mp4`: bị từ chối lúc hoàn tất, quota được hoàn lại.
8. Tải về file 20 GiB: trình duyệt hiện tải xuống trong trình quản lý tải của nó, tab không treo. Với S3/OneDrive thì server không chuyển dữ liệu. Với Google thì RAM server không tăng quá 100 MiB.
9. File `TooLargeToScan`: tải mà không xác nhận thì bị chặn (409). Xác nhận rồi thì tải được và có `AuditLog`. Tắt công tắc tổ chức thì không tải được (403) nhưng file vẫn hiện trong danh sách. Người được chia sẻ file (hoặc thành viên phòng, nếu file nằm trong Kho chung) thấy và tải được file theo đúng các quy tắc trên. Mọi đường đọc cũ (xem trước, trích văn bản…) vẫn từ chối file này.
10. Toàn bộ test hiện có của đường zip ≤ 100 MiB vẫn chạy đúng, không phải sửa kỳ vọng.

## 8. Kiểm thử

- **Unit/integration (BE):** phân luồng theo ngưỡng; tính `partSize` (biên: đúng ngưỡng, 9.000 và 10.000 phần, giới hạn OneDrive); hoàn tất S3 bằng `ListParts` (thiếu phần, phần thừa, ETag sai); hoàn tất Google/OneDrive với ID giả mạo; kích thước lệch 1 byte; soi đầu file với từng nhóm chữ ký; vòng đời phiên (idle, tối đa, hạn của nhà cung cấp); worker không huỷ phiên còn sống; chính sách `TooLargeToScan` (công tắc, xác nhận, nhật ký); vé tải (hết hạn, sai người, sai phiên bản file, dùng lại với `Range`).
- Để test chạy nhanh, **mọi ngưỡng đều phải cấu hình được**. Test dùng ngưỡng vài KB và phần nhỏ, không cần file thật lớn.
- **FE:** bộ phân luồng; vòng thử lại và tạm dừng; đối chiếu dấu nhận dạng khi tải tiếp; đảm bảo không có lời gọi `arrayBuffer()` hay `blob` trên toàn file ở đường file lớn.
- **Thủ công:** chạy các tiêu chí 1–9 ở mục 7 với file 5–20 GiB, đo RAM server bằng `dotnet-counters` hoặc Task Manager.
- **Điều kiện để thử thủ công** *(Quyết định của Claude)*: cần một kho MinIO/S3 và **tài khoản Google Drive/OneDrive dùng để thử** (không phải tài khoản thật đang chứa dữ liệu các tổ chức), mỗi tài khoản trống ít nhất 25 GiB. Nếu chưa có tài khoản Google/OneDrive đủ dung lượng, chạy tiêu chí 1–9 đầy đủ trên MinIO, còn với Google/OneDrive thì chạy cùng kịch bản với file 2 GiB. Ghi rõ việc thu nhỏ này trong báo cáo kiểm thử.

## 9. Để builder tự quyết

- Thư viện tính checksum phía FE, cách tính dấu nhận dạng, và lược đồ IndexedDB.
- Thư viện hoặc cách nhận dạng chữ ký file phía server (miễn chặn được tối thiểu các nhóm ở 6.2).
- Cách chia nhỏ code FE (một module upload mới thay `CloudDirectUploader`, hoặc mở rộng module hiện có), miễn đường zip giữ nguyên hành vi.
- Bố cục và câu chữ chi tiết của bảng tiến trình, mục "Upload đang dở" và hộp xác nhận.
- Vị trí lưu cài đặt `AllowUnscannedLargeFileDownload` trong mô hình Tenant hiện có.
- Thứ tự triển khai. Gợi ý: (1) sửa B1–B4 và H9 vì đây là lỗi bảo mật/RAM trên đường hiện có; (2) phân luồng và upload file lớn không tải tiếp; (3) tải tiếp; (4) tải về; (5) chính sách quét virus và giao diện.
