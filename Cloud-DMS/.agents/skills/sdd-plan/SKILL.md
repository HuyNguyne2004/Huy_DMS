---
name: sdd-plan
description: Pha 2 SDD — tạo PLAN.md theo Clean Architecture, Architecture Profile, data flow, risk, performance và security assessment
user-invocable: true
---

# SDD Phase 2 — Architecture Planning (`/sdd-plan`)

**Output language:** All output mirrors the language of the invoking prompt. Vietnamese prompt → Vietnamese output; English prompt → English output. Canonical tokens (`PENDING HUMAN REVIEW`, `PENDING`, `APPROVED`), file paths, and CLI commands are language-invariant.

Dùng `SPEC.md` và `CONSTITUTION.md` để tạo `.sdd/features/{feature-slug}/PLAN.md`.

## Tham số

- `--feature=<feature-slug>`: Feature identifier.

> **Sửa PLAN.md đã approved mà Spec không đổi?** Dùng `/sdd-update --artifact=plan --reason="..."`. `/sdd-plan` tạo Plan từ đầu từ Spec đã approved — dùng khi Plan chưa có hoặc Spec thay đổi lớn yêu cầu lập lại Plan.

## Shared methodology contract

Đọc [AI Review Protocol](../_shared/ai-review-protocol.md), `Intent Packet`, `Methodology Profile` và `Feature Lock` của feature. Plan chỉ triển khai locked scope, không đưa deferred work vào component/task. Kế thừa depth đã chọn từ Context/Spec; Plan không tự tăng hoặc hạ `SKIP | SKETCH | DETAILED | FORMAL`. High-risk route từ Spec phải có evidence `APPROVED` trước khi plan technical work thuộc route đó.

## Architecture Profile gate (BLOCKING)

Tuân thủ [Architecture Profile Protocol](../_shared/architecture-profile-protocol.md).

1. Đọc profile, governance và repository evidence.
2. Chỉ dùng layout đã chọn: `domain/` → `usecase/` → `interface/` / `infra/` adapter.
3. Feature cần HTTP, persistence, validation, cache, async messaging hoặc runnable test/build command chưa `APPROVED` thì dừng; không sinh Plan adapter-specific.
4. Lưu `PENDING HUMAN REVIEW` recommendation nêu binding thiếu, evidence và exact follow-up.
5. Profile/evidence mâu thuẫn thì Human reviewer có thẩm quyền phải quyết định trước Plan.

## Performance & Security Gate (MANDATORY)

Sau khi Architecture Profile gate `PASSED` và trước khi finalize Plan, mọi component/data flow phải được cross-check với 4 skill audit chuyên biệt. **Gate này là read-only analysis** — không ghi file ngoài PLAN.md, không sửa code; chỉ ghi finding vào Plan.

### 4 skill tham chiếu

| Skill | Phạm vi áp dụng | Rule codes tham chiếu |
| :--- | :--- | :--- |
| [`/efcore-performance-reviewer`](../efcore-performance-reviewer/SKILL.md) | Mọi Handler/Service/Reader dùng EF Core trong `Application/Features/` | `[N+1]` `[ROUNDTRIP]` `[CAS]` `[PAGE]` `[PROJ]` `[IO]` `[ARCH]` |
| [`/api-security-auditor`](../api-security-auditor/SKILL.md) | API boundary, controller, interface adapter | `[A01]`–`[A10]` OWASP, `[SEC-01]` `[SEC-02]` |
| [`/sql-performance-tuner`](../sql-performance-tuner/SKILL.md) | Persistence adapter trong `infra/` | `[ARCH-01]` `[N+1]` `[INDEX]` `[LOCK]` `[QUERY]` `[PAGINATION]` `[PROJECTION]` |
| [`/security-audit`](../security-audit/SKILL.md) | Trust boundary, input validation, secret handling, sandboxing | Boundary-result finding, severity anchor |

### Quy trình cross-check

1. **EF Core Performance:** Với mỗi data flow có persistence call, kiểm tra 6 anti-pattern từ `/efcore-performance-reviewer` (N+1 batch, roundtrip reduction, atomic CAS, keyset pagination, LINQ JOIN projection, presigned URL). Nếu Plan thiết kế component/flow có nguy cơ vi phạm pattern, ghi `[PERF-RISK]` kèm rule code, component bị ảnh hưởng và mitigation ngay trong Plan.
2. **API Security (OWASP):** Với mỗi interface adapter/endpoint, kiểm tra OWASP A01–A10 theo `/api-security-auditor`. Đặc biệt chú ý:
   - **A01 Broken Access Control:** Ownership/tenant/role check phải nằm trong usecase, không trong controller.
   - **A03 Injection:** Input validation tại boundary, parameterized persistence.
   - **A04 Insecure Design:** Domain invariant, state transition, idempotency.
   - Ghi `[SEC-RISK]` kèm OWASP code nếu Plan chưa address.
3. **SQL/Persistence Performance:** Với mỗi infra adapter, kiểm tra layer boundary (`ARCH-01`), N+1, index gap, lock contention, pagination strategy theo `/sql-performance-tuner`. Ghi `[PERSIST-RISK]` nếu Plan thiết kế query pattern có tiềm năng performance issue.
4. **Security Boundary Analysis:** Với toàn bộ architecture, kiểm tra trust boundary, secret handling, input sanitization, PII masking theo `/security-audit`. Xác nhận:
   - Lower-trust principal và boundary đã xác định cho mọi flow có external input.
   - Secret/credential không hardcode, đúng mechanism approved.
   - Ghi `[TRUST-RISK]` nếu Plan chưa xác định rõ trust boundary.

### Output trong PLAN.md

Tạo section `## Performance & Security Assessment` trong PLAN.md với format:

```markdown
## Performance & Security Assessment

### EF Core Performance Risks
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| [N+1] | {component} | {mô tả anti-pattern tiềm ẩn} | {pattern chuẩn tham chiếu} | {REQ-XXX hoặc N/A} |

### API Security Risks (OWASP)
| OWASP | Endpoint/Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| [A01] | {adapter} | {finding} | {control đề xuất} | {REQ-XXX hoặc N/A} |

### Persistence Performance Risks
| Rule | Adapter/Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| [INDEX] | {adapter} | {finding} | {index/query strategy} | {REQ-XXX hoặc N/A} |

### Trust Boundary & Security Findings
| Boundary | Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| {boundary} | {data flow} | {finding} | {control} | {REQ-XXX hoặc N/A} |
```

Nếu component/flow không có risk nào, ghi `PASSED` kèm lý do.

### Gate decision

- Tổng `[*-RISK]` = 0 → Gate `PASSED`, tiếp tục finalize Plan.
- Có `[PERF-RISK]` hoặc `[PERSIST-RISK]` severity `CRITICAL` → Plan phải có mitigation rõ ràng hoặc `BLOCKED` để Human quyết định.
- Có `[SEC-RISK]` hoặc `[TRUST-RISK]` severity `CRITICAL`/`HIGH` → Plan `BLOCKED`; cần Human reviewer quyết định trước khi approve Plan.
- Binding chưa `APPROVED` → Ghi `CONFIGURATION GAP` theo từng skill; không sinh adapter-specific remediation.

## Các bước

1. Ghi Architecture Profile Reference, binding, evidence và command đã verified.
2. Ghi mapping `REQ-XXX` → component, data flow, ownership và file path theo Clean Architecture.
3. Vẽ data flow: Client → approved interface adapter → usecase → port → approved infra adapter → store/service; mỗi flow nêu `REQ-XXX` liên quan.
4. Ghi state-change category cho component/flow: `none`, shared/public contract, persistence schema/business-data mutation, permission/security/dependency/runtime configuration, external/irreversible side effect.
5. Ghi shared-contract impact: no impact hoặc contract ID/version, producer/consumer, owner, compatibility decision và sync-back owner.
6. Tạo `## Consistency Map`: requirement, Plan component, task expectation, exact verification command, test/trace evidence, `/sdd-sync` decision và post-code review trigger.
7. Dùng estimated effort chỉ để nhận diện task candidate quá lớn; estimate không tự cho phép dispatch, retry hoặc approval.
8. **Chạy Performance & Security Gate** — cross-check mọi component/flow với 4 skill audit, ghi finding vào `## Performance & Security Assessment`.
9. Đánh giá risk về security, concurrency, performance, migration và rollback — **tích hợp finding từ bước 8** vào risk table. Risk từ Performance & Security Gate được merge, không duplicate.
10. Ghi **Questions for Human reviewer** — xem mục bên dưới. Bao gồm cả question phát sinh từ Performance & Security Gate nếu có.
11. Kiểm tra DoD và tạo recommendation.

## Questions for Human reviewer — bắt buộc trong PLAN.md

`PLAN.md` phải có section `## Questions for Human reviewer` liệt kê những điểm Spec còn mơ hồ mà planning phát hiện. Đây là giá trị cốt lõi của pha Plan: AI đọc Spec và báo cáo những gì nó phải assume để lập plan.

**Format từng câu hỏi:**

```markdown
### Q1: <Tên vấn đề ngắn gọn>
- **Điều chưa rõ**: <Spec nói gì (hoặc không nói gì) khiến plan phải assume>
- **Assumption hiện tại**: <Nếu không được clarify, plan sẽ dùng assumption này>
- **Ảnh hưởng nếu assumption sai**: <Component hoặc behavior nào bị thay đổi>
- **Câu hỏi cụ thể**: <Câu hỏi Yes/No hoặc cần giá trị cụ thể>
```

Nếu sau khi đọc Spec kỹ AI không có câu hỏi nào, phải **chủ động hỏi lại**: "Tôi đã assume những điều sau — chúng có đúng không?" rồi liệt kê assumption. Không có câu hỏi không có nghĩa Spec hoàn hảo; thường có nghĩa assumption ẩn chưa được surface.

## PLAN.md phải có

- **Architectural Approach** — pattern, design pattern, lý do chọn.
- **REQ-to-Component Mapping** — mọi `REQ-XXX` có component/data flow rõ ràng.
- **Components** — tên, trách nhiệm, interface, file path theo layer.
- **Data Flow** — user input → processing → storage → response, gắn `REQ-XXX`.
- **State-change classification** — category và checkpoint need cho từng flow có state change.
- **Shared-contract impact** — owner, compatibility, consumer và sync-back responsibility khi applicable.
- **Consistency Map** — requirement, Plan, expected task, exact command, trace/test/sync evidence và post-code review trigger.
- **Performance & Security Assessment** — bảng risk từ 4 skill audit (EF Core, OWASP, SQL/persistence, trust boundary).
- **Dependencies** — thứ tự implement, external dep.
- **Risks & Mitigations** — ít nhất 3 rủi ro kỹ thuật với mitigation, tích hợp finding từ Performance & Security Gate.
- **Questions for Human reviewer** — xem trên.

## DoD

- [ ] Depth từ Methodology Profile được giữ nguyên; deferred scope không vào Plan.
- [ ] Boundary và dependency direction rõ ràng.
- [ ] Mỗi `REQ-XXX` có component, data flow hoặc disposition rõ ràng.
- [ ] Component có trách nhiệm, layer và path cụ thể.
- [ ] Data flow chỉ dùng approved adapter.
- [ ] State-change category và checkpoint requirement đã phân loại cho mọi flow/task candidate.
- [ ] Shared contract impact và compatibility/sync-back owner đã ghi khi applicable.
- [ ] Consistency Map liên kết requirement, Plan, expected task, exact command, trace/test/sync evidence và post-code review trigger.
- [ ] **Performance & Security Gate đã chạy:** mọi component/flow đã cross-check với `/efcore-performance-reviewer`, `/api-security-auditor`, `/sql-performance-tuner` và `/security-audit`.
- [ ] **Section `Performance & Security Assessment` có đầy đủ** 4 bảng risk hoặc `PASSED` cho từng category.
- [ ] Không có `[*-RISK]` severity `CRITICAL`/`HIGH` chưa có mitigation hoặc Human decision.
- [ ] Có ít nhất ba risk và mitigation (bao gồm risk từ performance/security gate).
- [ ] Section "Questions for Human reviewer" có ít nhất 1 câu hỏi hoặc ghi rõ "Không có câu hỏi mở — assumption: [danh sách]".
- [ ] Technical question/assumption được nêu hoặc đã approved.

## AI Recommendation và Human Final Review

Sau khi tạo/sửa `PLAN.md`, lưu canonical recommendation gồm locked scope, inherited depth, architecture option, `REQ-XXX` mapping, dependency direction, state-change/checkpoint, shared-contract impact, **performance & security assessment summary** (số `[*-RISK]` theo severity, gate decision), risk, mitigation, decision kỹ thuật mở, delivery validation/post-code review trigger và requirement bị ảnh hưởng. Human review giữ `PENDING`; task decomposition/execution cần `APPROVED`. Agent phải dừng, không self-approve.

## Hướng dẫn sử dụng
- **Khi dùng:** Lập technical Plan từ locked Spec khi bindings and exact commands are resolved.
- **Không dùng:** Không dùng để plan deferred scope, invent adapters/commands, or execute tasks.
- **Input:** Bắt buộc `--feature`; reject unresolved HTTP/persistence/validation/test bindings and unapproved high-risk route.
- **Điều kiện trước:** Context/Spec reviews approved, Feature Lock active, Architecture Profile evidence and exact command approved.
- **Evidence:** `PLAN.md` mapping, data flow, consistency map, state-change/checkpoint, **performance & security assessment**, risks, questions and recommendation.
- **Dừng khi:** Missing/conflicting binding, unresolved Human question, deferred scope leakage, required review absent, **hoặc Performance & Security Gate có `CRITICAL`/`HIGH` finding chưa resolve**.
- **Human quyết định:** Human approves architecture, risk, open assumptions và **performance/security risk acceptance**; plan approval does not grant task execution.
- **Lệnh tiếp theo:** `/sdd-review --feature=<feature-slug> --artifact=plan --status=APPROVED ...`, then `/sdd-tasks --feature=<feature-slug>`.
- **Ví dụ:** `/sdd-plan --feature=feat-orders` stops rather than inventing a persistence adapter when DB binding is unresolved.

## Completion output

Dùng [Completion output contract](../_shared/ai-review-protocol.md#completion-output-contract). Plan hoàn chỉnh nhưng review `PENDING` chọn `Human decision required`; Human reviewer có thẩm quyền ghi decision, reviewer identity và Follow-up không phải placeholder bằng `/sdd-review --feature=<feature-slug> --artifact=plan --status=<APPROVED|REVISE|REJECTED> --decision="<human decision>" --reviewer="<authorized human reviewer>" --follow-up="<exact next command or required action>"`. `continue` chỉ sau Plan `APPROVED`: `/sdd-tasks --feature=<feature-slug>`. Missing binding/exact command, conflicting evidence, unresolved Human question hoặc **unresolved Performance & Security Gate `CRITICAL`/`HIGH`** là `BLOCKED`; nêu profile evidence và không sinh task adapter-specific.
