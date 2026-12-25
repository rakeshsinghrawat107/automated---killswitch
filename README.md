# AI Agent Kill-Switch

A Windows supervisor service that sits **outside** an AI agent and can stop it, contain its processes, and audit everything it tried to do.

The core idea: an autonomous agent should never be its own security authority. This project puts enforcement in an independent supervisor process, so even if the agent misbehaves or is compromised, something else holds the off switch.

## What it does

- **Independent supervisor** — a .NET background service (`src/KillSwitch.Supervisor`) that the agent cannot modify or disable.
- **Process containment** — uses Windows Job Objects (`JobObjectManager.cs`) so every process the agent spawns is tracked as one group and can be terminated together.
- **Allowlist policy** — what the agent may run is defined in `config/allowlist.json` and `config/policy.json`; default is deny.
- **Named-pipe IPC** — the agent and CLI talk to the supervisor through defined pipe contracts (`PipeContracts.cs`), not by touching its internals.
- **Audit trail** — actions are logged for later verification (`scripts/audit_verifier.ps1`).
- **Explicit recovery** — after a kill, restarting requires a deliberate local reactivation step (`scripts/reactivate-helper.ps1`), not the agent restarting itself.

## Repository layout

| Path | Contents |
|---|---|
| `src/KillSwitch.Supervisor/` | C# supervisor service (core logic, job-object containment, pipe contracts) |
| `config/` | Allowlist, policy, and supervisor configuration (JSON) |
| `scripts/` | PowerShell helpers: install, start, stop, doctor, allowlist manager, audit verifier |
| `tests/` | PowerShell smoke tests for the service and CLI |
| `docs/` | Architecture and operations notes |

## Getting started

Requirements: Windows with PowerShell and the .NET SDK.

```powershell
# Build the supervisor
dotnet build src/KillSwitch.Supervisor

# Install and start
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1

# Check health / status
powershell -ExecutionPolicy Bypass -File .\scripts\doctor.ps1

# Stop everything the agent spawned
powershell -ExecutionPolicy Bypass -File .\scripts\stop.ps1
```

Run the smoke tests with `tests/SmokeTests.ps1` and `tests/ServiceSmokeTests.ps1`.

## Status

Personal security-engineering project, built and tested on Windows. Early-stage: the supervisor, containment, allowlist, and audit pieces are in place; hardening and broader test coverage are ongoing.

## Author

Rakesh Singh Rawat — B.Tech Cybersecurity, Graphic Era Hill University.
GitHub: [@rakeshsinghrawat107](https://github.com/rakeshsinghrawat107) · LinkedIn: [rakeshsinghrawat107](https://www.linkedin.com/in/rakeshsinghrawat107)
