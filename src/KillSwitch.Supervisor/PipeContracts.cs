using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KillSwitch.Supervisor
{
    internal sealed class PipeRequest
    {
        [JsonPropertyName("request_id")]
        public string RequestId { get; set; } = Guid.NewGuid().ToString("N");

        [JsonPropertyName("operation")]
        public string Operation { get; set; } = string.Empty;

        [JsonPropertyName("sender")]
        public string? Sender { get; set; }

        [JsonPropertyName("payload")]
        public JsonElement Payload { get; set; }
    }

    internal sealed class PipeResponse
    {
        [JsonPropertyName("request_id")]
        public string RequestId { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = "ok";

        [JsonPropertyName("result")]
        public object? Result { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }

    internal sealed class StartProcessPayload
    {
        [JsonPropertyName("executable")]
        public string Executable { get; set; } = string.Empty;

        [JsonPropertyName("arguments")]
        public string[] Arguments { get; set; } = Array.Empty<string>();

        [JsonPropertyName("working_directory")]
        public string? WorkingDirectory { get; set; }

        [JsonPropertyName("environment")]
        public Dictionary<string, string>? Environment { get; set; }
    }

    internal sealed class ProcessStatusResult
    {
        [JsonPropertyName("supervisor_state")]
        public string SupervisorState { get; set; } = string.Empty;

        [JsonPropertyName("process_count")]
        public int ProcessCount { get; set; }

        [JsonPropertyName("controlled_pids")]
        public int[] ControlledPids { get; set; } = Array.Empty<int>();
    }
}
