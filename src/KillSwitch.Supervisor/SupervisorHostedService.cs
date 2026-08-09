using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KillSwitch.Supervisor
{
    internal sealed class SupervisorHostedService : BackgroundService
    {
        private readonly SupervisorCore _core;
        private readonly ILogger<SupervisorHostedService> _logger;
        private const string PipeName = "KillSwitchSupervisorPipe";

        public SupervisorHostedService(SupervisorCore core, ILogger<SupervisorHostedService> logger)
        {
            _core = core ?? throw new ArgumentNullException(nameof(core));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _core.AppendAuditEntry(new AuditEntry
            {
                Event = "service_started",
                Severity = "NOTICE",
                Actor = "SupervisorService",
                Details = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["timestamp"] = DateTime.UtcNow.ToString("o")
                }
            });

            while (!stoppingToken.IsCancellationRequested)
            {
                using var pipeServer = CreateNamedPipeServer();
                try
                {
                    await pipeServer.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                    _ = HandleClientAsync(pipeServer, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed while waiting for named pipe connection.");
                }
            }
        }

        private NamedPipeServerStream CreateNamedPipeServer()
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));

            var server = new NamedPipeServerStream(
                PipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Message,
                PipeOptions.Asynchronous,
                4096,
                4096);
            server.SetAccessControl(security);
            return server;
        }

        private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
                var requestJson = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestJson))
                {
                    return;
                }

                var request = JsonSerializer.Deserialize<PipeRequest>(requestJson, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (request is null)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new PipeResponse
                    {
                        Status = "error",
                        Error = "Invalid request format."
                    })).ConfigureAwait(false);
                    return;
                }

                var response = await ProcessRequestAsync(request).ConfigureAwait(false);
                response.RequestId = request.RequestId;
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    WriteIndented = false
                })).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing named pipe request.");
            }
            finally
            {
                try
                {
                    pipe.Disconnect();
                }
                catch
                {
                    // ignore cleanup errors
                }
            }
        }

        private Task<PipeResponse> ProcessRequestAsync(PipeRequest request)
        {
            try
            {
                return request.Operation.ToLowerInvariant() switch
                {
                    "status" => Task.FromResult(new PipeResponse { Status = "ok", Result = _core.GetStatusResult() }),
                    "verify_audit" => Task.FromResult(VerifyChainResponse(request.RequestId)),
                    "start_process" => Task.FromResult(StartProcessResponse(request)),
                    "kill" => Task.FromResult(KillResponse()),
                    "unlock" => Task.FromResult(UnlockResponse(request)),
                    _ => Task.FromResult(new PipeResponse { Status = "error", Error = $"Unknown operation '{request.Operation}'." })
                };
            }
            catch (Exception ex)
            {
                return Task.FromResult(new PipeResponse { Status = "error", Error = ex.Message });
            }
        }

        private PipeResponse VerifyChainResponse(string requestId)
        {
            if (!_core.VerifyAuditChain(out var auditError))
            {
                return new PipeResponse { Status = "error", Error = auditError };
            }

            if (!_core.VerifyActionChain(out var actionError))
            {
                return new PipeResponse { Status = "error", Error = actionError };
            }

            return new PipeResponse { Status = "ok", Result = new { verified = true } };
        }

        private PipeResponse StartProcessResponse(PipeRequest request)
        {
            var payload = JsonSerializer.Deserialize<StartProcessPayload>(request.Payload.GetRawText(), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (payload is null)
            {
                return new PipeResponse { Status = "error", Error = "Missing start process payload." };
            }

            var result = _core.StartProcess(payload);
            return new PipeResponse { Status = "ok", Result = result };
        }

        private PipeResponse KillResponse()
        {
            _core.LockSupervisor("Kill switch activated via named pipe command.");
            _core.TerminateAllProcesses();
            return new PipeResponse { Status = "ok", Result = new { locked = true } };
        }

        private PipeResponse UnlockResponse(PipeRequest request)
        {
            if (!request.Payload.TryGetProperty("token", out var tokenElement))
            {
                return new PipeResponse { Status = "error", Error = "Missing recovery token." };
            }

            var token = tokenElement.GetString() ?? string.Empty;
            _core.UnlockSupervisor(token);
            return new PipeResponse { Status = "ok", Result = new { unlocked = true } };
        }
    }
}
