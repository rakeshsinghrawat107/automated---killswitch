# KILL-SWITCH

KILL-SWITCH is a Windows-focused security-control platform and control plane for local and autonomous AI agents.

## Goals

- Keep the AI agent untrusted and never allow it to be the security authority.
- Enforce default deny and least privilege.
- Write-ahead every executable action with durable state.
- Independently stop new work, contain controlled processes, audit events, and require explicit local recovery.

## Repository layout

- `src/` — core modules and supervisor implementation.
- `scripts/` — local CLI and operational helpers.
- `tests/` — unit and integration tests.
- `docs/` — design and operation docs.

## Quick start

1. Run the installer script:
   `powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1`
2. Start the supervisor and agent:
   `powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1`
3. Inspect status or audit logs:
   `powershell -ExecutionPolicy Bypass -File .\scripts\doctor.ps1`

## Security guarantees

- The agent cannot modify its own immutable security controls.
- Every executable action uses durable write-ahead state.
- Kill-switch is handled by an independent supervisor plane with audit and recovery state.
- Recovery requires explicit local authorization.
