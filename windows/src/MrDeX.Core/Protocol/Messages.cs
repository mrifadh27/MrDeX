using System.Text.Json;
using System.Text.Json.Serialization;

namespace MrDeX.Core.Protocol;

public sealed record HelloMessage
{
    public required int Protocol { get; init; }
    public required string Role { get; init; }
    public required string Name { get; init; }
    public required string AppVersion { get; init; }
    public string Mode { get; init; } = "session";
}

public sealed record HelloOk
{
    public required int Protocol { get; init; }
    public required string Name { get; init; }
    public required string AndroidVersion { get; init; }
    public required int Sdk { get; init; }
    public required string AppVersion { get; init; }
    public required long ServerTimeMs { get; init; }
    public required string[] Capabilities { get; init; }
}

public sealed record PairMessage
{
    public required string Step { get; init; }
    public string? Commit { get; init; }
    public string? Nonce { get; init; }
    public bool? Accepted { get; init; }
}

public sealed record RpcErrorInfo
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}

public sealed record RpcResponse
{
    public required long Id { get; init; }
    public required bool Ok { get; init; }
    public JsonElement? Result { get; init; }
    public RpcErrorInfo? Error { get; init; }
}

/// <summary>An EVENT frame. Only the fields relevant to the named event are set.</summary>
public sealed record PhoneEvent
{
    public required string Event { get; init; }
    public long? TransferId { get; init; }
    public string? Sha256 { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }
    public string? Reason { get; init; }
}

/// <summary>An operation the phone answered with ok=false.</summary>
public sealed class RpcException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Strict JSON: unknown members and missing required members are rejected, like the schema.</summary>
public static class Wire
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict, // "1" is not a number
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredProperties = true,
        RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T Decode<T>(ReadOnlySpan<byte> payload)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payload, Options)
                ?? throw new ProtocolException("bad_request", "Empty message");
        }
        catch (JsonException)
        {
            throw new ProtocolException("bad_request", "Malformed message");
        }
    }
}
