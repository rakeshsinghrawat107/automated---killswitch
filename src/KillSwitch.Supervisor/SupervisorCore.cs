using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KillSwitch.Supervisor
{
    internal sealed class SupervisorCore
    {
        private readonly string _repoRoot;
        private readonly string _runtimeDirectory;
        private readonly string _supervisorStateFile;
        private readonly string _auditFile;
        private readonly string _actionLogFile;
        private readonly string _allowlistFile;
        private readonly string _recoveryTokenFile;
        private readonly JobObjectManager _jobManager;

        public SupervisorCore(string repoRoot, JobObjectManager jobManager)
        {
            _repoRoot = repoRoot ?? throw new ArgumentNullException(nameof(repoRoot));
            _jobManager = jobManager ?? throw new ArgumentNullException(nameof(jobManager));
            _runtimeDirectory = Path.Combine(repoRoot, "runtime");
            _supervisorStateFile = Path.Combine(_runtimeDirectory, "supervisor_state.json");
            _auditFile = Path.Combine(_runtimeDirectory, "audit_log.jsonl");
            _actionLogFile = Path.Combine(_runtimeDirectory, "action_log.jsonl");
            _allowlistFile = Path.Combine(repoRoot, "config", "allowlist.json");
            _recoveryTokenFile = Path.Combine(_runtimeDirectory, "recovery_token.marker");
            EnsureRuntimeDirectory();
        }

        public SupervisorStateFile LoadState()
        {
            if (!File.Exists(_supervisorStateFile))
            {
                return new SupervisorStateFile
                {
                    Sequence = 0,
                    CurrentState = "STARTING",
                    ControlledProcesses = new List<ControlledProcess>()
                };
            }

            var json = File.ReadAllText(_supervisorStateFile, Encoding.UTF8);
            return JsonSerializer.Deserialize<SupervisorStateFile>(json, JsonOptions()) ?? new SupervisorStateFile();
        }

        public void WriteState(SupervisorStateFile state)
        {
            var json = JsonSerializer.Serialize(state, JsonOptions());
            File.WriteAllText(_supervisorStateFile, json, Encoding.UTF8);
        }

        public void AppendAuditEntry(AuditEntry entry)
        {
            entry.Sequence = LoadState().Sequence + 1;
            entry.Timestamp = DateTime.UtcNow;
            CryptoUtils.AddHashes(entry);
            File.AppendAllText(_auditFile, JsonSerializer.Serialize(entry, JsonOptions()) + Environment.NewLine, Encoding.UTF8);
        }

        public void AppendActionEntry(TransactionRecord tx)
        {
            tx.Sequence = LoadState().Sequence + 1;
            tx.Timestamp = DateTime.UtcNow;
            tx.PreviousHash = ReadPreviousHash(_actionLogFile);
            tx.EntryHash = CryptoUtils.CalculateHash(tx);
            File.AppendAllText(_actionLogFile, JsonSerializer.Serialize(tx, JsonOptions()) + Environment.NewLine, Encoding.UTF8);
        }

        public bool IsLocked() => string.Equals(LoadState().CurrentState, "LOCKED", StringComparison.OrdinalIgnoreCase);

        public bool VerifyAuditChain(out string error)
        {
            try
            {
                if (!File.Exists(_auditFile))
                {
                    error = "Audit log does not exist.";
                    return false;
                }

                string previousHash = string.Empty;
                foreach (var line in File.ReadLines(_auditFile, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    var entry = JsonSerializer.Deserialize<AuditEntry>(line, JsonOptions());
                    if (entry is null)
                    {
                        error = "Audit entry could not be deserialized.";
                        return false;
                    }

                    var expectedHash = CryptoUtils.CalculateHash(entry);
                    if (!string.Equals(entry.EntryHash, expectedHash, StringComparison.Ordinal))
                    {
                        error = $"Invalid audit entry hash at sequence {entry.Sequence}.";
                        return false;
                    }

                    if (!string.Equals(entry.PreviousHash ?? string.Empty, previousHash, StringComparison.Ordinal))
                    {
                        error = $"Invalid audit chain at sequence {entry.Sequence}.";
                        return false;
                    }

                    previousHash = entry.EntryHash;
                }

                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool VerifyActionChain(out string error)
        {
            try
            {
                if (!File.Exists(_actionLogFile))
                {
                    error = "Action log does not exist.";
                    return false;
                }

                string previousHash = string.Empty;
                foreach (var line in File.ReadLines(_actionLogFile, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    var tx = JsonSerializer.Deserialize<TransactionRecord>(line, JsonOptions());
                    if (tx is null)
                    {
                        error = "Action entry could not be deserialized.";
                        return false;
                    }

                    var expectedHash = CryptoUtils.CalculateHash(tx);
                    if (!string.Equals(tx.EntryHash, expectedHash, StringComparison.Ordinal))
                    {
                        error = $"Invalid action entry hash at sequence {tx.Sequence}.";
                        return false;
                    }

                    if (!string.Equals(tx.PreviousHash ?? string.Empty, previousHash, StringComparison.Ordinal))
                    {
                        error = $"Invalid action chain at sequence {tx.Sequence}.";
                        return false;
                    }

                    previousHash = tx.EntryHash;
                }

                error = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public (bool Allowed, string Reason) ValidateExecutable(string executable, string[] arguments)
        {
            if (string.IsNullOrWhiteSpace(executable))
            {
                return (false, "Executable path is required.");
            }

            if (!Path.IsPathRooted(executable))
            {
                return (false, "Executable path must be absolute.");
            }

            if (!File.Exists(executable))
            {
                return (false, "Executable not found.");
            }

            var allowlist = LoadAllowlist();
            var normalizedExecutable = Path.GetFullPath(executable);
            var allowed = allowlist.Any(entry => string.Equals(Path.GetFullPath(entry.Path), normalizedExecutable, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                return (false, "Executable is not on the allowlist.");
            }

            return (true, "Allowlisted.");
        }

        public StartProcessResult StartProcess(StartProcessPayload payload)
        {
            var validation = ValidateExecutable(payload.Executable, payload.Arguments);
            if (!validation.Allowed)
            {
                throw new InvalidOperationException(validation.Reason);
            }

            var state = LoadState();
            if (string.Equals(state.CurrentState, "LOCKED", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Supervisor is locked and cannot execute new processes.");
            }

            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = payload.Executable,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                UseShellExecute = false,
                Arguments = string.Join(" ", payload.Arguments.Select(arg => EscapeArgument(arg)))
            };

            if (!string.IsNullOrWhiteSpace(payload.WorkingDirectory))
            {
                process.StartInfo.WorkingDirectory = payload.WorkingDirectory;
            }

            if (payload.Environment is not null)
            {
                foreach (var kvp in payload.Environment)
                {
                    process.StartInfo.Environment[kvp.Key] = kvp.Value;
                }
            }

            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start the requested process.");
            }

            if (!_jobManager.AssignProcess(process))
            {
                throw new InvalidOperationException("Failed to assign process to supervisor containment job object.");
            }

            var controlledProcess = new ControlledProcess
            {
                ProcessId = process.Id,
                Name = Path.GetFileName(payload.Executable),
                OwnerTransactionId = string.Empty,
                Status = "running",
                StartedAt = DateTimeOffset.UtcNow
            };

            state.ControlledProcesses.Add(controlledProcess);
            state.LastAction = $"Started process {controlledProcess.Name}:{controlledProcess.ProcessId}";
            WriteState(state);

            AppendAuditEntry(new AuditEntry
            {
                Event = "process_started",
                Severity = "INFO",
                Actor = "SupervisorService",
                Details = new Dictionary<string, object?>
                {
                    ["pid"] = controlledProcess.ProcessId,
                    ["executable"] = payload.Executable,
                    ["arguments"] = string.Join(' ', payload.Arguments)
                }
            });

            return new StartProcessResult
            {
                ProcessId = controlledProcess.ProcessId
            };
        }

        public void LockSupervisor(string reason)
        {
            var state = LoadState();
            state.CurrentState = "LOCKED";
            state.RequiresRecovery = true;
            state.LastAction = reason;
            WriteState(state);
            AppendAuditEntry(new AuditEntry
            {
                Event = "kill_switch_activated",
                Severity = "CRITICAL",
                Actor = "SupervisorService",
                Details = new Dictionary<string, object>
                {
                    ["reason"] = reason
                }
            });
        }

        public void UnlockSupervisor(string token)
        {
            if (!File.Exists(_recoveryTokenFile) || !File.ReadAllText(_recoveryTokenFile, Encoding.UTF8).Equals(token, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("Recovery token invalid or missing.");
            }

            var state = LoadState();
            state.CurrentState = "READY";
            state.RequiresRecovery = false;
            state.LastAction = "Recovery token accepted.";
            WriteState(state);
            AppendAuditEntry(new AuditEntry
            {
                Event = "recovery_authorized",
                Severity = "NOTICE",
                Actor = "SupervisorService",
                Details = new Dictionary<string, object>
                {
                    ["token_present"] = true
                }
            });
        }

        public string GenerateRecoveryToken()
        {
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(_recoveryTokenFile, token, Encoding.UTF8);
            return token;
        }

        public ProcessStatusResult GetStatusResult()
        {
            var state = LoadState();
            return new ProcessStatusResult
            {
                SupervisorState = state.CurrentState,
                ProcessCount = state.ControlledProcesses.Count,
                ControlledPids = state.ControlledProcesses.Select(p => p.ProcessId).ToArray()
            };
        }

        public void TerminateAllProcesses()
        {
            _jobManager.TerminateAll();
            var state = LoadState();
            state.ControlledProcesses.Clear();
            state.LastAction = "All contained child processes terminated.";
            WriteState(state);
            AppendAuditEntry(new AuditEntry
            {
                Event = "process_containment_terminated",
                Severity = "WARNING",
                Actor = "SupervisorService",
                Details = new Dictionary<string, object>
                {
                    ["process_count"] = state.ControlledProcesses.Count
                }
            });
        }

        public (bool Valid, string Message) VerifySupervisorHealth()
        {
            if (!VerifyAuditChain(out var auditError))
            {
                return (false, $"Audit verification failed: {auditError}");
            }

            if (!VerifyActionChain(out var actionError))
            {
                return (false, $"Action log verification failed: {actionError}");
            }

            return (true, "Supervisor audit and action logs are intact.");
        }

        private static JsonSerializerOptions JsonOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };
        }

        private void EnsureRuntimeDirectory()
        {
            Directory.CreateDirectory(_runtimeDirectory);
        }

        private static string? ReadPreviousHash(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var lines = File.ReadAllLines(path, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
            if (lines.Length == 0)
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(lines[^1]);
                if (doc.RootElement.TryGetProperty("entryHash", out var entryHash) || doc.RootElement.TryGetProperty("EntryHash", out entryHash))
                {
                    return entryHash.GetString();
                }
            }
            catch
            {
                return null;
            }

            return null;
        }

        private string EscapeArgument(string arg)
        {
            if (string.IsNullOrWhiteSpace(arg))
            {
                return "\"\"";
            }

            if (arg.Contains(' ') || arg.Contains('"'))
            {
                return "\"" + arg.Replace("\"", "\\\"") + "\"";
            }

            return arg;
        }

        private IEnumerable<AllowlistEntry> LoadAllowlist()
        {
            if (!File.Exists(_allowlistFile))
            {
                return Array.Empty<AllowlistEntry>();
            }

            var json = File.ReadAllText(_allowlistFile, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<AllowlistConfig>(json, JsonOptions());
            return config?.Entries ?? new List<AllowlistEntry>();
        }
    }

    internal sealed class StartProcessResult
    {
        [JsonPropertyName("process_id")]
        public int ProcessId { get; set; }
    }

    internal sealed class AllowlistConfig
    {
        [JsonPropertyName("entries")]
        public List<AllowlistEntry> Entries { get; set; } = new();
    }

    internal sealed class AllowlistEntry
    {
        [JsonPropertyName("path")]
        public string Path { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    internal static class CryptoUtils
    {
        public static void AddHashes(AuditEntry entry)
        {
            entry.PreviousHash = entry.PreviousHash ?? string.Empty;
            entry.EntryHash = CalculateHash(entry);
        }

        public static string CalculateHash<T>(T value)
        {
            var json = JsonSerializer.Serialize(value, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = false
            });

            using var sha256 = SHA256.Create();
            var bytes = Encoding.UTF8.GetBytes(json);
            return Convert.ToHexString(sha256.ComputeHash(bytes));
        }
    }
}
