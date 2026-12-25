using System.Text.Json;
using MrDeX.Core.Protocol;
using Xunit;

namespace MrDeX.Core.Tests;

internal static class Vectors
{
    private static readonly Lazy<JsonDocument> Doc = new(() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "test-vectors.json"))));

    public static JsonElement Root => Doc.Value.RootElement;

    public static IEnumerable<JsonElement> Array(string name) => Root.GetProperty(name).EnumerateArray();
}

/// <summary>Checks the C# implementation byte for byte against the vectors produced by the Python reference and used by Kotlin.</summary>
public class ProtocolVectorsTests
{
    [Fact]
    public void ConstantsMatch()
    {
        var c = Vectors.Root.GetProperty("constants");
        Assert.Equal(c.GetProperty("magic").GetInt32(), ProtocolConstants.Magic);
        Assert.Equal(c.GetProperty("headerSize").GetInt32(), ProtocolConstants.HeaderSize);
        Assert.Equal(c.GetProperty("maxPayload").GetInt32(), ProtocolConstants.MaxPayload);
        Assert.Equal(c.GetProperty("defaultPort").GetInt32(), ProtocolConstants.DefaultPort);
        foreach (var type in c.GetProperty("frameTypes").EnumerateObject())
        {
            // vector keys look like "HELLO_OK"; the C# enum members are "HelloOk"
            Assert.Equal(type.Value.GetInt32(), (int)Enum.Parse<FrameType>(type.Name.Replace("_", ""), ignoreCase: true));
        }
    }

    [Fact]
    public void ValidFramesEncodeAndDecode()
    {
        foreach (var f in Vectors.Array("frames"))
        {
            var seq = f.GetProperty("seq").GetUInt64();
            var type = (FrameType)f.GetProperty("type").GetInt32();
            var payload = Convert.FromHexString(f.GetProperty("payloadHex").GetString()!);
            var expected = f.GetProperty("frameHex").GetString()!;
            Assert.Equal(expected, Convert.ToHexStringLower(FrameCodec.Encode(type, seq, payload)));

            var reader = new FrameReader(new MemoryStream(Convert.FromHexString(expected)), seq);
            var frame = reader.ReadAsync().GetAwaiter().GetResult();
            Assert.NotNull(frame);
            Assert.Equal(type, frame!.Type);
            Assert.Equal(seq, frame.Seq);
            Assert.Equal(payload, frame.Payload);
            Assert.Null(reader.ReadAsync().GetAwaiter().GetResult());
        }
    }

    [Fact]
    public async Task InvalidFramesAreRejectedWithTheDocumentedCode()
    {
        var count = 0;
        foreach (var f in Vectors.Array("invalidFrames"))
        {
            count++;
            var name = f.GetProperty("name").GetString();
            var bytes = Convert.FromHexString(f.GetProperty("hex").GetString()!);
            var reader = new FrameReader(new MemoryStream(bytes), f.GetProperty("expectedSeq").GetUInt64());
            var ex = await Assert.ThrowsAsync<ProtocolException>(() => reader.ReadAsync());
            Assert.True(f.GetProperty("error").GetString() == ex.Code, $"{name}: expected {f.GetProperty("error").GetString()}, got {ex.Code}");
        }

        Assert.True(count >= 10);
    }

    [Fact]
    public void DataChunksMatch()
    {
        foreach (var c in Vectors.Array("dataChunks"))
        {
            var id = c.GetProperty("transferId").GetUInt32();
            var offset = c.GetProperty("offset").GetUInt64();
            var data = Convert.FromHexString(c.GetProperty("dataHex").GetString()!);
            var payload = Convert.FromHexString(c.GetProperty("payloadHex").GetString()!);
            Assert.Equal(payload, DataChunk.Encode(id, offset, data));
            var parsed = DataChunk.Parse(payload);
            Assert.Equal(id, parsed.TransferId);
            Assert.Equal(offset, parsed.Offset);
            Assert.Equal(data, payload[parsed.DataStart..]);
        }
    }

    [Fact]
    public void DataChunkRejectsShortPayloadAndHugeOffset()
    {
        Assert.Equal("bad_request", Assert.Throws<ProtocolException>(() => DataChunk.Parse(new byte[11])).Code);
        var huge = new byte[12];
        huge[4] = 0x80;
        Assert.Equal("bad_request", Assert.Throws<ProtocolException>(() => DataChunk.Parse(huge)).Code);
    }

    [Fact]
    public void CommitAndSasMatch()
    {
        foreach (var c in Vectors.Array("commit"))
        {
            var nonce = Convert.FromHexString(c.GetProperty("nonceHex").GetString()!);
            Assert.Equal(c.GetProperty("commitHex").GetString(), Convert.ToHexStringLower(PairingCrypto.Commit(nonce)));
        }

        foreach (var s in Vectors.Array("sas"))
        {
            byte[] Hex(string key) => Convert.FromHexString(s.GetProperty(key).GetString()!);
            var code = PairingCrypto.Sas(Hex("fpPcHex"), Hex("fpPhHex"), Hex("noncePcHex"), Hex("noncePhHex"));
            Assert.Equal(s.GetProperty("sas").GetString(), code);
            Assert.Equal(6, code.Length);
        }
    }

    [Fact]
    public void Sha256KnownAnswers()
    {
        foreach (var s in Vectors.Array("sha256"))
        {
            var input = System.Text.Encoding.UTF8.GetBytes(s.GetProperty("inputUtf8").GetString()!);
            Assert.Equal(s.GetProperty("hex").GetString(), Convert.ToHexStringLower(PairingCrypto.Sha256(input)));
        }
    }

    [Fact]
    public void RelativePathRules()
    {
        var paths = Vectors.Root.GetProperty("relativePaths");
        foreach (var p in paths.GetProperty("valid").EnumerateArray())
        {
            var path = p.GetString()!;
            Assert.Equal(path.Length == 0 ? [] : path.Split('/'), PathRules.SplitRelative(path));
        }

        foreach (var p in paths.GetProperty("invalid").EnumerateArray())
        {
            var ex = Assert.Throws<ProtocolException>(() => PathRules.SplitRelative(p.GetString()!));
            Assert.Equal("bad_request", ex.Code);
        }
    }

    [Fact]
    public void PackageNameRules()
    {
        var names = Vectors.Root.GetProperty("packageNames");
        foreach (var n in names.GetProperty("valid").EnumerateArray())
        {
            Assert.True(PathRules.IsValidPackageName(n.GetString()!), n.GetString());
        }

        foreach (var n in names.GetProperty("invalid").EnumerateArray())
        {
            Assert.False(PathRules.IsValidPackageName(n.GetString()!), n.GetString());
        }
    }

    [Fact]
    public void WindowsFileNameSanitizer()
    {
        foreach (var w in Vectors.Array("windowsNames"))
        {
            Assert.Equal(w.GetProperty("output").GetString(), WindowsFileNames.Sanitize(w.GetProperty("input").GetString()!));
        }
    }
}

public class FrameStreamTests
{
    [Fact]
    public async Task WriterNumbersFramesAndReaderAcceptsThem()
    {
        var stream = new MemoryStream();
        var writer = new FrameWriter(stream);
        await writer.WriteAsync(FrameType.Ping, ReadOnlyMemory<byte>.Empty);
        await writer.WriteAsync(FrameType.Request, "{}"u8.ToArray());
        await writer.WriteAsync(FrameType.Bye, ReadOnlyMemory<byte>.Empty);

        stream.Position = 0;
        var reader = new FrameReader(stream);
        Assert.Equal(1UL, (await reader.ReadAsync())!.Seq);
        Assert.Equal(2UL, (await reader.ReadAsync())!.Seq);
        Assert.Equal(3UL, (await reader.ReadAsync())!.Seq);
        Assert.Null(await reader.ReadAsync());
    }

    [Fact]
    public async Task ReplayedFrameIsRejected()
    {
        var one = FrameCodec.Encode(FrameType.Ping, 1, []);
        var reader = new FrameReader(new MemoryStream([.. one, .. one]));
        Assert.NotNull(await reader.ReadAsync());
        var ex = await Assert.ThrowsAsync<ProtocolException>(() => reader.ReadAsync());
        Assert.Equal("bad_seq", ex.Code);
    }

    [Fact]
    public async Task ConcurrentWritersNeverInterleave()
    {
        var stream = new MemoryStream();
        var writer = new FrameWriter(stream);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() => writer.WriteAsync(FrameType.Event, new byte[100 + i]))));

        stream.Position = 0;
        var reader = new FrameReader(stream);
        ulong expected = 1;
        while (await reader.ReadAsync() is { } frame)
        {
            Assert.Equal(expected++, frame.Seq);
        }

        Assert.Equal(51UL, expected);
    }
}

public class MessageTests
{
    [Fact]
    public void HelloRoundTripsAndDefaultsToSession()
    {
        var hello = Wire.Decode<HelloMessage>("""{"protocol":1,"role":"windows","name":"PC","appVersion":"1.0.0"}"""u8);
        Assert.Equal("session", hello.Mode);
    }

    [Theory]
    [InlineData("""{"protocol":1,"role":"windows","name":"PC","appVersion":"1.0.0","extra":true}""")]
    [InlineData("""{"protocol":1,"role":"windows","name":"PC"}""")]
    [InlineData("""{"protocol":"1","role":"windows","name":"PC","appVersion":"1.0.0"}""")]
    [InlineData("""{"Protocol":1,"role":"windows","name":"PC","appVersion":"1.0.0"}""")]
    [InlineData("not json")]
    public void StrictDecodingRejectsMalformedMessages(string json)
    {
        var ex = Assert.Throws<ProtocolException>(() => Wire.Decode<HelloMessage>(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal("bad_request", ex.Code);
    }

    [Fact]
    public void NullFieldsAreOmittedWhenEncoding()
    {
        var json = System.Text.Encoding.UTF8.GetString(Wire.Encode(new PairMessage { Step = "commit", Commit = new string('a', 64) }));
        Assert.Equal($$"""{"step":"commit","commit":"{{new string('a', 64)}}"}""", json);
    }

    [Fact]
    public void ResponseWithErrorDecodes()
    {
        var r = Wire.Decode<RpcResponse>("""{"id":4,"ok":false,"error":{"code":"not_found","message":"Not found"}}"""u8);
        Assert.False(r.Ok);
        Assert.Equal("not_found", r.Error!.Code);
    }

    [Fact]
    public void PairingNonceParsingIsStrict()
    {
        Assert.Equal(32, PairingCrypto.ParseHex32(new string('a', 64)).Length);
        Assert.Throws<ProtocolException>(() => PairingCrypto.ParseHex32(new string('a', 63)));
        Assert.Throws<ProtocolException>(() => PairingCrypto.ParseHex32(new string('z', 64)));
        Assert.Throws<ProtocolException>(() => PairingCrypto.ParseHex32(null));
    }
}
