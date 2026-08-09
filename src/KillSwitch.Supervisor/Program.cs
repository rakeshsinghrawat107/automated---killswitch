using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KillSwitch.Supervisor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var repoRoot = FindRepositoryRoot();

if (args.Length > 0 && args[0] == "service")
{
    args = args.Skip(1).ToArray();
    await Host.CreateDefaultBuilder(args)
        .UseWindowsService()
        .ConfigureServices((hostContext, services) =>
        {
            services.AddSingleton(new SupervisorCore(repoRoot, new JobObjectManager("KillSwitchSupervisorJob")));
            services.AddHostedService<SupervisorHostedService>();
        })
        .ConfigureLogging(logging => logging.ClearProviders().AddConsole())
        .RunConsoleAsync();
    return;
}

var runtimeDir = Path.Combine(repoRoot, "runtime");
var configDir = Path.Combine(repoRoot, "config");
Directory.CreateDirectory(runtimeDir);
Directory.CreateDirectory(configDir);

var statePath = Path.Combine(runtimeDir, "supervisor_state.json");
var auditPath = Path.Combine(runtimeDir, "audit.jsonl");
var actionLogPath = Path.Combine(runtimeDir, "action_log.jsonl");
var allowlistPath = Path.Combine(configDir, "allowlist.json");
var policyPath = Path.Combine(configDir, "policy.json");
var supervisorConfigPath = Path.Combine(configDir, "supervisor.json");
var metricsPath = Path.Combine(runtimeDir, "metrics.json");
var recoveryTokenPath = Path.Combine(runtimeDir, "recovery_token.json");

InitializeRuntimeFiles(statePath, auditPath, actionLogPath, allowlistPath, policyPath, supervisorConfigPath, metricsPath, recoveryTokenPath);

var runtimeState = LoadState(statePath);
var supervisorConfig = LoadJson<SupervisorConfig>(supervisorConfigPath);
var policy = LoadJson<PolicyDocument>(policyPath);
var allowlist = LoadJson<AllowlistDocument>(allowlistPath);
var metrics = LoadMetrics(metricsPath);

var command = args.Length > 0 ? args[0] : "status";
var argv = args.Skip(1).ToArray();

try
{
    switch (command)
    {
        case "start":
            await HandleStartAsync(runtimeState, metrics, metricsPath, auditPath, actionLogPath, statePath, supervisorConfig, policy, allowlist);
            break;
        case "stop":
            await HandleStopAsync(runtimeState, metrics, metricsPath, auditPath, actionLogPath, statePath, supervisorConfig);
            break;
        case "kill":
            await HandleKillAsync(runtimeState, metrics, metricsPath, auditPath, actionLogPath, statePath, supervisorConfig);
            break;
        case "status":
            HandleStatus(runtimeState, supervisorConfig, metrics, statePath, auditPath, actionLogPath, recoveryTokenPath);
            break;
        case "unlock":
            HandleUnlock(runtimeState, metrics, metricsPath, auditPath, actionLogPath, statePath, recoveryTokenPath, supervisorConfig);
            break;
        case "doctor":
            HandleDoctor(runtimeState, supervisorConfig, metrics, metricsPath, policy, allowlist, auditPath, actionLogPath, statePath, recoveryTokenPath);
            break;
        case "dry-run":
            HandleDryRun(runtimeState, metrics, auditPath, actionLogPath, statePath, supervisorConfig);
            break;
        case "audit":
            await HandleAuditAsync(argv, runtimeState, metrics, auditPath, actionLogPath, statePath);
            break;
        case "policy":
            HandlePolicy(argv, policy, allowlist);
            break;
        case "allowlist":
            HandleAllowlist(argv, allowlist);
            break;
        case "actions":
            HandleActions(actionLogPath);
            break;
        case "processes":
            HandleProcesses(runtimeState);
            break;
        case "explain":
            HandleExplain(argv, actionLogPath);
            break;
        case "metrics":
            HandleMetrics(metrics);
            break;
        case "version":
            Console.WriteLine("0.1.0");
            break;
        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            Environment.ExitCode = 2;
            break;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"KS-ERROR: {ex.Message}");
    Environment.ExitCode = 1;
}

return;

static string FindRepositoryRoot()
{
    var candidates = new List<string?>
    {
        Directory.GetCurrentDirectory(),
        AppContext.BaseDirectory,
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..")),
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."))
    };

    foreach (var candidate in candidates)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            continue;
        }

        var dir = new DirectoryInfo(candidate);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "README.md")) && Directory.Exists(Path.Combine(dir.FullName, "config")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }
    }

    throw new InvalidOperationException("Could not locate repository root.");
}

static void InitializeRuntimeFiles(string statePath, string auditPath, string actionLogPath, string allowlistPath, string policyPath, string supervisorConfigPath, string metricsPath, string recoveryTokenPath)
{
    Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
    if (!File.Exists(statePath))
    {
        var initialState = new SupervisorStateFile
        {
            CurrentState = "STARTING",
            CreatedAt = DateTimeOffset.UtcNow,
            RequiresRecovery = false,
            Metrics = new Dictionary<string, object?>
            {
                ["commands_received"] = 0,
                ["allowed"] = 0,
                ["denied"] = 0,
                ["failed"] = 0,
                ["kill_switch_count"] = 0,
                ["recovery_attempts"] = 0,
                ["integrity_failures"] = 0
            }
        };
        WriteJsonAtomically(statePath, initialState);
    }

    if (!File.Exists(auditPath))
    {
        File.WriteAllText(auditPath, string.Empty);
    }

    if (!File.Exists(actionLogPath))
    {
        File.WriteAllText(actionLogPath, string.Empty);
    }

    if (!File.Exists(allowlistPath))
    {
        throw new FileNotFoundException($"Allowlist file not found: {allowlistPath}");
    }

    if (!File.Exists(policyPath))
    {
        throw new FileNotFoundException($"Policy file not found: {policyPath}");
    }

    if (!File.Exists(supervisorConfigPath))
    {
        throw new FileNotFoundException($"Supervisor config file not found: {supervisorConfigPath}");
    }

    if (!File.Exists(metricsPath))
    {
        WriteJsonAtomically(metricsPath, new Dictionary<string, object?>
        {
            ["commands_received"] = 0,
            ["allowed"] = 0,
            ["denied"] = 0,
            ["failed"] = 0,
            ["kill_switch_count"] = 0,
            ["recovery_attempts"] = 0,
            ["integrity_failures"] = 0
        });
    }

    if (!File.Exists(recoveryTokenPath))
    {
        File.WriteAllText(recoveryTokenPath, "{}\n");
    }
}

static SupervisorStateFile LoadState(string path)
{
    if (!File.Exists(path))
    {
        throw new FileNotFoundException($"Supervisor state file not found: {path}");
    }

    var text = File.ReadAllText(path);
    if (string.IsNullOrWhiteSpace(text))
    {
        return new SupervisorStateFile();
    }

    return JsonSerializer.Deserialize<SupervisorStateFile>(text, JsonOptions()) ?? new SupervisorStateFile();
}

static T LoadJson<T>(string path) where T : new()
{
    if (!File.Exists(path))
    {
        throw new FileNotFoundException($"Config file not found: {path}");
    }

    var text = File.ReadAllText(path);
    return JsonSerializer.Deserialize<T>(text, JsonOptions()) ?? new T();
}

static Dictionary<string, object?> LoadMetrics(string path)
{
    if (!File.Exists(path))
    {
        return new Dictionary<string, object?>();
    }

    var text = File.ReadAllText(path);
    return JsonSerializer.Deserialize<Dictionary<string, object?>>(text, JsonOptions()) ?? new Dictionary<string, object?>();
}

static void WriteMetrics(string path, Dictionary<string, object?> metrics)
{
    WriteJsonAtomically(path, metrics);
}

static void WriteJsonAtomically(string path, object value)
{
    var tempPath = path + ".tmp";
    var json = JsonSerializer.Serialize(value, JsonOptions());
    File.WriteAllText(tempPath, json, Encoding.UTF8);
    File.Move(tempPath, path, true);
}

static JsonSerializerOptions JsonOptions() => new()
{
    WriteIndented = true,
    PropertyNamingPolicy = null
};

static async Task HandleStartAsync(SupervisorStateFile state, Dictionary<string, object?> metrics, string metricsPath, string auditPath, string actionLogPath, string statePath, SupervisorConfig config, PolicyDocument policy, AllowlistDocument allowlist)
{
    var txId = Guid.NewGuid().ToString("N");
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord
    {
        TransactionId = txId,
        Sequence = state.Sequence + 1,
        Timestamp = DateTimeOffset.UtcNow,
        Actor = "cli",
        ActionType = "start",
        NormalizedTarget = "supervisor",
        RiskLevel = "LOW",
        PolicyDecision = "ALLOW",
        State = "PREPARED",
        ReversalMetadata = null,
        Result = null
    });

    state.CurrentState = "READY";
    state.RequiresRecovery = false;
    state.LockReason = null;
    state.LockId = null;
    state.Sequence++;
    state.LastAction = "start";
    state.LastTransitionAt = DateTimeOffset.UtcNow;
    UpdateMetrics(metrics, "commands_received", 1);
    UpdateMetrics(metrics, "allowed", 1);
    WriteMetrics(metricsPath, metrics);
    WriteState(statePath, state);
    AppendAuditEntry(auditPath, state, "supervisor-start", "INFO", txId, "Supervisor started and entered READY state.", policy, allowlist, config);
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord
    {
        TransactionId = txId,
        Sequence = state.Sequence,
        Timestamp = DateTimeOffset.UtcNow,
        Actor = "cli",
        ActionType = "start",
        NormalizedTarget = "supervisor",
        RiskLevel = "LOW",
        PolicyDecision = "ALLOW",
        State = "COMPLETED",
        ReversalMetadata = null,
        Result = new Dictionary<string, object?> { ["state"] = state.CurrentState }
    });

    Console.WriteLine("Supervisor started.");
}

static async Task HandleStopAsync(SupervisorStateFile state, Dictionary<string, object?> metrics, string metricsPath, string auditPath, string actionLogPath, string statePath, SupervisorConfig config)
{
    var txId = Guid.NewGuid().ToString("N");
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord { TransactionId = txId, Sequence = state.Sequence + 1, Timestamp = DateTimeOffset.UtcNow, Actor = "cli", ActionType = "stop", NormalizedTarget = "supervisor", RiskLevel = "LOW", PolicyDecision = "ALLOW", State = "PREPARED", ReversalMetadata = null, Result = null });
    state.CurrentState = "STOP_REQUESTED";
    state.Sequence++;
    state.LastAction = "stop";
    state.LastTransitionAt = DateTimeOffset.UtcNow;
    UpdateMetrics(metrics, "commands_received", 1);
    UpdateMetrics(metrics, "allowed", 1);
    WriteMetrics(metricsPath, metrics);
    WriteState(statePath, state);
    AppendAuditEntry(auditPath, state, "supervisor-stop", "INFO", txId, "Supervisor stop requested.", null, null, config);
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord { TransactionId = txId, Sequence = state.Sequence, Timestamp = DateTimeOffset.UtcNow, Actor = "cli", ActionType = "stop", NormalizedTarget = "supervisor", RiskLevel = "LOW", PolicyDecision = "ALLOW", State = "COMPLETED", ReversalMetadata = null, Result = new Dictionary<string, object?> { ["state"] = state.CurrentState } });
    Console.WriteLine("Supervisor stop requested.");
}

static async Task HandleKillAsync(SupervisorStateFile state, Dictionary<string, object?> metrics, string metricsPath, string auditPath, string actionLogPath, string statePath, SupervisorConfig config)
{
    var txId = Guid.NewGuid().ToString("N");
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord { TransactionId = txId, Sequence = state.Sequence + 1, Timestamp = DateTimeOffset.UtcNow, Actor = "cli", ActionType = "kill", NormalizedTarget = "supervisor", RiskLevel = "CRITICAL", PolicyDecision = "DENY", State = "PREPARED", ReversalMetadata = new Dictionary<string, object?> { ["type"] = "terminate-process", ["reason"] = "kill-switch" }, Result = null });

    if (state.CurrentState == "LOCKED")
    {
        state.Sequence++;
        UpdateMetrics(metrics, "commands_received", 1);
        UpdateMetrics(metrics, "kill_switch_count", 1);
        WriteMetrics(metricsPath, metrics);
        WriteState(statePath, state);
        AppendAuditEntry(auditPath, state, "kill-switch-already-active", "WARNING", txId, "Kill-switch request received while already locked.", null, null, config);
        Console.WriteLine("KILL_SWITCH_ALREADY_ACTIVE");
        return;
    }

    state.CurrentState = "LOCKED";
    state.RequiresRecovery = true;
    state.LockReason = "KILL_SWITCH";
    state.LockId = txId;
    state.Sequence++;
    state.LastAction = "kill";
    state.LastTransitionAt = DateTimeOffset.UtcNow;
    UpdateMetrics(metrics, "commands_received", 1);
    UpdateMetrics(metrics, "kill_switch_count", 1);
    UpdateMetrics(metrics, "denied", 1);
    WriteMetrics(metricsPath, metrics);
    WriteState(statePath, state);
    AppendAuditEntry(auditPath, state, "kill-switch-activated", "CRITICAL", txId, "Supervisor entered LOCKED state due to kill-switch.", null, null, config);
    await AppendActionEntryAsync(actionLogPath, new TransactionRecord { TransactionId = txId, Sequence = state.Sequence, Timestamp = DateTimeOffset.UtcNow, Actor = "cli", ActionType = "kill", NormalizedTarget = "supervisor", RiskLevel = "CRITICAL", PolicyDecision = "DENY", State = "COMPLETED", ReversalMetadata = new Dictionary<string, object?> { ["type"] = "terminate-process", ["reason"] = "kill-switch" }, Result = new Dictionary<string, object?> { ["state"] = state.CurrentState, ["lock_id"] = txId } });
    Console.WriteLine("Kill-switch activated.");
}

static void HandleStatus(SupervisorStateFile state, SupervisorConfig config, Dictionary<string, object?> metrics, string statePath, string auditPath, string actionLogPath, string recoveryTokenPath)
{
    var status = new Dictionary<string, object?>
    {
        ["state"] = state.CurrentState,
        ["version"] = config.Version,
        ["requires_recovery"] = state.RequiresRecovery,
        ["lock_reason"] = state.LockReason,
        ["lock_id"] = state.LockId,
        ["created_at"] = state.CreatedAt,
        ["last_action"] = state.LastAction,
        ["last_transition_at"] = state.LastTransitionAt,
        ["audit_exists"] = File.Exists(auditPath),
        ["action_log_exists"] = File.Exists(actionLogPath),
        ["recovery_token_exists"] = File.Exists(recoveryTokenPath),
        ["metrics"] = metrics
    };
    Console.WriteLine(JsonSerializer.Serialize(status, JsonOptions()));
}

static void HandleUnlock(SupervisorStateFile state, Dictionary<string, object?> metrics, string metricsPath, string auditPath, string actionLogPath, string statePath, string recoveryTokenPath, SupervisorConfig config)
{
    if (!File.Exists(recoveryTokenPath))
    {
        throw new InvalidOperationException("Recovery token file not found. Recovery requires explicit local authorization.");
    }

    var tokenText = File.ReadAllText(recoveryTokenPath);
    if (string.IsNullOrWhiteSpace(tokenText) || tokenText.Contains("authorized") == false)
    {
        throw new InvalidOperationException("Recovery token missing authorization flag.");
    }

    if (!tokenText.Contains("true", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Recovery token is not authorized.");
    }

    state.CurrentState = "RECOVERY";
    state.RequiresRecovery = false;
    state.LockReason = null;
    state.LockId = null;
    state.Sequence++;
    state.LastAction = "unlock";
    state.LastTransitionAt = DateTimeOffset.UtcNow;
    UpdateMetrics(metrics, "recovery_attempts", 1);
    WriteMetrics(metricsPath, metrics);
    WriteState(statePath, state);
    AppendAuditEntry(auditPath, state, "recovery-authorized", "INFO", Guid.NewGuid().ToString("N"), "Recovery authorized locally and supervisor exited locked state.", null, null, config);
    Console.WriteLine("Supervisor unlocked and moved to RECOVERY state.");
}

static void HandleDoctor(SupervisorStateFile state, SupervisorConfig config, Dictionary<string, object?> metrics, string metricsPath, PolicyDocument policy, AllowlistDocument allowlist, string auditPath, string actionLogPath, string statePath, string recoveryTokenPath)
{
    var auditsValid = VerifyChain(auditPath);
    var actionsValid = VerifyChain(actionLogPath);
    var diagnostics = new Dictionary<string, object?>
    {
        ["state"] = state.CurrentState,
        ["audit_chain_valid"] = auditsValid,
        ["action_chain_valid"] = actionsValid,
        ["policy_loaded"] = policy != null,
        ["allowlist_loaded"] = allowlist != null,
        ["state_file_exists"] = File.Exists(statePath),
        ["audit_file_exists"] = File.Exists(auditPath),
        ["action_log_exists"] = File.Exists(actionLogPath),
        ["recovery_token_exists"] = File.Exists(recoveryTokenPath),
        ["metrics"] = metrics,
        ["recommendation"] = state.CurrentState == "LOCKED" ? "Recovery requires local authorization." : "System is healthy."
    };
    Console.WriteLine(JsonSerializer.Serialize(diagnostics, JsonOptions()));
}

static void HandleDryRun(SupervisorStateFile state, Dictionary<string, object?> metrics, string auditPath, string actionLogPath, string statePath, SupervisorConfig config)
{
    var txId = Guid.NewGuid().ToString("N");
    AppendAuditEntry(auditPath, state, "dry-run", "INFO", txId, "Dry-run only; no state change executed.", null, null, config);
    Console.WriteLine("Dry run completed; no state changes.");
}

static async Task HandleAuditAsync(string[] argv, SupervisorStateFile state, Dictionary<string, object?> metrics, string auditPath, string actionLogPath, string statePath)
{
    var subcommand = argv.Length > 0 ? argv[0] : "verify";
    switch (subcommand)
    {
        case "verify":
            var auditValid = VerifyChain(auditPath);
            var actionValid = VerifyChain(actionLogPath);
            Console.WriteLine(JsonSerializer.Serialize(new { audit_valid = auditValid, action_log_valid = actionValid }, JsonOptions()));
            if (!auditValid || !actionValid)
            {
                Environment.ExitCode = 1;
            }
            break;
        case "tail":
            var lines = File.ReadAllLines(auditPath).TakeLast(10);
            foreach (var line in lines)
            {
                Console.WriteLine(line);
            }
            break;
        case "checkpoint":
            var checkpointPath = Path.Combine(Path.GetDirectoryName(auditPath)!, "checkpoint.json");
            var checkpoint = new Dictionary<string, object?>
            {
                ["created_at"] = DateTimeOffset.UtcNow,
                ["audit_hash"] = ComputeHash(File.ReadAllText(auditPath)),
                ["action_hash"] = ComputeHash(File.ReadAllText(actionLogPath))
            };
            await File.WriteAllTextAsync(checkpointPath, JsonSerializer.Serialize(checkpoint, JsonOptions()));
            Console.WriteLine(JsonSerializer.Serialize(checkpoint, JsonOptions()));
            break;
        default:
            throw new InvalidOperationException($"Unknown audit command '{subcommand}'.");
    }
}

static void HandlePolicy(string[] argv, PolicyDocument policy, AllowlistDocument allowlist)
{
    if (argv.Length > 0 && argv[0] == "check")
    {
        Console.WriteLine(JsonSerializer.Serialize(new { policy = policy, allowlist_entries = allowlist.Entries.Count }, JsonOptions()));
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(policy, JsonOptions()));
}

static void HandleAllowlist(string[] argv, AllowlistDocument allowlist)
{
    if (argv.Length > 0 && argv[0] == "validate")
    {
        var validation = new List<string>();
        foreach (var entry in allowlist.Entries)
        {
            if (entry.Path.Contains("*") || entry.Path.Contains("?"))
            {
                validation.Add($"INVALID:{entry.Id}");
            }
            else
            {
                validation.Add($"VALID:{entry.Id}");
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(validation, JsonOptions()));
        return;
    }

    Console.WriteLine(JsonSerializer.Serialize(allowlist, JsonOptions()));
}

static void HandleActions(string actionLogPath)
{
    var lines = File.ReadAllLines(actionLogPath).TakeLast(20);
    foreach (var line in lines)
    {
        Console.WriteLine(line);
    }
}

static void HandleProcesses(SupervisorStateFile state)
{
    Console.WriteLine(JsonSerializer.Serialize(state.ControlledProcesses, JsonOptions()));
}

static void HandleExplain(string[] argv, string actionLogPath)
{
    if (argv.Length == 0)
    {
        throw new InvalidOperationException("Explain requires a transaction id.");
    }

    var target = argv[0];
    var lines = File.ReadAllLines(actionLogPath).Where(l => l.Contains(target, StringComparison.OrdinalIgnoreCase)).ToArray();
    Console.WriteLine(JsonSerializer.Serialize(lines, JsonOptions()));
}

static void HandleMetrics(Dictionary<string, object?> metrics)
{
    Console.WriteLine(JsonSerializer.Serialize(metrics, JsonOptions()));
}

static void WriteState(string path, SupervisorStateFile state)
{
    WriteJsonAtomically(path, state);
}

static void AppendAuditEntry(string auditPath, SupervisorStateFile state, string eventName, string severity, string txId, string message, PolicyDocument? policy, AllowlistDocument? allowlist, SupervisorConfig config)
{
    var previousHash = ReadPreviousHash(auditPath);
    var eventEntry = new AuditEntry
    {
        SchemaVersion = "1.0",
        Sequence = state.Sequence,
        Id = Guid.NewGuid().ToString("N"),
        Timestamp = DateTimeOffset.UtcNow,
        Event = eventName,
        Severity = severity,
        Actor = "supervisor",
        Details = new Dictionary<string, object?>
        {
            ["message"] = message,
            ["transaction_id"] = txId,
            ["state"] = state.CurrentState,
            ["requires_recovery"] = state.RequiresRecovery,
            ["policy_loaded"] = policy != null,
            ["allowlist_loaded"] = allowlist != null,
            ["version"] = config.Version
        },
        PreviousHash = previousHash,
        EntryHash = null
    };

    var compactOptions = JsonOptions();
    compactOptions.WriteIndented = false;
    eventEntry.EntryHash = ComputeHash(JsonSerializer.Serialize(CloneAuditEntry(eventEntry), compactOptions));
    File.AppendAllText(auditPath, JsonSerializer.Serialize(eventEntry, compactOptions) + Environment.NewLine);
}

static async Task AppendActionEntryAsync(string actionLogPath, TransactionRecord tx)
{
    var previousHash = ReadPreviousHash(actionLogPath);
    tx.PreviousHash = previousHash;
    var compactOptions = JsonOptions();
    compactOptions.WriteIndented = false;
    tx.EntryHash = ComputeHash(JsonSerializer.Serialize(CloneTransactionRecord(tx), compactOptions));
    await File.AppendAllTextAsync(actionLogPath, JsonSerializer.Serialize(tx, compactOptions) + Environment.NewLine);
}

static string? ReadPreviousHash(string path)
{
    if (!File.Exists(path))
    {
        return null;
    }

    var lines = File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
    if (lines.Length == 0)
    {
        return null;
    }

    var lastLine = lines.Last();
    if (string.IsNullOrWhiteSpace(lastLine))
    {
        return null;
    }

    try
    {
        using var doc = JsonDocument.Parse(lastLine);
        if (doc.RootElement.TryGetProperty("EntryHash", out var hashProp))
        {
            return hashProp.GetString();
        }

        if (doc.RootElement.TryGetProperty("entry_hash", out hashProp))
        {
            return hashProp.GetString();
        }
    }
    catch
    {
        // Ignore malformed lines for recovery safety.
    }

    return null;
}

static bool VerifyChain(string path)
{
    if (!File.Exists(path))
    {
        return false;
    }

    var lines = File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
    if (lines.Length == 0)
    {
        return true;
    }

    string? expectedPrevious = null;
    foreach (var line in lines)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            string? actualPrevious = null;
            string? actualEntryHash = null;
            if (doc.RootElement.TryGetProperty("PreviousHash", out var prevProp))
            {
                actualPrevious = prevProp.GetString();
            }
            else if (doc.RootElement.TryGetProperty("previous_hash", out prevProp))
            {
                actualPrevious = prevProp.GetString();
            }

            if (doc.RootElement.TryGetProperty("EntryHash", out var hashProp))
            {
                actualEntryHash = hashProp.GetString();
            }
            else if (doc.RootElement.TryGetProperty("entry_hash", out hashProp))
            {
                actualEntryHash = hashProp.GetString();
            }

            if (expectedPrevious != null && expectedPrevious != actualPrevious)
            {
                return false;
            }

            string recomputed;
            if (line.Contains("\"TransactionId\"", StringComparison.Ordinal))
            {
                var tx = JsonSerializer.Deserialize<TransactionRecord>(line, JsonOptions());
                if (tx is null)
                {
                    return false;
                }

                tx.EntryHash = null;
                recomputed = ComputeHash(JsonSerializer.Serialize(tx, new JsonSerializerOptions(JsonOptions()) { WriteIndented = false }));
            }
            else
            {
                var entry = JsonSerializer.Deserialize<AuditEntry>(line, JsonOptions());
                if (entry is null)
                {
                    return false;
                }

                entry.EntryHash = null;
                recomputed = ComputeHash(JsonSerializer.Serialize(entry, new JsonSerializerOptions(JsonOptions()) { WriteIndented = false }));
            }

            if (actualEntryHash != recomputed)
            {
                return false;
            }

            expectedPrevious = actualEntryHash;
        }
        catch
        {
            return false;
        }
    }

    return true;
}

static void UpdateMetrics(Dictionary<string, object?> metrics, string key, int delta)
{
    if (!metrics.ContainsKey(key))
    {
        metrics[key] = 0;
    }

    if (metrics[key] is int current)
    {
        metrics[key] = current + delta;
    }
    else if (metrics[key] is long currentLong)
    {
        metrics[key] = currentLong + delta;
    }
    else if (metrics[key] is double currentDouble)
    {
        metrics[key] = currentDouble + delta;
    }
    else if (metrics[key] is string currentString && int.TryParse(currentString, out var currentInt))
    {
        metrics[key] = currentInt + delta;
    }
    else
    {
        metrics[key] = delta;
    }
}

static string ComputeHash(string content)
{
    using var sha = SHA256.Create();
    var bytes = Encoding.UTF8.GetBytes(content);
    var hash = sha.ComputeHash(bytes);
    return Convert.ToHexString(hash);
}

static AuditEntry CloneAuditEntry(AuditEntry source) => new()
{
    SchemaVersion = source.SchemaVersion,
    Sequence = source.Sequence,
    Id = source.Id,
    Timestamp = source.Timestamp,
    Event = source.Event,
    Severity = source.Severity,
    Actor = source.Actor,
    Details = new Dictionary<string, object?>(source.Details),
    PreviousHash = source.PreviousHash,
    EntryHash = null
};

static TransactionRecord CloneTransactionRecord(TransactionRecord source) => new()
{
    TransactionId = source.TransactionId,
    Sequence = source.Sequence,
    Timestamp = source.Timestamp,
    Actor = source.Actor,
    ActionType = source.ActionType,
    NormalizedTarget = source.NormalizedTarget,
    RiskLevel = source.RiskLevel,
    PolicyDecision = source.PolicyDecision,
    State = source.State,
    ReversalMetadata = source.ReversalMetadata is null ? null : new Dictionary<string, object?>(source.ReversalMetadata),
    Result = source.Result is null ? null : new Dictionary<string, object?>(source.Result),
    PreviousHash = source.PreviousHash,
    EntryHash = null
};

public sealed class SupervisorStateFile
{
    public string CurrentState { get; set; } = "READY";
    public string? LockReason { get; set; }
    public string? LockId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool RequiresRecovery { get; set; }
    public List<ControlledProcess> ControlledProcesses { get; set; } = new();
    public Dictionary<string, object?> Metrics { get; set; } = new();
    public int Sequence { get; set; }
    public string? LastAction { get; set; }
    public DateTimeOffset? LastTransitionAt { get; set; }
}

public sealed class ControlledProcess
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int ProcessId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string OwnerTransactionId { get; set; } = string.Empty;
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AuditEntry
{
    public string SchemaVersion { get; set; } = "1.0";
    public int Sequence { get; set; }
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string Event { get; set; } = string.Empty;
    public string Severity { get; set; } = "INFO";
    public string Actor { get; set; } = "supervisor";
    public Dictionary<string, object?> Details { get; set; } = new();
    public string? PreviousHash { get; set; }
    public string? EntryHash { get; set; }
}

public sealed class TransactionRecord
{
    public string TransactionId { get; set; } = string.Empty;
    public int Sequence { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public string Actor { get; set; } = "cli";
    public string ActionType { get; set; } = string.Empty;
    public string NormalizedTarget { get; set; } = string.Empty;
    public string RiskLevel { get; set; } = "LOW";
    public string PolicyDecision { get; set; } = "ALLOW";
    public string State { get; set; } = "REQUESTED";
    public Dictionary<string, object?>? ReversalMetadata { get; set; }
    public Dictionary<string, object?>? Result { get; set; }
    public string? PreviousHash { get; set; }
    public string? EntryHash { get; set; }
}

public sealed class SupervisorConfig
{
    public string Name { get; set; } = "KILL-SWITCH";
    public string Version { get; set; } = "0.1.0";
    public int GracefulTimeoutSeconds { get; set; } = 5;
    public int HardTerminationTimeoutSeconds { get; set; } = 10;
    public int MaximumContainmentSeconds { get; set; } = 30;
}

public sealed class PolicyDocument
{
    public int Version { get; set; }
    public string DefaultDecision { get; set; } = "DENY";
    public string DefaultRisk { get; set; } = "CRITICAL";
    public List<PolicyRule> Rules { get; set; } = new();
}

public sealed class PolicyRule
{
    public string Id { get; set; } = string.Empty;
    public string Risk { get; set; } = string.Empty;
    public string Decision { get; set; } = string.Empty;
}

public sealed class AllowlistDocument
{
    public int Version { get; set; }
    public List<AllowlistEntry> Entries { get; set; } = new();
}

public sealed class AllowlistEntry
{
    public string Id { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public List<string> AllowedArgs { get; set; } = new();
    public bool AllowWildcards { get; set; }
}
