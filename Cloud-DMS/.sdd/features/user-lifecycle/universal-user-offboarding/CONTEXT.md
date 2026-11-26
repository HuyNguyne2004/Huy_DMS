# SDD Phase 0: Context Discovery — Universal User Offboarding & Data Handover (Quy trình Vô hiệu hóa Phân cấp & Bàn giao Tài sản số Toàn hệ thống)

- **Module:** `UserLifecycle`
- **Feature Slug:** `universal-user-offboarding`
- **Version:** `1.0.0`
- **Scope:** Khung kiến trúc và quy trình quản trị dùng chung cho toàn hệ thống để vô hiệu hóa tài khoản (Offboarding), thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), bàn giao trọn vẹn tài sản số (Files & Folders) và bảo toàn hạn mức lưu trữ (Quota Preservation) theo mô hình phân cấp quản trị: SystemAdmin -> TenantAdmin, TenantAdmin -> DepartmentAdmin, và TenantAdmin / DepartmentAdmin -> Employee.
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

- **WHAT (Hệ thống cần làm gì ở góc độ người dùng/nghiệp vụ):**
  Cung cấp cho hệ sinh thái Cloud-DMS một **Cơ chế Vô hiệu hóa Phân cấp & Bàn giao Tài sản số Toàn diện (Universal Hierarchical Offboarding & Data Handover Framework)** dùng chung cho mọi vai trò trong tổ chức, không bó buộc trong một vai trò đơn lẻ, tuân thủ nguyên tắc quản trị phân quyền (Hierarchical Governance):
  1. **Cấp 1 — Quản trị Hệ thống (System-Level Offboarding):** Khi một Quản trị viên Tổ chức (`TenantAdmin`) nghỉ việc hoặc chuyển giao, Quản trị viên Toàn hệ thống (`SystemAdmin`) thực hiện khóa tài khoản, thu hồi quyền hạn và bàn giao toàn bộ kho tài liệu của TenantAdmin cho một TenantAdmin mới hoặc SystemAdmin trực tiếp tiếp quản.
  2. **Cấp 2 — Quản trị Tổ chức (Tenant-Level Offboarding):** Khi một Trưởng phòng (`DepartmentAdmin`) nghỉ việc, Quản trị viên Tổ chức (`TenantAdmin`) thực hiện khóa tài khoản, thu hồi quyền tức thì và bàn giao toàn bộ tài sản số cho: (a) Trưởng phòng mới kế nhiệm; (b) TenantAdmin tạm giữ (phòng ban khuyết Lead); hoặc (c) Thăng chức nhân sự trong phòng ban lên làm Trưởng phòng mới.
  3. **Cấp 3 — Quản trị Phòng ban / Nhân sự (Department/Employee-Level Offboarding):** Khi một Nhân viên (`Employee`) nghỉ việc, Quản trị viên Tổ chức (`TenantAdmin`) hoặc Trưởng phòng ban trực tiếp (`DepartmentAdmin`) thực hiện khóa tài khoản, thu hồi hạn mức cá nhân về quỹ phòng ban và bàn giao toàn bộ tài liệu công việc cho một đồng nghiệp khác trong cùng phòng ban hoặc cho Trưởng phòng nắm giữ.
  4. **Ba trụ cột kỹ thuật bất biến dùng chung (Universal Core Pillars):**
     - **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):** Khóa tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion`) để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành (độ trễ 0 giây), thu hồi toàn bộ Refresh Tokens và hủy các mã mời chưa sử dụng.
     - **Bàn giao trọn vẹn tài sản số (Comprehensive Data Handover):** Đổi quyền sở hữu (`OwnerId`) của toàn bộ tệp tin (`FileEntry`) và cây thư mục (`Folder`) sang cho Người tiếp nhận (`TargetUser`); gom gọn vào Thư mục Bàn giao chuẩn hóa: `[Bàn giao] {Họ tên} - {yyyy-MM-dd}` để không làm xáo trộn kho riêng của người nhận.
     - **Bảo toàn hạn mức lưu trữ (Zero Quota Leakage):** Thu hồi hạn mức cá nhân về quỹ tương ứng theo cấp bậc (Tenant Quota hoặc Department Quota); điều chuyển dung lượng đã sử dụng (`UsedBytes`) an toàn; tự động hủy (`Abort`) toàn bộ phiên upload dở dang (`FileUploadSession`) và giải phóng `QuotaReservation`.

- **WHY (Tại sao cần tính năng này):**
  - **Loại bỏ trùng lặp mã & Phân mảnh kiến trúc (DRY & Architectural Consistency):** Nghiệp vụ dọn session, thu hồi token, tạo thư mục bàn giao, duyệt đệ quy cây thư mục đổi `OwnerId` là giống nhau 100% ở mọi cấp độ. Cần một Core Engine chung để tái sử dụng toàn bộ thuật toán này, tránh việc mỗi role lại viết một logic bàn giao rời rạc.
  - **Bảo mật và Ngăn chặn Thất thoát Dữ liệu (Zero-Day Revocation & Asset Preservation):** Ngăn chặn triệt để nguy cơ nhân sự sắp nghỉ việc dùng Access Token cũ để tải trộm dữ liệu mật; đảm bảo không có bất kỳ tệp tin nào bị "mồ côi" (Orphaned Files) khi tài khoản bị vô hiệu hóa.
  - **Tính liên tục trong vận hành (Business Continuity):** Mọi vị trí từ Nhân viên, Trưởng phòng cho đến Quản trị viên Tenant khi nghỉ việc đều có quy trình bàn giao tài sản số và phân quyền kế nhiệm rõ ràng, giúp công việc của tổ chức không bị gián đoạn.
  - **Tuân thủ Kiểm toán & Minh bạch Trách nhiệm (Audit Compliance):** Ghi nhận đầy đủ `AuditLog` chi tiết cho từng hành vi bàn giao: Ai thao tác, đối tượng nghỉ việc là ai, người nhận là ai, bao nhiêu files, dung lượng bao nhiêu.

- **Definition of Done (DoD của Pha 0):**
  - Xác lập Ma trận Phân cấp Quản trị (Hierarchical Governance Matrix) rõ ràng cho cả 3 cấp độ: System, Tenant, Department/Employee.
  - Định nghĩa rõ các ranh giới cô lập Multi-Tenant và nguyên tắc kế thừa vai trò (Role Promotion / Succession).
  - Thống nhất cơ chế bảo toàn Quota (Quota Conservation) theo từng tầng quỹ (Tenant Quota vs Department Quota).
  - Thu thập đầy đủ Domain Glossary và giải quyết triệt để các câu hỏi mở (Open Questions).

- **Decision Owner:** Product Owner & Tech Lead (`@architecture-team`).

---

## 2. Business Context & User Pain Points

| Vấn đề / Nỗi đau (User Pain) | Kỳ vọng giải quyết (Desired Behavior) |
| :--- | :--- |
| **Logic bàn giao bị phân mảnh:** Mỗi khi phát triển offboard cho một vai trò lại phải viết lại toàn bộ mã kiểm tra token, đổi owner file, tạo folder bàn giao, gây trùng lặp và thiếu nhất quán | **Khung bàn giao dùng chung (Universal Handover Framework):** Đóng gói toàn bộ logic kỹ thuật cốt lõi (thu hồi token, chuyển cây thư mục, dọn session, gom folder) thành một Core Engine dùng chung cho toàn hệ thống. |
| **TenantAdmin nghỉ việc không có ai xử lý:** Trước đây chỉ có quy trình cho Trưởng phòng nghỉ việc; khi TenantAdmin (chủ tổ chức) rời đi, dữ liệu của TenantAdmin bị kẹt lại và không có cơ chế chuyển giao quyền lực cấp Tenant | **System-Level Offboarding:** SystemAdmin có thẩm quyền can thiệp vào Tenant để khóa tài khoản TenantAdmin cũ và bàn giao toàn bộ kho dữ liệu cùng quyền quản trị Tenant cho TenantAdmin mới kế nhiệm. |
| **Nhân viên (Employee) nghỉ việc bị bỏ quên:** Khi một nhân viên nghỉ việc, dữ liệu cá nhân bị treo, Quota cá nhân không được hoàn trả về phòng ban, gây lãng phí tài nguyên | **Employee-Level Offboarding:** Cho phép TenantAdmin hoặc Trưởng phòng trực tiếp offboard nhân viên, gom file bàn giao cho đồng nghiệp trong phòng và thu hồi 100% Quota về Quỹ phòng ban. |
| **Tràn đĩa hoặc sai lệch hạn mức khi bàn giao:** Khi chuyển hàng chục GB file từ người cũ sang người mới, người mới bị quá tải hạn mức và bị chặn tải file | **Cơ chế Bảo toàn Quota nguyên trạng (Zero Quota Leakage):** Khi bàn giao, dung lượng sử dụng (`UsedBytes`) được chuyển đi kèm với việc điều chỉnh hạn mức Quota tương ứng từ Quỹ phòng ban/tổ chức, đảm bảo tổng Quota toàn hệ thống không bao giờ sai lệch. |
| **Rò rỉ dữ liệu qua Access Token còn hạn:** Tài khoản bị khóa trong DB nhưng Access Token còn hạn 15-60 phút vẫn gửi request tải file thành công | **Ngắt quyền tức thì (Zero-Day Revocation):** Tăng `AuthorizationVersion` trong cùng giao dịch khóa tài khoản, ép Middleware từ chối request ngay lập tức trong vòng 0 giây. |

---

## 3. Domain Glossary (Thuật ngữ Nghiệp vụ)

- **Universal Offboarding (Vô hiệu hóa Toàn hệ thống):** Khung quy trình chuẩn áp dụng cho bất kỳ tài khoản người dùng nào rời khỏi vai trò hiện tại trong hệ sinh thái Cloud-DMS.
- **Hierarchical Governance (Quản trị Phân cấp):** Nguyên tắc phân quyền quản trị: Cấp trên quản lý và thực hiện bàn giao cho cấp dưới trực tiếp:
  - `SystemAdmin` quản trị `TenantAdmin`.
  - `TenantAdmin` quản trị `DepartmentAdmin` và `Employee` trong Tenant.
  - `DepartmentAdmin` quản trị `Employee` thuộc phòng ban của mình.
- **Offboarded User (Người nghỉ việc):** Tài khoản bị vô hiệu hóa (`IsActive = false`) và tách khỏi vai trò hiện tại.
- **Target User / Successor (Người tiếp nhận bàn giao):** Người dùng nhận bàn giao quyền sở hữu tài sản số và/hoặc quyền quản trị kế nhiệm.
- **Handover Container Folder (Thư mục Bàn giao):** Thư mục cô lập chuẩn hóa `[Bàn giao] {Họ tên} - {yyyy-MM-dd}` được tạo trong kho người nhận để chứa toàn bộ dữ liệu bàn giao.
- **Zero-Day Access Revocation:** Cơ chế an ninh nâng `AuthorizationVersion` kết hợp xóa Refresh Tokens và hủy upload sessions để triệt tiêu phiên làm việc cũ ngay lập tức.
- **Zero Quota Leakage (Bảo toàn Hạn mức):** Định luật bảo toàn dung lượng lưu trữ: `Tổng Quota = Tổng Đã Dùng + Tổng Khả Dụng`; không một byte nào bị thất thoát hoặc tự sinh ra sau bàn giao.
- **In-flight Upload Cleanup:** Cơ chế tự động hủy bỏ các phiên upload đang dở dang (`FileUploadSession: Pending/InProgress -> Aborted`) và hoàn trả dung lượng giữ chỗ (`QuotaReservation -> Released`).

---

## 4. Ma trận Phân cấp Quản trị (Hierarchical Governance Matrix)

| Cấp độ | Actor (Người thực hiện) | Target bị Offboard | Đối tượng tiếp nhận khả dĩ (`TargetUser`) | Ranh giới Multi-Tenant | Tác động Vai trò (Role Impact) | Tác động Quota |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Cấp 1: System Level** | `SystemAdmin` | `TenantAdmin` | - TenantAdmin Mới (mời qua Email hoặc có sẵn).<br/>- SystemAdmin tạm giữ dữ liệu Tenant. | Thao tác từ ngoài vào Tenant cụ thể (`Cross-Tenant Authority`). | - Gỡ vai trò `TenantAdmin` người cũ.<br/>- Gán vai trò `TenantAdmin` cho người mới. | Quota điều chuyển ở cấp Quỹ Tổ chức (`Tenant.StorageQuotaBytes`). |
| **Cấp 2: Tenant Level** | `TenantAdmin` | `DepartmentAdmin` | - DepartmentAdmin Mới (mời Email).<br/>- TenantAdmin tạm giữ (khuyết Lead).<br/>- Nhân viên cùng phòng được thăng chức. | Bắt buộc **cùng `TenantId`** (nghiêm cấm vượt ranh giới). | - Gỡ vai trò `DepartmentAdmin` người cũ.<br/>- Thăng chức nhân viên lên `DepartmentAdmin` (gỡ role cũ). | Quota điều chuyển ở cấp Quỹ Phòng ban (`Department.StorageQuotaBytes`). |
| **Cấp 3: Department / User Level** | `TenantAdmin` hoặc `DepartmentAdmin` trực tiếp | `Employee` (Nhân viên) | - Đồng nghiệp trong cùng phòng ban.<br/>- Trưởng phòng (`DepartmentAdmin`). | Bắt buộc **cùng `TenantId` & cùng `DepartmentId`**. | - Tài khoản nhân viên cũ bị khóa.<br/>- Người nhận **giữ nguyên vai trò**, chỉ nhận thêm tài liệu. | Quota cá nhân người cũ hoàn trả 100% về Quỹ Phòng ban. |

---

## 5. Boundaries & Exclusions (Ranh giới & Phạm vi loại trừ)

### Trong phạm vi (In-Scope)
- **Kiến trúc lõi tái sử dụng (Core Reusable Handover Engine):**
  - Xử lý kỹ thuật ngắt quyền tức thì (Zero-Day Revocation): khóa user, tăng `AuthorizationVersion`, xóa refresh tokens, hủy upload sessions và quota reservations.
  - Xử lý bàn giao cây thư mục và tệp tin: tạo Thư mục Bàn giao, duyệt đệ quy cây thư mục con theo batch (chống N+1), chuyển `OwnerId`, bảo lưu liên kết chia sẻ nội bộ.
  - Thu hồi các liên kết chia sẻ tệp mà người khác đã cấp cho người nghỉ việc.
- **Hỗ trợ 3 luồng nghiệp vụ tương ứng 3 cấp quyền:**
  - Luồng cho `SystemAdmin` offboard `TenantAdmin`.
  - Luồng cho `TenantAdmin` offboard `DepartmentAdmin` (hỗ trợ kế nhiệm, tạm giữ hoặc thăng chức nội bộ).
  - Luồng cho `TenantAdmin` / `DepartmentAdmin` offboard `Employee`.
- **Bảo toàn Quota:**
  - Hạn mức cá nhân của người cũ được hoàn trả về Quỹ tương ứng (Quỹ Tenant nếu là TenantAdmin, Quỹ Phòng ban nếu là DeptAdmin/Employee).
  - Dung lượng file thực tế chuyển sang người nhận đi kèm với hạn mức được kế thừa hoặc bù đắp tương ứng.
- **Kiểm toán (Audit Trail):** Bản ghi `AuditLog` chuẩn hóa cho toàn bộ hành vi offboard ở mọi cấp bậc.

### Loại trừ (Out-of-Scope)
- Xóa vĩnh viễn tệp tin vật lý trên Storage Provider (S3/GDrive/Local) — tất cả tệp tin được bảo toàn và chuyển giao quyền sở hữu.
- Xóa vật lý bản ghi tài khoản khỏi CSDL (Database Hard-Delete) — áp dụng Soft-Delete (`IsActive = false`) để bảo đảm lịch sử kiểm toán.
- Bàn giao dữ liệu xuyên Tenant ở cấp độ Tenant/Department/User — Nhân viên hoặc Trưởng phòng tuyệt đối không thể bàn giao dữ liệu sang Tenant khác.
- Các thủ tục hành chính nhân sự ngoài phần mềm DMS (hợp đồng lao động, bảo hiểm, lương bổng).

---

## 6. Business Rules & Edge Cases (Quy tắc Nghiệp vụ & Điều kiện Biên)

1. **Ràng buộc Phân cấp Thẩm quyền (BR-HIERARCHY-AUTH):**
   - Chỉ cấp trên có thẩm quyền mới được offboard cấp dưới.
   - Nhân viên không thể tự offboard chính mình hoặc offboard đồng nghiệp.
   - Trưởng phòng không thể offboard TenantAdmin hoặc offboard nhân viên phòng ban khác.
2. **Không tự bàn giao cho chính mình (BR-NO-SELF-HANDOVER):**
   - Tài khoản bị offboard không thể đồng thời là người tiếp nhận (`OffboardedUserId != TargetUserId`).
3. **Người tiếp nhận phải hợp lệ và đang hoạt động (BR-TARGET-VALID):**
   - Nếu chọn người tiếp nhận có sẵn: tài khoản phải tồn tại, đang hoạt động (`IsActive = true`) và thuộc đúng phân vùng thẩm quyền (cùng Tenant, cùng Department nếu là cấp nhân viên).
   - Nếu chọn mời qua Email: Email chưa từng tồn tại hoặc chỉ thuộc về tài khoản đã bị xóa mềm.
4. **Bảo toàn Quota Không Rò rỉ (BR-ZERO-QUOTA-LEAK):**
   - Mọi byte dung lượng thu hồi phải được hoàn trả chính xác về Quỹ quản lý trực tiếp (Quỹ Tenant hoặc Quỹ Phòng ban).
   - `Dung lượng Khả dụng Mới = Dung lượng Khả dụng Cũ + Quota Thu hồi`.
5. **Dọn dẹp phiên tải dở dang (BR-ABORT-INFLIGHT):**
   - Tự động hủy (`Abort`) toàn bộ `FileUploadSession` đang `Pending` hoặc `InProgress`, đưa `QuotaReservation` về 0 để tránh giữ quota ảo.
6. **Bảo lưu liên kết chia sẻ nội bộ (BR-PRESERVE-SHARES):**
   - Các bản ghi `FileShare` mà người nghỉ việc đã chia sẻ cho đồng nghiệp vẫn giữ nguyên quyền truy cập để công việc nội bộ không bị gián đoạn.
   - Thu hồi toàn bộ quyền truy cập của người nghỉ việc đối với các tệp tin người khác chia sẻ cho họ.
7. **Xử lý Khối lượng Dữ liệu lớn (BR-VOLUME-STRATEGY):**
   - Với số file <= 500: xử lý đồng bộ trong Database Transaction duy nhất (<= 2000ms).
   - Với số file > 500: Khóa tài khoản & ngắt quyền thực thi tức thì (0 delay), quá trình di chuyển file chạy nền có cơ chế idempotency.

---

## 7. Methodology Profile

- **Spec Depth Baseline:** `DETAILED`
- **Rationale:** Tính năng tác động trực tiếp đến an ninh toàn hệ thống (Zero-Day Revocation), quyền sở hữu tài sản số, tính toàn vẹn của dung lượng lưu trữ (Quota Conservation), và ranh giới bảo mật Multi-Tenant trên cả 3 tầng quyền (System, Tenant, Department).
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`

---

## 8. Open Questions & Disposition

| STT | Câu hỏi / Vấn đề mở | Assumption / Disposition | Trạng thái |
| :--- | :--- | :--- | :--- |
| 1 | Khi `DepartmentAdmin` offboard một `Employee`, Trưởng phòng có được quyền chỉ định nhân viên phòng khác nhận dữ liệu không? | **Tuyệt đối không.** Nhân viên nhận bàn giao bắt buộc phải thuộc cùng `DepartmentId` để chống rò rỉ dữ liệu chéo phòng ban. | `RESOLVED` |
| 2 | Khi `SystemAdmin` offboard một `TenantAdmin`, dữ liệu của TenantAdmin cũ được bàn giao cho ai? | Cho 1 trong 2 đối tượng: (1) Một `TenantAdmin` mới kế nhiệm (tạo mới qua email hoặc chỉ định); hoặc (2) Chính `SystemAdmin` tạm giữ trong kho của Tenant đó để chờ chuyển giao sau. | `RESOLVED` |
| 3 | Khi nhân viên (`Employee`) nghỉ việc, người nhận bàn giao có được thăng chức không? | **Không.** Khác với việc Trưởng phòng nghỉ việc (người nhận có thể được thăng chức lên Trưởng phòng), khi Nhân viên nghỉ việc, người nhận bàn giao chỉ tiếp nhận thêm file và Quota để xử lý công việc, vai trò vẫn giữ nguyên là `Employee`. | `RESOLVED` |
| 4 | Có nên gộp cả 3 cấp độ vào 1 Endpoint API duy nhất không? | **Không nên.** Cần chia tách các Endpoint/Command theo đúng ngữ cảnh phân quyền (`/api/admin/...` cho SystemAdmin, `/api/tenant/...` cho TenantAdmin/DeptAdmin) để bảo vệ ranh giới Multi-Tenant và áp dụng đúng Authorization Policy, nhưng phần mã xử lý dữ liệu bên dưới (Core Handover Engine) được dùng chung 100%. | `RESOLVED` |
| 5 | Các tệp tin trong Thùng rác (`IsDeleted = true`) của người nghỉ việc xử lý ra sao? | Toàn bộ tệp trong Thùng rác được chuyển quyền sở hữu sang cho người tiếp nhận để họ kiểm tra và quyết định khôi phục hoặc xóa vĩnh viễn. | `RESOLVED` |

---

## 9. Describe-back Record

- **Tóm tắt của Agent:** Ngữ cảnh nghiệp vụ của tính năng `universal-user-offboarding` định hình một khung kiến trúc thống nhất cho toàn bộ hệ sinh thái Cloud-DMS:
  1. Chuẩn hóa quy trình vô hiệu hóa tài khoản và bàn giao tài sản số theo mô hình phân cấp quản trị: SystemAdmin quản lý TenantAdmin, TenantAdmin quản lý DepartmentAdmin, và TenantAdmin/DepartmentAdmin quản lý Employee.
  2. Tách bạch rõ 3 trụ cột kỹ thuật bất biến: Zero-Day Token Revocation (khóa tức thì, auth_ver++), Data Handover (đổi owner, gom folder `[Bàn giao]...`, bảo lưu file shares), và Quota Conservation (bảo toàn 100% dung lượng, không rò rỉ).
  3. Xây dựng dịch vụ cốt lõi dùng chung (Core Handover Engine) nhưng phân định rõ ràng các cửa ngõ bảo mật (API Endpoints / CQRS Commands) theo từng cấp quyền, bảo vệ tuyệt đối ranh giới Multi-Tenant.
- **Đối chiếu:** Khớp 100% với nguyên tắc Clean Architecture, DDD, bảo toàn Quota và bảo mật Multi-Tenant của dự án Cloud-DMS.

---

## 10. AI Recommendation và Human Final Review

### AI Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Đề xuất:** Phê duyệt bản ngữ cảnh Phase 0 cho tính năng `universal-user-offboarding` thuộc module độc lập `UserLifecycle`. Khung kiến trúc này chuẩn hóa nghiệp vụ offboard và bàn giao dữ liệu số cho toàn bộ các vai trò (SystemAdmin, TenantAdmin, DepartmentAdmin, Employee) mà không làm phá vỡ ranh giới bảo mật Multi-Tenancy.

### Human Final Review
- **Status:** `PENDING`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** PENDING HUMAN REVIEW
- **Reviewed At:** 
- **Notes / Adjustments:** 

