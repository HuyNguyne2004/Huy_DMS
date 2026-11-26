# Business constraints — resend correction

- Retain hierarchical/originator authorization and reject active confirmed accounts.
- Retain the 120-second resend rule and 48-hour invitation lifetime.
- Coordinate the account-version increment, identity event, and resend audit under the existing authorization mutation transaction.
- Send email only after successful coordinated persistence; no email on failed coordination.
- Eventual publication may temporarily block activation; mismatch must remain fail-closed.
- No automatic account creation/role escalation, password assignment, or activation as part of operational repair.
- Source: existing invitation feature and verified incident; correction approved by ManhNT in the incident review.
