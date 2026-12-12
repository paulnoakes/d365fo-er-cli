using System.Text.Json;
using System.Text.Json.Serialization;

namespace D365FO.Er.Cli;

/// <summary>
/// The JSON shape every command returns, so people and AI agents can rely on it.
/// Success: { "ok": true,  "command": "...", "data": { ... } }
/// Failure: { "ok": false, "command": "...", "error": { "code": "...", "message": "..." } }
/// </summary>
public sealed record Envelope(
    bool Ok,
    string Command,
    object? Data = null,
    EnvelopeError? Error = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        // Output goes to a terminal or an agent, not into a web page, so keep
        // characters like ' and + readable instead of escaping them as '.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Envelope Success(string command, object data) => new(true, command, data);

    public static Envelope Failure(string command, string code, string message) =>
        new(false, command, Error: new EnvelopeError(code, message));

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>A machine-readable error code plus a human-readable message.</summary>
public sealed record EnvelopeError(string Code, string Message);
