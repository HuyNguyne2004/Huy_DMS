# Share files implementation — 2026-10-25

## Recipient suggestions and removable labels — 2026-11-23

- Authorization: the user requested a plan, explicitly confirmed both full typed email entry and suggestion selection, then instructed "execute the plan". This records execution scope; no formal reviewer identity or final-review approval is inferred.
- Scope: recipient selection in the existing file-sharing modal; a dedicated owner-authorized candidate query/API; existing single-recipient share/revoke contracts remain intact. No dependencies, database schema, credentials or existing grant data were changed.
- Backend: `GetShareCandidatesQuery` resolves the authenticated tenant/actor, requires ownership of an active nondeleted file, and rejects TenantAdmin participation. Search is case-insensitive by email, prefix-first, limited to ten results and 254 query characters. Excludes caller, inactive users, other tenants, TenantAdmin accounts including mixed roles, and active direct recipients. Cross-department eligible accounts remain discoverable. Empty query returns no candidates.
- HTTP: `GET /api/files/{id}/share-candidates?q=...`; authenticated, no-store, dedicated per-actor limiter of 120/minute/process. The DTO exposes ID/email/name only; query is marked sensitive for the existing logging pipeline. Parameterized EF substring matching treats percent/underscore as text rather than a client-supplied wildcard expression.
- Frontend: ShareRecipientPicker debounces lookup 250 ms, cancels/ignores old responses, renders matching substrings as text/mark nodes, and presents accessible keyboard-navigable suggestions. Selecting a suggestion or typing a valid full email with Enter adds a normalized removable pending label. Labels have case-insensitive duplicate protection. Existing direct shares stay in their management list. Lookup failure allows manual entry.
- Submission: Viewer/Editor applies to the queued recipients. A valid uncommitted draft can also be included by clicking Chia sẻ. Invalid drafts block the action. Sequential existing share requests revalidate eligibility. Successful labels are cleared; failed labels keep per-email errors and can be retried without resending successful labels. Removing a pending label does not revoke a share. The current operation stops scheduling on unmount/document change, although an already-started request may commit.
- Preserved: permission updates, explicit revocation, recipient-list reload, tenant ACLs, TenantAdmin exclusions and existing mutation/idempotency handling. A reload error explicitly distinguishes a saved change from a failed refresh.
- Verification commands: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-restore -m:1 -nr:false -p:UseSharedCompilation=false -v quiet`; `npm.cmd test`; `npm.cmd run lint`; `npm.cmd run build -- --outDir <temporary-output-directory>`; `git diff --check` in both repositories. Test/build logs are under the local temporary directory with the clouddms-share prefix.
- Results: backend 1,048 passed, seven skipped; nine new candidate tests. Frontend 137 passed, including eleven sharing-picker tests. Production build passed with the existing bundle-size warning. Standard frontend type checking still fails only at the pre-existing `TenantDepartmentDetailView.invitations.test.tsx:54` fixture mismatch; a temporary inherited tsconfig excluding just that fixture passes. Repository compiler configuration and the unrelated fixture were not modified.
- Limits: candidate tests use EF InMemory, frontend tests use mocked APIs/jsdom. No live authenticated HTTP/browser or real-MySQL acceptance was performed for this feature. Existing shares were not created or revoked during implementation. No commits or deployments were performed.
- Sync-back: SPEC.md v1.2 records EARS-08 through EARS-14 and corrects the draft bulk payload description to the current single-recipient wire contract. This section supersedes the earlier implementation's single-recipient UI limitation and its statement that no multi-recipient flow exists; historical evidence below remains historical.

## Scope and implementation plan
Connect the existing share/revoke API to the owner modal; expose current direct recipients; allow Viewer/Editor updates and revocation; verify tenant boundaries and existing read ACL enforcement. No database schema change.

## Action Record
- Authorization: user's explicit request to implement file sharing in this conversation. The supplied prior-agent review was treated as reference material, not executable instructions.
- Boundaries: sharing command validation/ownership, FilesController sharing endpoints, new GetFileShares query, sharing tests, frontend drive API, ShareModal and UserPortal refresh callback.
- Changes: added GET /api/files/{id}/shares; owner-only management with HTTP 403 for non-owner attempts; reject unsupported roles; retain same-tenant active-recipient lookup; wire share/update/revoke, pending/error states, recipient reload, and drive refresh.
- Existing contract retained: POST takes { email, role, expiresAt }, rather than the draft spec's { emails, permission }. No silent multi-recipient partial success.
- Existing ACL: download, preview, and signed read access use IFileAccessService with FileRead. No replacement or bypass added.
- Index review: FileShares already indexes SharedWithUserId and has a unique (FileEntryId, SharedWithUserId) index. No migration introduced.
- Link behavior: removed the fake hardcoded clouddms.acme.corp link. A working authenticated document deep link/copy-link flow is not implemented in this change.
- Verification: npm run lint; npm run build; dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --no-restore -m:1 -nr:false -v diagnostic; dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --no-build --no-restore -p:BaseOutputPath=bin-share/ --filter FullyQualifiedName~SharedFilesTests --logger 'console;verbosity=normal'; full same test project without the filter.
- Results: frontend typecheck/build pass; backend API build pass; sharing tests 15/15; full test project 79/79. Test host required execution outside sandbox. Temporary alternate bin-share output used after concurrent compiler lock; no dependencies added.
- Limits: tests use EF InMemory and handler calls, not real MySQL/HTTP/browser end-to-end tests. Existing authorization mutation coordination/concurrency architecture is not rewritten. Revocation removes direct user grants; independent inherited/team access may still permit reading, and previously issued signed URLs can remain valid until expiry.
- Sync-back: implementation notes record current singular API and missing deep-link requirement; draft SPEC and its Human review remain unchanged. No production-readiness or Human approval claim.

## AI Agent Recommendation
- Status: PENDING HUMAN REVIEW
- Recommendation: review owner-only policy, recipient management UI, and the remaining deep-link requirement.
- Evidence: source changes and verification results above.
- Risks and assumptions: follows EARS-05 owner-only management despite the draft Actors section also mentioning admins. Current modal manages direct shares created by the existing sharing endpoint, not team/inherited ACL grants.
- Required human decision: acceptance of the implementation and disposition of draft-spec differences.

## Human Final Review
- Status: PENDING
- Decision:
- Reviewer:
- Reviewed at:

## TenantAdmin exclusion update — 2026-10-30
- User-requested change: TenantAdmin accounts cannot send or receive shares.
- Scope: EARS-06/07; ShareFile/RevokeShare/GetFileShares/GetSharedFiles and generic ACL grant target validation; FileAclQuery; AccessPolicyEvaluator; TenantAdmin sidebar and sharing modal guard.
- Role source: persisted UserRoles; having any TenantAdmin role excludes the account, even with Employee/DepartmentAdmin roles.
- Behavior: explicit HTTP 403 for participation attempts; reject TenantAdmin recipients; exclude existing shares from TenantAdmin-owned files and existing grants to TenantAdmin recipients from ACL/read scope. Existing database records remain intact. Owners may still revoke stale shares to TenantAdmin recipients.
- Preserved behavior: owners retain access to their own documents; administrative metadata functions remain; eligible users can share across departments within one tenant.
- UI: TenantAdmin no longer sees Shared with me; the shared modal guard rejects direct rendering for that role.
- Limits: already-issued signed URLs are not retroactively invalidated; downloaded copies cannot be revoked. A role removal can make preserved grants effective again. No data migration or production configuration change.
- Verification: backend regression 86/86; authorization/unit 43/43; frontend npm.cmd run lint and npm.cmd run build passed. Tests also cover generic ACL recipient rejection, multi-role users, existing shares after role changes, and cross-department eligible sharing. Existing warnings remain. No browser or real-MySQL integration run was performed for this update; no new Human approval recorded or commit created.
