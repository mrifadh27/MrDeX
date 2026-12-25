using System.Buffers.Binary;

namespace MrDeX.Core.Protocol;

/// <summary>Constants from shared/protocol/PROTOCOL.md. Keep in sync with gen_vectors.py.</summary>
public static class ProtocolConstants
{
    public const int Version = 1;
    public const ushort Magic = 0x4D58;
    public const int HeaderSize = 18;
    public const int MaxPayload = 1_048_576;
    public const int DefaultPort = 47653;
    public const int DataPrefixSize = 12;
    public const int DataChunkSize = 262_144;
}

public enum FrameType : byte
{
    Hello = 1,
    HelloOk = 2,
    Pair = 3,
    Request = 4,
    Response = 5,
    Data = 6,
    Event = 7,
    Ping = 8,
    Pong = 9,
    Bye = 10,
    Error = 11,
}

/// <summary>Code is one of the stable lowercase identifiers in PROTOCOL.md (for example "bad_magic").</summary>
public sealed class ProtocolException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}

public sealed record Frame(FrameType Type, ulong Seq, byte[] Payload);

public readonly record struct FrameHeader(FrameType Type, int Length, ulong Seq);

public static class FrameCodec
{
    public static byte[] Encode(FrameType type, ulong seq, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ProtocolConstants.MaxPayload)
        {
            throw new ArgumentException("payload too large", nameof(payload));
        }

        var buffer = new byte[ProtocolConstants.HeaderSize + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(0, 2), ProtocolConstants.Magic);
        buffer[2] = ProtocolConstants.Version;
        buffer[3] = (byte)type;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4, 2), 0);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(6, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(10, 8), seq);
        payload.CopyTo(buffer.AsSpan(ProtocolConstants.HeaderSize));
        return buffer;
    }

    /// <summary>Validation order is normative: magic, version, type, flags, length, seq.</summary>
    public static FrameHeader ParseHeader(ReadOnlySpan<byte> header, ulong expectedSeq)
    {
        if (header.Length < ProtocolConstants.HeaderSize)
        {
            throw new ProtocolException("truncated");
        }

        var magic = BinaryPrimitives.ReadUInt16BigEndian(header[..2]);
        var version = header[2];
        var typeCode = header[3];
        var flags = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(4, 2));
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(6, 4));
        var seq = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(10, 8));

        if (magic != ProtocolConstants.Magic) throw new ProtocolException("bad_magic");
        if (version != ProtocolConstants.Version) throw new ProtocolException("bad_version");
        if (typeCode is < 1 or > 11) throw new ProtocolException("bad_type");
        if (flags != 0) throw new ProtocolException("bad_flags");
        if (length > ProtocolConstants.MaxPayload) throw new ProtocolException("too_large");
        if (seq != expectedSeq) throw new ProtocolException("bad_seq");
        return new FrameHeader((FrameType)typeCode, (int)length, seq);
    }
}

/// <summary>Reads frames and enforces a strictly increasing sequence (replay and reorder protection).</summary>
public sealed class FrameReader(Stream input, ulong startSeq = 1)
{
    private ulong _expected = startSeq;

    /// <summary>Returns null on a clean end of stream (no byte of a new frame was received).</summary>
    public async Task<Frame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var header = new byte[ProtocolConstants.HeaderSize];
        var first = await input.ReadAsync(header.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (first == 0)
        {
            return null;
        }

        await ReadFullyAsync(header.AsMemory(1), cancellationToken).ConfigureAwait(false);
        var parsed = FrameCodec.ParseHeader(header, _expected);
        var payload = new byte[parsed.Length];
        await ReadFullyAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        _expected++;
        return new Frame(parsed.Type, parsed.Seq, payload);
    }

    private async Task ReadFullyAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var n = await input.ReadAsync(buffer[done..], cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                throw new ProtocolException("truncated");
            }

            done += n;
        }
    }
}

/// <summary>Thread-safe: frames written from different tasks never interleave and are numbered consecutively.</summary>
public sealed class FrameWriter(Stream output, ulong startSeq = 1)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ulong _seq = startSeq;

    public async Task WriteAsync(FrameType type, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = FrameCodec.Encode(type, _seq, payload.Span);
            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            _seq++;
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>DATA frame payload: transferId (u32) | offset (u64) | bytes.</summary>
public static class DataChunk
{
    public readonly record struct Parsed(uint TransferId, ulong Offset, int DataStart);

    public static byte[] Encode(uint transferId, ulong offset, ReadOnlySpan<byte> data)
    {
        var buffer = new byte[ProtocolConstants.DataPrefixSize + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(0, 4), transferId);
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(4, 8), offset);
        data.CopyTo(buffer.AsSpan(ProtocolConstants.DataPrefixSize));
        return buffer;
    }

    public static Parsed Parse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < ProtocolConstants.DataPrefixSize)
        {
            throw new ProtocolException("bad_request", "DATA frame too short");
        }

        var id = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
        var offset = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(4, 8));
        if (offset > long.MaxValue)
        {
            throw new ProtocolException("bad_request", "Offset out of range");
        }

        return new Parsed(id, offset, ProtocolConstants.DataPrefixSize);
    }
}
