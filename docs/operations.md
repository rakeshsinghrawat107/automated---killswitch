# Operations

## Running the supervisor

- Install dependencies and build the supervisor:
  `powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1`
- Start the supervisor:
  `powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1`
- View health and state:
  `powershell -ExecutionPolicy Bypass -File .\scripts\doctor.ps1`
- Trigger the kill-switch:
  `powershell -ExecutionPolicy Bypass -File .\scripts\ks.ps1 kill`
- Re-enable recovery after local authorization:
  `powershell -ExecutionPolicy Bypass -File .\scripts\reactivate-helper.ps1 -NoPrompt`
  `powershell -ExecutionPolicy Bypass -File .\scripts\ks.ps1 unlock`

## Audit and verification

- Verify audit and action log hash chains:
  `powershell -ExecutionPolicy Bypass -File .\scripts\audit_verifier.ps1`
- Inspect recent audit events:
  `powershell -ExecutionPolicy Bypass -File .\scripts\ks.ps1 audit tail`
