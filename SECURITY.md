# Security

KILL-SWITCH is a local-only security-control platform. The agent is untrusted and never becomes the security authority.

## Immutable rules

- The agent cannot modify its own immutable security controls.
- Default deny and least privilege apply to all control paths.
- Every executable action uses durable write-ahead state.
- Kill-switch uses an independent supervisor plane and requires explicit local recovery.
- No plaintext credentials are stored in logs or config.
