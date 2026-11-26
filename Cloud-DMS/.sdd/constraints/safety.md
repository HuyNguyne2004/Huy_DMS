# Safety constraints — resend correction

- No passwords, invitation tokens, private keys, connection-string values, or personal email addresses in reports or verification output.
- Never lower versions, set readiness/activation flags manually, clear Redis, delete accounts, or disable mTLS/version/readiness checks.
- Production recovery requires its own reviewed scope, backup, authoritative projection rebuild, and invitee-performed acceptance.
- Local tests must not target the VPS databases or production Redis.
- No direct access to repository secret files; no replacement of the existing secret/configuration mechanisms.
- Source: locked Constitution/security rules and approved incident scope. No new exception is introduced.
