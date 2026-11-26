# SPEC: Share File (Chia sẻ Tài liệu Nội bộ)

- **Feature Slug:** `share-file`
- **Module:** `User Portal`
- **Version:** `1.2.0`
- **Status:** `DRAFT`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ cấp quyền truy cập tài liệu đa người dùng, yêu cầu thực thi nghiêm ngặt nguyên tắc cô lập Tenant.
  - Risk Posture: `HIGH`
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal
Cho phép chủ sở hữu tệp tin (`Employee` / `User`) mở [ShareModal.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/user/components/ShareModal.tsx) để chia sẻ quyền truy cập tệp tin cho một hoặc nhiều đồng nghiệp trong cùng tổ chức qua email, với cấp độ quyền `Viewer` (chỉ xem) hoặc `Editor` (xem và chỉnh sửa).

---

## 2. Actors & Roles
- **Actor:** Chủ sở hữu tệp tin (`OwnerId == currentUserId`) không có vai trò `TenantAdmin`, bao gồm `Employee` và `DepartmentAdmin`.
- **Excluded role:** Tài khoản có bất kỳ vai trò `TenantAdmin` nào không được chia sẻ, nhận chia sẻ, quản lý danh sách người nhận hoặc truy cập mục Được chia sẻ, kể cả khi có thêm vai trò khác.
- **Unauthorized:** Người dùng chỉ có quyền Viewer không được phép chia sẻ tệp tin cho người khác.

---

## 3. Functional Requirements (EARS)
- **EARS-01 (Event-driven):** `WHEN` người dùng nhấn nút "Chia sẻ" trên tệp tin, `THEN` modal [ShareModal.tsx](file:///d:/Ky%209/DoAn_2/Cloud-DMS-FE/src/features/user/components/ShareModal.tsx) `SHALL` hiển thị với đường dẫn chia sẻ nội bộ và danh sách những người đang được cấp quyền.
- **EARS-02 (Event-driven):** `WHEN` người dùng nhấn "Sao chép liên kết", `THEN` hệ thống `SHALL` chép URL chia sẻ vào Clipboard và hiển thị thông báo toast: `"Đã sao chép liên kết chia sẻ vào bộ nhớ tạm!"`
- **EARS-03 (Event-driven):** `WHEN` người dùng chọn một hoặc nhiều người nhận, chọn quyền (`Viewer` hoặc `Editor`) và nhấn Chia sẻ, `THEN` hệ thống `SHALL` gửi từng request `POST /api/files/{id}/share` với payload hiện hữu `{ email: string, role: string, expiresAt?: string }`. Kết quả từng người nhận phải được hiển thị rõ; không thông báo thành công toàn bộ khi có lỗi.
- **EARS-04 (Unwanted):** `IF` email người được mời không thuộc tổ chức (khác Tenant) hoặc không tồn tại trên hệ thống, `THEN` hệ thống `SHALL` từ chối thao tác với lỗi: `"Người dùng không tồn tại trong tổ chức của bạn."`
- **EARS-05 (Unwanted):** `IF` người gọi cố gắng chia sẻ tệp tin mà mình không phải là chủ sở hữu, `THEN` hệ thống `SHALL` từ chối với lỗi HTTP 403: `"Chỉ chủ sở hữu tệp tin mới có quyền chia sẻ."`

---

- **EARS-06 (Unwanted - TenantAdmin exclusion):** `IF` người gửi hoặc người nhận có vai trò `TenantAdmin`, `THEN` hệ thống `SHALL` từ chối chia sẻ với HTTP 403. Quy tắc áp dụng cho tài khoản đa vai trò; TenantAdmin không được quản lý chia sẻ hoặc xem danh sách Được chia sẻ.
- **EARS-07 (State-driven - Existing grants):** `WHILE` chủ sở hữu hoặc người nhận có vai trò `TenantAdmin`, quyền chia sẻ trực tiếp/nhóm/kế thừa `SHALL NOT` cấp truy cập tài liệu cho người nhận. Giữ nguyên dữ liệu grant hiện hữu; không thay đổi quyền đọc tài liệu do chính tài khoản sở hữu hoặc chức năng quản trị metadata. Phòng ban khác nhau trong cùng Tenant không ngăn tài khoản đủ điều kiện chia sẻ.

## 4. Non-Functional Requirements (NFR)
- **NFR-SEC-01:** Bảo đảm tính cô lập Tenant: Tuyệt đối không cho phép chia sẻ tệp tin cho tài khoản thuộc Tenant khác.

### Recipient suggestions and removable labels — 2026-11-23

- **EARS-08:** `WHEN` the owner types at least one non-whitespace character, the UI SHALL request up to ten case-insensitive email substring matches after a 250 ms debounce. Prefix matches sort first. Highlight each matching substring using rendered text, never injected HTML. Ignore/cancel obsolete lookups.
- **EARS-09:** `WHEN` a suggestion is clicked or a valid full email is entered with Enter, the UI SHALL create a removable pending label, clear the draft and keep typing focus. Email comparison SHALL trim whitespace and ignore case. Reject invalid formats, duplicate pending recipients and already-shared direct recipients; existing recipients retain their permission-management controls.
- **EARS-10:** Candidate lookup SHALL resolve authenticated security context and validate same-tenant active-file ownership before returning directory data. Exclude inactive accounts, the caller and any account with a TenantAdmin role, including mixed-role accounts. Eligible recipients in another department of the same tenant remain allowed. Empty searches return no directory entries. Query length is limited to 254 characters; response exposes only ID/email/name. Rate limit is 120 requests per authenticated actor per minute per API process; responses use no-store.
- **EARS-11:** Pending labels SHALL NOT grant access until Chia sẻ is pressed. Removing a pending label SHALL NOT revoke an existing grant. One selected Viewer/Editor permission applies to that submission. The existing share endpoint SHALL revalidate every recipient; suggestions are not authorization proof.
- **EARS-12:** Multi-recipient submission SHALL call the existing single-recipient mutation sequentially. Remove successful labels, retain failed labels with per-email errors, and report the successful count. Retry SHALL submit only remaining labels. Stop scheduling further submissions when the modal unmounts or its document changes; an already-started mutation may finish. Do not overwrite a different document's UI with a stale result.
- **EARS-13:** Suggestions SHALL support arrow navigation and Enter selection. Enter without an active suggestion validates/adds the typed email, without submitting the whole form. Escape dismisses an open suggestion list before the modal. Lookup failure SHALL still permit manual entry. Loading/error/empty states, accessible label-removal controls and the existing modal focus trap SHALL remain available.
- **EARS-14:** The final Chia sẻ action MAY include a valid remaining draft email without requiring an extra Enter. Invalid drafts block submission rather than being silently dropped. Reload direct recipients after successful mutations; a failed reload reports that saving succeeded but refresh failed.

---

## 5. Data Model & Error Contract
- **Endpoint:** `POST /api/files/{id}/share`
- **Payload:** `{ email: string, role: "Viewer" | "Editor", expiresAt?: string }` per recipient.
- **Response:** existing `Result<SharedFileItemDto>` per mutation.
- **Lookup:** `GET /api/files/{id}/share-candidates?q=...` returns `Result<ShareCandidateDto[]>`, each candidate `{ id, email, name }`. No database schema change.
- **Errors:** `UserNotFoundInTenant` (400), `UnauthorizedOwner` (403).

---

## 6. Acceptance Criteria (BDD)
### Kịch bản: Chia sẻ tệp tin thành công cho đồng nghiệp
- **Given** Người dùng A sở hữu tệp tin `HopDong.pdf`.
- **When** Người dùng A nhập email của Người dùng B (`dongnghiep@company.com`) với quyền `viewer` và nhấn chia sẻ.
- **Then** Hệ thống báo thành công. Khi Người dùng B đăng nhập, tệp tin xuất hiện trong tab "Được chia sẻ với tôi" của Người dùng B.

---

## 7. AI Recommendation và Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt SPEC.md cho feature share-file.
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED.
```
- **Human Final Review Status:** `PENDING`
