# Architecture

KILL-SWITCH uses an independent supervisor plane that is separate from the agent runtime.

## Layers

1. Agent CLI / PowerShell scripts
   - Accept local commands and record write-ahead transactions.
2. Supervisor control plane
   - Persists state in `runtime/supervisor_state.json`.
   - Maintains `runtime/audit.jsonl` and `runtime/action_log.jsonl`.
   - Enforces locked state and recovery gating.
3. Policy, allowlist, and recovery helpers
   - Policy and allowlist files live under `config/`.
   - Recovery helpers require local authorization and create `runtime/recovery_token.json`.
