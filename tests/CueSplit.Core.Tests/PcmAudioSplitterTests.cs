using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CueSplit.Core.Audio;
using CueSplit.Core.Audio.Pcm;

namespace CueSplit.Core.Tests;

public class PcmAudioSplitterTests : IDisposable
{
    private static readonly TrackMetadata Metadata = new(1, 1, "Title", "Artist", null, null, null, null);

    private readonly PcmAudioSplitter _splitter = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cuesplit-pcm-tests", Guid.NewGuid().ToString("N"));

    public PcmAudioSplitterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Split_Wav16BitStereo_ThreeRanges_AreSampleExact_AndOutputsProbeCorrectly()
    {
        const int sampleRate = 8000;
        const int channels = 2;
        const int bits = 16;
        const int blockAlign = channels * (bits / 8);
        const int frames = 300;
        byte[] pcm = MakePattern(frames * blockAlign, seed: 3);
        string source = TempPath("album.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels, sampleRate, bits));

        Assert.True(_splitter.CanHandle(source));

        AudioSourceInfo sourceInfo = await _splitter.ProbeAsync(source);
        Assert.Equal(Path.GetFullPath(source), sourceInfo.FilePath);
        Assert.Equal(frames, sourceInfo.TotalSamples);
        Assert.Equal(sampleRate, sourceInfo.SampleRate);
        Assert.Equal(channels, sourceInfo.Channels);
        Assert.Equal(bits, sourceInfo.BitsPerSample);
        Assert.Equal("pcm_s16le", sourceInfo.Codec);
        Assert.Equal(TimeSpan.FromSeconds(frames / (double)sampleRate), sourceInfo.Duration);

        (int Start, int End)[] ranges = [(0, 100), (100, 250), (250, 300)];
        for (int i = 0; i < ranges.Length; i++)
        {
            string output = TempPath($"track{i + 1:00}.wav");
            await _splitter.SplitAsync(
                source,
                output,
                FramesToTime(ranges[i].Start, sampleRate),
                FramesToTime(ranges[i].End, sampleRate),
                Metadata);

            byte[] bytes = File.ReadAllBytes(output);
            List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
            Assert.Collection(
                chunks,
                fmtChunk => Assert.Equal("fmt ", fmtChunk.Id),
                listChunk => Assert.Equal("LIST", listChunk.Id),
                dataChunk => Assert.Equal("data", dataChunk.Id));

            (string Id, int Offset, int Size) fmt = chunks[0];
            Assert.Equal(16, fmt.Size);
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset)));
            Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 2)));
            Assert.Equal(sampleRate, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(fmt.Offset + 4)));
            Assert.Equal(
                (uint)(sampleRate * blockAlign),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(fmt.Offset + 8)));
            Assert.Equal(blockAlign, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 12)));
            Assert.Equal(bits, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 14)));

            (string Id, int Offset, int Size) data = chunks[2];
            int expectedLength = (ranges[i].End - ranges[i].Start) * blockAlign;
            Assert.Equal(expectedLength, data.Size);
            Assert.Equal(
                pcm.AsSpan(ranges[i].Start * blockAlign, expectedLength).ToArray(),
                bytes.AsSpan(data.Offset, data.Size).ToArray());

            AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
            Assert.Equal(Path.GetFullPath(output), outputInfo.FilePath);
            Assert.Equal(ranges[i].End - ranges[i].Start, outputInfo.TotalSamples);
            Assert.Equal(sampleRate, outputInfo.SampleRate);
            Assert.Equal(channels, outputInfo.Channels);
            Assert.Equal(bits, outputInfo.BitsPerSample);
            Assert.Equal("pcm_s16le", outputInfo.Codec);
        }
    }

    [Theory]
    [InlineData(1, 8, 1, "pcm_u8")]
    [InlineData(1, 24, 2, "pcm_s24le")]
    [InlineData(1, 32, 2, "pcm_s32le")]
    [InlineData(3, 32, 2, "pcm_f32le")]
    [InlineData(3, 64, 1, "pcm_f64le")]
    public async Task Split_WavFormats_AreSampleExact(int formatTag, int bits, int channels, string expectedCodec)
    {
        const int sampleRate = 8000;
        const int frames = 40;
        int blockAlign = channels * (bits / 8);
        byte[] pcm = MakePattern(frames * blockAlign, seed: bits);
        string source = TempPath($"fmt-{expectedCodec}.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels, sampleRate, bits, formatTag: (ushort)formatTag));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal(expectedCodec, info.Codec);
        Assert.Equal(bits, info.BitsPerSample);
        Assert.Equal(channels, info.Channels);
        Assert.Equal(sampleRate, info.SampleRate);
        Assert.Equal(frames, info.TotalSamples);

        string output = TempPath($"out-{expectedCodec}.wav");
        await _splitter.SplitAsync(source, output, FramesToTime(5, sampleRate), FramesToTime(30, sampleRate), Metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
        (string Id, int Offset, int Size) fmt = chunks[0];
        (string Id, int Offset, int Size) data = chunks.Single(c => c.Id == "data");

        Assert.Equal("fmt ", fmt.Id);
        Assert.Equal(new[] { "fmt ", "LIST", "data" }, chunks.Select(c => c.Id).ToArray());
        Assert.Equal(formatTag == 3 ? 18 : 16, fmt.Size);
        Assert.Equal(formatTag, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset)));
        Assert.Equal(bits, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 14)));
        if (formatTag == 3)
        {
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 16)));
        }

        int expectedBytes = 25 * blockAlign;
        Assert.Equal(expectedBytes, data.Size);
        Assert.Equal(pcm.AsSpan(5 * blockAlign, expectedBytes).ToArray(), bytes.AsSpan(data.Offset, data.Size).ToArray());

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(25, outputInfo.TotalSamples);
        Assert.Equal(expectedCodec, outputInfo.Codec);
        Assert.Equal(bits, outputInfo.BitsPerSample);
        Assert.Equal(channels, outputInfo.Channels);
    }

    [Theory]
    [InlineData(1, 24, 2, "pcm_s24le")]
    [InlineData(3, 32, 2, "pcm_f32le")]
    [InlineData(1, 16, 1, "pcm_s16le")]
    public async Task Split_WavExtensible_UsesContainerWidthAndWritesCanonicalWav(
        int subFormatTag,
        int bits,
        int channels,
        string expectedCodec)
    {
        const int sampleRate = 8000;
        const int frames = 60;
        int blockAlign = channels * (bits / 8);
        byte[] pcm = MakePattern(frames * blockAlign, seed: 11);
        string source = TempPath($"extensible-{expectedCodec}.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels, sampleRate, bits, extensibleSubFormat: (ushort)subFormatTag));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal(expectedCodec, info.Codec);
        Assert.Equal(bits, info.BitsPerSample);
        Assert.Equal(channels, info.Channels);
        Assert.Equal(frames, info.TotalSamples);

        string output = TempPath($"extensible-out-{expectedCodec}.wav");
        await _splitter.SplitAsync(source, output, FramesToTime(10, sampleRate), FramesToTime(45, sampleRate), Metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
        (string Id, int Offset, int Size) fmt = chunks[0];
        (string Id, int Offset, int Size) data = chunks.Single(c => c.Id == "data");

        Assert.Equal("fmt ", fmt.Id);
        Assert.Equal(new[] { "fmt ", "LIST", "data" }, chunks.Select(c => c.Id).ToArray());
        Assert.Equal(subFormatTag == 3 ? 18 : 16, fmt.Size);
        Assert.Equal(subFormatTag, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset)));
        Assert.Equal(bits, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(fmt.Offset + 14)));

        int expectedBytes = 35 * blockAlign;
        Assert.Equal(expectedBytes, data.Size);
        Assert.Equal(pcm.AsSpan(10 * blockAlign, expectedBytes).ToArray(), bytes.AsSpan(data.Offset, data.Size).ToArray());

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(expectedCodec, outputInfo.Codec);
        Assert.Equal(35, outputInfo.TotalSamples);
    }

    [Fact]
    public async Task Split_WavWithOddJunkAndListChunksBeforeAndAfterData_SkipsThemCorrectly()
    {
        const int sampleRate = 8000;
        const int frames = 80;
        byte[] pcm = MakePattern(frames * 2, seed: 21);
        byte[] listPayload = Encoding.ASCII.GetBytes("INFOISFT\u0005\u0000\u0000\u0000test"); // odd length payload
        (string Id, byte[] Payload)[] beforeData =
        [
            ("JUNK", [0xAA, 0xBB, 0xCC]),
            ("LIST", listPayload),
            ("fact", [0x50, 0x00, 0x00, 0x00]),
        ];
        (string Id, byte[] Payload)[] afterData =
        [
            ("LIST", [1, 2, 3]),
        ];

        string source = TempPath("with-chunks.wav");
        File.WriteAllBytes(
            source,
            BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16, chunksBeforeData: beforeData, chunksAfterData: afterData));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal(frames, info.TotalSamples);
        Assert.Equal("pcm_s16le", info.Codec);

        string output = TempPath("with-chunks-out.wav");
        await _splitter.SplitAsync(source, output, FramesToTime(20, sampleRate), null, Metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
        Assert.Equal(new[] { "fmt ", "LIST", "data" }, chunks.Select(c => c.Id).ToArray());
        (string Id, int Offset, int Size) data = chunks[2];
        Assert.Equal(60 * 2, data.Size);
        Assert.Equal(pcm.AsSpan(20 * 2).ToArray(), bytes.AsSpan(data.Offset, data.Size).ToArray());
    }

    [Fact]
    public async Task Split_Wav_EmbedsListInfoTags_AndProbeReadsThemBack()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(40 * 2, seed: 81);
        string source = TempPath("tags.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        var metadata = new TrackMetadata(3, 12, "Café Song", "Björk", "Albüm", "Album Ärtist", "Jazz", "2024");
        string output = TempPath("tags-out.wav");

        await _splitter.SplitAsync(source, output, TimeSpan.Zero, null, metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
        Assert.Equal(new[] { "fmt ", "LIST", "data" }, chunks.Select(c => c.Id).ToArray());
        (string Id, int Offset, int Size) list = chunks[1];
        Dictionary<string, string> info = ReadInfoChunk(bytes, list.Offset, list.Size);
        Assert.Equal("Café Song", info["INAM"]);
        Assert.Equal("Björk", info["IART"]);
        Assert.Equal("Albüm", info["IPRD"]);
        Assert.Equal("2024", info["ICRD"]);
        Assert.Equal("Jazz", info["IGNR"]);
        Assert.Equal("03/12", info["IPRT"]);

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(40, outputInfo.TotalSamples);
        Assert.Equal("Café Song", outputInfo.Tags["title"]);
        Assert.Equal("Björk", outputInfo.Tags["artist"]);
        Assert.Equal("Albüm", outputInfo.Tags["album"]);
        Assert.Equal("2024", outputInfo.Tags["date"]);
        Assert.Equal("Jazz", outputInfo.Tags["genre"]);
        Assert.Equal("03/12", outputInfo.Tags["track"]);
    }

    [Fact]
    public async Task Split_Aiff_EmbedsId3Tags_AndProbeReadsThemBack()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(40 * 2, seed: 82);
        string source = TempPath("tags.aiff");
        File.WriteAllBytes(source, BuildAiff(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        var metadata = new TrackMetadata(3, 12, "Café Song", "Björk", "Albüm", "Album Ärtist", "Jazz", "2024");
        string output = TempPath("tags-out.aiff");

        await _splitter.SplitAsync(source, output, TimeSpan.Zero, null, metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadIffChunks(bytes, out string formType);
        Assert.Equal("AIFF", formType);
        Assert.Equal(new[] { "COMM", "ID3 ", "SSND" }, chunks.Select(c => c.Id).ToArray());
        (string Id, int Offset, int Size) id3 = chunks[1];
        Assert.Equal("ID3", Encoding.ASCII.GetString(bytes, id3.Offset, 3));
        Assert.Equal(4, bytes[id3.Offset + 3]);

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(40, outputInfo.TotalSamples);
        Assert.Equal("Café Song", outputInfo.Tags["title"]);
        Assert.Equal("Björk", outputInfo.Tags["artist"]);
        Assert.Equal("Albüm", outputInfo.Tags["album"]);
        Assert.Equal("Album Ärtist", outputInfo.Tags["album_artist"]);
        Assert.Equal("2024", outputInfo.Tags["date"]);
        Assert.Equal("Jazz", outputInfo.Tags["genre"]);
        Assert.Equal("03/12", outputInfo.Tags["track"]);
    }

    [Fact]
    public async Task Split_EmptyMetadata_OmitsTagChunks()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(20 * 2, seed: 83);
        var blank = new TrackMetadata(0, 0, string.Empty, string.Empty, null, null, null, null);

        string wavSource = TempPath("blank.wav");
        File.WriteAllBytes(wavSource, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string wavOutput = TempPath("blank-out.wav");
        await _splitter.SplitAsync(wavSource, wavOutput, TimeSpan.Zero, null, blank);
        Assert.Equal(new[] { "fmt ", "data" }, ReadWavChunks(File.ReadAllBytes(wavOutput)).Select(c => c.Id).ToArray());

        string aiffSource = TempPath("blank.aiff");
        File.WriteAllBytes(aiffSource, BuildAiff(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string aiffOutput = TempPath("blank-out.aiff");
        await _splitter.SplitAsync(aiffSource, aiffOutput, TimeSpan.Zero, null, blank);
        Assert.Equal(new[] { "COMM", "SSND" }, ReadIffChunks(File.ReadAllBytes(aiffOutput), out _).Select(c => c.Id).ToArray());
    }

    [Fact]
    public async Task ProbeAsync_ReadsWavInfoTags_IncludingAfterAudio()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(30 * 2, seed: 84);
        byte[] infoPayload = BuildInfoPayload(
            ("INAM", "Info Title"),
            ("IART", "Info Artist"),
            ("IPRD", "Info Album"),
            ("ICRD", "1999"),
            ("IGNR", "Rock"),
            ("ITRK", "02/10"));
        string wavBefore = TempPath("src-info-before.wav");
        File.WriteAllBytes(
            wavBefore,
            BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16, chunksBeforeData: [("LIST", infoPayload)]));
        string wavAfter = TempPath("src-info-after.wav");
        File.WriteAllBytes(
            wavAfter,
            BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16, chunksAfterData: [("LIST", infoPayload)]));

        foreach (string path in new[] { wavBefore, wavAfter })
        {
            AudioSourceInfo info = await _splitter.ProbeAsync(path);
            Assert.Equal(30, info.TotalSamples);
            Assert.Equal("Info Title", info.Tags["title"]);
            Assert.Equal("Info Artist", info.Tags["artist"]);
            Assert.Equal("Info Album", info.Tags["album"]);
            Assert.Equal("1999", info.Tags["date"]);
            Assert.Equal("Rock", info.Tags["genre"]);
            Assert.Equal("02/10", info.Tags["track"]);
        }
    }

    [Fact]
    public async Task ProbeAsync_ReadsWavId3Chunk_WithUtf16Frames()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(30 * 2, seed: 85);
        byte[] id3 = BuildId3v23(
            ("TIT2", "Id3 Title"),
            ("TPE1", "Id3 Artist"),
            ("TALB", "Id3 Album"),
            ("TPE2", "Id3 Album Artist"),
            ("TYER", "2001"),
            ("TCON", "Ambient"),
            ("TRCK", "04/09"));
        string source = TempPath("src-id3.wav");
        File.WriteAllBytes(
            source,
            BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16, chunksBeforeData: [("id3 ", id3)]));

        AudioSourceInfo info = await _splitter.ProbeAsync(source);

        Assert.Equal(30, info.TotalSamples);
        Assert.Equal("Id3 Title", info.Tags["title"]);
        Assert.Equal("Id3 Artist", info.Tags["artist"]);
        Assert.Equal("Id3 Album", info.Tags["album"]);
        Assert.Equal("Id3 Album Artist", info.Tags["album_artist"]);
        Assert.Equal("2001", info.Tags["date"]);
        Assert.Equal("Ambient", info.Tags["genre"]);
        Assert.Equal("04/09", info.Tags["track"]);
    }

    [Fact]
    public async Task ProbeAsync_ReadsAiffNameAuthorAndTrailingId3Chunk()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(30 * 2, seed: 86);
        byte[] id3 = BuildId3v23(("TIT2", "Tagged Title"), ("TPE2", "Tagged Album Artist"));
        string withPlain = TempPath("src-aiff-plain.aiff");
        File.WriteAllBytes(
            withPlain,
            BuildAiff(
                pcm,
                channels: 1,
                sampleRate,
                bitsPerSample: 16,
                extraChunks: [("NAME", Encoding.UTF8.GetBytes("Named Title")), ("AUTH", Encoding.UTF8.GetBytes("Named Artist"))]));
        string withId3 = TempPath("src-aiff-id3.aiff");
        File.WriteAllBytes(
            withId3,
            BuildAiff(
                pcm,
                channels: 1,
                sampleRate,
                bitsPerSample: 16,
                chunksAfterSsnd: [("ID3 ", id3)]));

        AudioSourceInfo plainInfo = await _splitter.ProbeAsync(withPlain);
        Assert.Equal("Named Title", plainInfo.Tags["title"]);
        Assert.Equal("Named Artist", plainInfo.Tags["artist"]);

        AudioSourceInfo id3Info = await _splitter.ProbeAsync(withId3);
        Assert.Equal("Tagged Title", id3Info.Tags["title"]);
        Assert.Equal("Tagged Album Artist", id3Info.Tags["album_artist"]);
    }

    [Theory]
    [InlineData(8, 1, "pcm_s8")]
    [InlineData(16, 2, "pcm_s16be")]
    [InlineData(24, 2, "pcm_s24be")]
    [InlineData(32, 1, "pcm_s32be")]
    public async Task Split_Aiff_IsSampleExact_AndOutputProbesCorrectly(int bits, int channels, string expectedCodec)
    {
        const int sampleRate = 8000;
        const int frames = 70;
        int blockAlign = channels * (bits / 8);
        byte[] pcm = MakePattern(frames * blockAlign, seed: bits + 30);
        string source = TempPath($"album-{expectedCodec}.aiff");
        File.WriteAllBytes(
            source,
            BuildAiff(pcm, channels, sampleRate, bits, extraChunks: [("ANNO", [1, 2, 3, 4, 5])], includeFver: false));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal(Path.GetFullPath(source), info.FilePath);
        Assert.Equal(frames, info.TotalSamples);
        Assert.Equal(sampleRate, info.SampleRate);
        Assert.Equal(channels, info.Channels);
        Assert.Equal(bits, info.BitsPerSample);
        Assert.Equal(expectedCodec, info.Codec);

        string output = TempPath($"out-{expectedCodec}.aiff");
        await _splitter.SplitAsync(source, output, FramesToTime(10, sampleRate), FramesToTime(55, sampleRate), Metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadIffChunks(bytes, out string formType);
        Assert.Equal("AIFF", formType);
        Assert.Equal(new[] { "COMM", "ID3 ", "SSND" }, chunks.Select(c => c.Id).ToArray());

        (string Id, int Offset, int Size) comm = chunks[0];
        (string Id, int Offset, int Size) ssnd = chunks[2];
        Assert.Equal(18, comm.Size);
        Assert.Equal(channels, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(comm.Offset)));
        Assert.Equal(45, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(comm.Offset + 2)));
        Assert.Equal(bits, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(comm.Offset + 6)));

        int expectedBytes = 45 * blockAlign;
        Assert.Equal(8 + expectedBytes, ssnd.Size);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(ssnd.Offset)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(ssnd.Offset + 4)));
        Assert.Equal(
            pcm.AsSpan(10 * blockAlign, expectedBytes).ToArray(),
            bytes.AsSpan(ssnd.Offset + 8, expectedBytes).ToArray());

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(45, outputInfo.TotalSamples);
        Assert.Equal(sampleRate, outputInfo.SampleRate);
        Assert.Equal(channels, outputInfo.Channels);
        Assert.Equal(bits, outputInfo.BitsPerSample);
        Assert.Equal(expectedCodec, outputInfo.Codec);
    }

    [Theory]
    [InlineData(16, 2, "pcm_s16le")]
    [InlineData(24, 2, "pcm_s24le")]
    [InlineData(32, 1, "pcm_s32le")]
    public async Task Split_AifcSowt_IsSampleExact_AndWritesAifcSowt(int bits, int channels, string expectedCodec)
    {
        const int sampleRate = 8000;
        const int frames = 50;
        int blockAlign = channels * (bits / 8);
        byte[] pcm = MakePattern(frames * blockAlign, seed: bits + 50);
        string source = TempPath($"album-sowt-{bits}.aifc");
        File.WriteAllBytes(source, BuildAiff(pcm, channels, sampleRate, bits, aifc: true, compression: "sowt", includeFver: true));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal(expectedCodec, info.Codec);
        Assert.Equal(bits, info.BitsPerSample);
        Assert.Equal(channels, info.Channels);
        Assert.Equal(frames, info.TotalSamples);

        string output = TempPath($"out-sowt-{bits}.aifc");
        await _splitter.SplitAsync(source, output, FramesToTime(5, sampleRate), FramesToTime(35, sampleRate), Metadata);

        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadIffChunks(bytes, out string formType);
        Assert.Equal("AIFC", formType);
        Assert.Equal(new[] { "FVER", "COMM", "ID3 ", "SSND" }, chunks.Select(c => c.Id).ToArray());

        (string Id, int Offset, int Size) comm = chunks[1];
        (string Id, int Offset, int Size) ssnd = chunks[3];
        Assert.Equal(28, comm.Size);
        Assert.Equal("sowt", Encoding.ASCII.GetString(bytes, comm.Offset + 18, 4));
        Assert.Equal(30, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(comm.Offset + 2)));

        int expectedBytes = 30 * blockAlign;
        Assert.Equal(8 + expectedBytes, ssnd.Size);
        Assert.Equal(
            pcm.AsSpan(5 * blockAlign, expectedBytes).ToArray(),
            bytes.AsSpan(ssnd.Offset + 8, expectedBytes).ToArray());

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal(expectedCodec, outputInfo.Codec);
        Assert.Equal(30, outputInfo.TotalSamples);
        Assert.Equal(bits, outputInfo.BitsPerSample);
        Assert.Equal(channels, outputInfo.Channels);
    }

    [Fact]
    public async Task Split_AifcNone_IsProbedAsBigEndianPcm()
    {
        const int sampleRate = 8000;
        const int frames = 25;
        const int blockAlign = 3 * 2;
        byte[] pcm = MakePattern(frames * blockAlign, seed: 77);
        string source = TempPath("album-none.aifc");
        File.WriteAllBytes(source, BuildAiff(pcm, 2, sampleRate, 24, aifc: true, compression: "NONE", includeFver: true));

        Assert.True(_splitter.CanHandle(source));
        AudioSourceInfo info = await _splitter.ProbeAsync(source);
        Assert.Equal("pcm_s24be", info.Codec);
        Assert.Equal(frames, info.TotalSamples);

        string output = TempPath("out-none.aiff");
        await _splitter.SplitAsync(source, output, FramesToTime(5, sampleRate), null, Metadata);

        AudioSourceInfo outputInfo = await _splitter.ProbeAsync(output);
        Assert.Equal("pcm_s24be", outputInfo.Codec);
        Assert.Equal(20, outputInfo.TotalSamples);
        byte[] bytes = File.ReadAllBytes(output);
        List<(string Id, int Offset, int Size)> chunks = ReadIffChunks(bytes, out string formType);
        Assert.Equal("AIFF", formType);
        (string Id, int Offset, int Size) ssnd = chunks.Single(c => c.Id == "SSND");
        Assert.Equal(pcm.AsSpan(5 * blockAlign).ToArray(), bytes.AsSpan(ssnd.Offset + 8, 20 * blockAlign).ToArray());
    }

    [Fact]
    public async Task Split_OddSizedAudioData_PadsOutputChunksAndKeepsSizesCorrect()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(5, seed: 13);

        string wavSource = TempPath("odd.wav");
        File.WriteAllBytes(wavSource, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 8));
        string wavOutput = TempPath("odd-out.wav");
        await _splitter.SplitAsync(wavSource, wavOutput, TimeSpan.Zero, null, Metadata);

        byte[] wavBytes = File.ReadAllBytes(wavOutput);
        List<(string Id, int Offset, int Size)> wavChunks = ReadWavChunks(wavBytes);
        Assert.Equal(5, wavChunks.Single(c => c.Id == "data").Size);
        Assert.Equal(wavChunks.Single(c => c.Id == "data").Offset + 5 + 1, wavBytes.Length);
        Assert.Equal(0, wavBytes[^1]);
        Assert.Equal(5, (await _splitter.ProbeAsync(wavOutput)).TotalSamples);
        Assert.Equal("pcm_u8", (await _splitter.ProbeAsync(wavOutput)).Codec);

        string aiffSource = TempPath("odd.aiff");
        File.WriteAllBytes(aiffSource, BuildAiff(pcm, channels: 1, sampleRate, bitsPerSample: 8));
        string aiffOutput = TempPath("odd-out.aiff");
        await _splitter.SplitAsync(aiffSource, aiffOutput, TimeSpan.Zero, null, Metadata);

        byte[] aiffBytes = File.ReadAllBytes(aiffOutput);
        List<(string Id, int Offset, int Size)> aiffChunks = ReadIffChunks(aiffBytes, out string formType);
        Assert.Equal("AIFF", formType);
        (string Id, int Offset, int Size) ssnd = aiffChunks.Single(c => c.Id == "SSND");
        Assert.Equal(13, ssnd.Size);
        Assert.Equal(0, aiffBytes[^1]);
        AudioSourceInfo aiffInfo = await _splitter.ProbeAsync(aiffOutput);
        Assert.Equal(5, aiffInfo.TotalSamples);
        Assert.Equal("pcm_s8", aiffInfo.Codec);
        Assert.Equal(5, BinaryPrimitives.ReadInt32BigEndian(aiffBytes.AsSpan(aiffChunks[0].Offset + 2)));
    }

    [Fact]
    public async Task Split_ClampsEndPastEof_AndNullEndRunsToEof()
    {
        const int sampleRate = 8000;
        const int frames = 100;
        byte[] pcm = MakePattern(frames * 2, seed: 23);
        string source = TempPath("clamp.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));

        string outputA = TempPath("clamp-a.wav");
        await _splitter.SplitAsync(source, outputA, FramesToTime(20, sampleRate), TimeSpan.FromSeconds(60), Metadata);
        Assert.Equal(pcm.AsSpan(20 * 2).ToArray(), ReadWavData(outputA));
        Assert.Equal(80, (await _splitter.ProbeAsync(outputA)).TotalSamples);

        string outputB = TempPath("clamp-b.wav");
        await _splitter.SplitAsync(source, outputB, FramesToTime(20, sampleRate), null, Metadata);
        Assert.Equal(pcm.AsSpan(20 * 2).ToArray(), ReadWavData(outputB));
        Assert.Equal(80, (await _splitter.ProbeAsync(outputB)).TotalSamples);

        string outputC = TempPath("clamp-c.wav");
        await _splitter.SplitAsync(source, outputC, TimeSpan.Zero, TimeSpan.FromHours(1), Metadata);
        Assert.Equal(pcm, ReadWavData(outputC));
        Assert.Equal(frames, (await _splitter.ProbeAsync(outputC)).TotalSamples);
    }

    [Fact]
    public async Task Split_ZeroLengthTrack_WritesValidHeaderOnlyFiles()
    {
        const int sampleRate = 8000;
        const int frames = 100;

        string wavSource = TempPath("zero.wav");
        File.WriteAllBytes(wavSource, BuildWav(MakePattern(frames * 4, seed: 31), channels: 2, sampleRate, bitsPerSample: 16));
        string wavOutput = TempPath("zero-out.wav");
        RecordingProgress wavProgress = new();
        await _splitter.SplitAsync(
            wavSource,
            wavOutput,
            FramesToTime(50, sampleRate),
            FramesToTime(50, sampleRate),
            Metadata,
            progress: wavProgress);

        byte[] wavBytes = File.ReadAllBytes(wavOutput);
        List<(string Id, int Offset, int Size)> wavChunks = ReadWavChunks(wavBytes);
        Assert.Equal(0, wavChunks.Single(c => c.Id == "data").Size);
        Assert.Equal(wavChunks.Single(c => c.Id == "data").Offset, wavBytes.Length);
        AudioSourceInfo wavInfo = await _splitter.ProbeAsync(wavOutput);
        Assert.Equal(0, wavInfo.TotalSamples);
        Assert.Equal("pcm_s16le", wavInfo.Codec);
        Assert.Equal(2, wavInfo.Channels);
        Assert.Equal(sampleRate, wavInfo.SampleRate);
        Assert.Equal(1d, wavProgress.SplittingValues[^1]);

        string aiffSource = TempPath("zero.aiff");
        File.WriteAllBytes(aiffSource, BuildAiff(MakePattern(frames * 4, seed: 32), 2, sampleRate, 16));
        string aiffOutput = TempPath("zero-out.aiff");
        RecordingProgress aiffProgress = new();
        await _splitter.SplitAsync(
            aiffSource,
            aiffOutput,
            FramesToTime(50, sampleRate),
            FramesToTime(50, sampleRate),
            Metadata,
            progress: aiffProgress);

        List<(string Id, int Offset, int Size)> aiffChunks = ReadIffChunks(File.ReadAllBytes(aiffOutput), out string formType);
        Assert.Equal("AIFF", formType);
        (string Id, int Offset, int Size) comm = aiffChunks.Single(c => c.Id == "COMM");
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(aiffOutput).AsSpan(comm.Offset + 2)));
        Assert.Equal(8, aiffChunks.Single(c => c.Id == "SSND").Size);
        AudioSourceInfo aiffInfo = await _splitter.ProbeAsync(aiffOutput);
        Assert.Equal(0, aiffInfo.TotalSamples);
        Assert.Equal("pcm_s16be", aiffInfo.Codec);
        Assert.Equal(1d, aiffProgress.SplittingValues[^1]);
    }

    [Fact]
    public async Task Split_InvalidRanges_Throw()
    {
        const int sampleRate = 8000;
        const int frames = 100;
        string source = TempPath("invalid.wav");
        byte[] sourceBytes = BuildWav(MakePattern(frames * 2, seed: 41), channels: 1, sampleRate, bitsPerSample: 16);
        File.WriteAllBytes(source, sourceBytes);

        string output = TempPath("invalid-out.wav");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _splitter.SplitAsync(source, output, TimeSpan.FromSeconds(-0.5), null, Metadata));
        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, output, FramesToTime(60, sampleRate), FramesToTime(40, sampleRate), Metadata));
        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, output, FramesToTime(frames, sampleRate), null, Metadata));
        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, output, FramesToTime(frames + 25, sampleRate), null, Metadata));
        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, output, FramesToTime(50, sampleRate), FramesToTime(49, sampleRate), Metadata));

        Assert.False(File.Exists(output));
        Assert.Equal(sourceBytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task Split_SameSourceAndOutputPath_ThrowsAndLeavesSourceUntouched()
    {
        const int sampleRate = 8000;
        string source = TempPath("same.wav");
        byte[] sourceBytes = BuildWav(MakePattern(200, seed: 43), channels: 1, sampleRate, bitsPerSample: 16);
        File.WriteAllBytes(source, sourceBytes);

        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, source, TimeSpan.Zero, null, Metadata));
        await Assert.ThrowsAsync<AudioSplitException>(() =>
            _splitter.SplitAsync(source, source.ToUpperInvariant(), TimeSpan.Zero, null, Metadata));

        Assert.True(File.Exists(source));
        Assert.Equal(sourceBytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task Split_ReportsMonotonicProgressEndingAtOne()
    {
        const int sampleRate = 8000;
        const int frames = 100_000;
        const int blockAlign = 4;
        byte[] pcm = MakePattern(frames * blockAlign, seed: 47);
        string source = TempPath("progress.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 2, sampleRate, bitsPerSample: 16));
        string output = TempPath("progress-out.wav");

        RecordingProgress progress = new();
        await _splitter.SplitAsync(source, output, TimeSpan.Zero, null, Metadata, progress: progress);

        double[] values = progress.SplittingValues;
        Assert.True(values.Length > 3, $"Expected multiple progress reports, got {values.Length}.");
        Assert.Equal(0d, values[0]);
        Assert.Equal(1d, values[^1]);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.InRange(values[i], 0d, 1d);
            if (i > 0)
            {
                Assert.True(values[i] >= values[i - 1], $"Progress went backwards at index {i}.");
            }
        }

        Assert.Equal(1, values.Count(v => v == 1d));
        Assert.Equal(pcm, ReadWavData(output));
    }

    [Fact]
    public async Task Split_VerifyIntegrity_ReportsVerifyingStageAfterSplitting()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(100 * 2, seed: 49);
        string source = TempPath("verify-stage.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string output = TempPath("verify-stage-out.wav");
        RecordingProgress progress = new();

        await _splitter.SplitAsync(source, output, TimeSpan.Zero, null, Metadata, verifyIntegrity: true, progress: progress);

        Assert.Equal(TrackProgressStage.Splitting, progress.Reports[0].Stage);
        TrackProgress verifying = Assert.Single(progress.Reports, r => r.Stage == TrackProgressStage.Verifying);
        Assert.Equal(0d, verifying.Fraction);
        Assert.Equal(1d, progress.SplittingValues[^1]);
    }

    [Fact]
    public async Task Split_VerifyIntegrityDisabled_DoesNotReportVerifyingStage()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(100 * 2, seed: 51);
        string source = TempPath("no-verify-stage.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string output = TempPath("no-verify-stage-out.wav");
        RecordingProgress progress = new();

        bool verified = await _splitter.SplitAsync(source, output, TimeSpan.Zero, null, Metadata, verifyIntegrity: false, progress: progress);

        Assert.False(verified);
        Assert.DoesNotContain(progress.Reports, r => r.Stage == TrackProgressStage.Verifying);
    }

    [Fact]
    public async Task Split_VerifyIntegrity_ReturnsTrue_WhenOutputMatchesSourceRange()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(100 * 2, seed: 91);
        string source = TempPath("verify.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string output = TempPath("verify-out.wav");

        bool verified = await _splitter.SplitAsync(source, output, FramesToTime(20, sampleRate), FramesToTime(60, sampleRate), Metadata);

        Assert.True(verified);
        Assert.Equal(pcm.AsSpan(20 * 2, 40 * 2).ToArray(), ReadWavData(output));
    }

    [Fact]
    public async Task Split_VerifyIntegrityFalse_ReturnsFalse_AndStillWritesSampleExactOutput()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(100 * 2, seed: 92);
        string source = TempPath("noverify.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string output = TempPath("noverify-out.wav");

        bool verified = await _splitter.SplitAsync(
            source,
            output,
            FramesToTime(10, sampleRate),
            FramesToTime(50, sampleRate),
            Metadata,
            verifyIntegrity: false);

        Assert.False(verified);
        Assert.Equal(pcm.AsSpan(10 * 2, 40 * 2).ToArray(), ReadWavData(output));
    }

    [Fact]
    public void VerifyMatch_DifferentFilesOrLengths_ThrowsIntegrityException_IdenticalRangesPass()
    {
        string first = TempPath("cmp-a.bin");
        string second = TempPath("cmp-b.bin");
        File.WriteAllBytes(first, MakePattern(1024, seed: 94));
        File.WriteAllBytes(second, MakePattern(1024, seed: 95));

        AudioSplitException ex = Assert.Throws<AudioSplitException>(() =>
            PcmPayloadComparer.VerifyMatch(first, 0, 1024, second, 0, 1024, "Integrity check failed: the written track does not match the source segment."));
        Assert.Contains("Integrity check failed", ex.Message);

        AudioSplitException lengthEx = Assert.Throws<AudioSplitException>(() =>
            PcmPayloadComparer.VerifyMatch(first, 0, 1024, second, 0, 512, "Integrity check failed: the written track does not match the source segment."));
        Assert.Contains("Integrity check failed", lengthEx.Message);

        PcmPayloadComparer.VerifyMatch(first, 0, 1024, first, 0, 1024, "Integrity check failed: the written track does not match the source segment.");
    }

    [Fact]
    public async Task Split_Cancellation_DeletesPartialOutput()
    {
        const int sampleRate = 8000;
        const int frames = 200_000;
        byte[] pcm = MakePattern(frames * 4, seed: 53);
        string source = TempPath("cancel.wav");
        byte[] sourceBytes = BuildWav(pcm, channels: 2, sampleRate, bitsPerSample: 16);
        File.WriteAllBytes(source, sourceBytes);
        string output = TempPath("cancel-out.wav");

        using CancellationTokenSource cts = new();
        SyncProgress progress = new(value =>
        {
            if (value.Stage == TrackProgressStage.Splitting && value.Fraction > 0)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _splitter.SplitAsync(source, output, TimeSpan.Zero, null, Metadata, progress: progress, cancellationToken: cts.Token));

        Assert.False(File.Exists(output));
        Assert.Empty(Directory.EnumerateFiles(_dir, ".cuesplit-*.tmp*"));
        Assert.Equal(sourceBytes, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task Split_Cancellation_KeepsPreExistingOutput()
    {
        const int sampleRate = 8000;
        const int frames = 200_000;
        byte[] pcm = MakePattern(frames * 4, seed: 61);
        string source = TempPath("cancel-existing.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 2, sampleRate, bitsPerSample: 16));
        string output = TempPath("cancel-existing-out.wav");
        byte[] previous = [0xDE, 0xAD, 0xBE, 0xEF];
        File.WriteAllBytes(output, previous);

        using CancellationTokenSource cts = new();
        SyncProgress progress = new(value =>
        {
            if (value.Stage == TrackProgressStage.Splitting && value.Fraction > 0)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _splitter.SplitAsync(source, output, TimeSpan.Zero, null, Metadata, progress: progress, cancellationToken: cts.Token));

        Assert.Equal(previous, File.ReadAllBytes(output));
        Assert.Empty(Directory.EnumerateFiles(_dir, ".cuesplit-*.tmp*"));
    }

    [Fact]
    public async Task Split_CreatesMissingParentDirectory_AndOverwritesExistingOutput()
    {
        const int sampleRate = 8000;
        byte[] pcm = MakePattern(50 * 2, seed: 59);
        string source = TempPath("overwrite.wav");
        File.WriteAllBytes(source, BuildWav(pcm, channels: 1, sampleRate, bitsPerSample: 16));
        string output = Path.Combine(_dir, "nested", "deeper", "track.wav");

        await _splitter.SplitAsync(source, output, TimeSpan.Zero, FramesToTime(30, sampleRate), Metadata);
        Assert.True(File.Exists(output));
        Assert.Equal(pcm.AsSpan(0, 60).ToArray(), ReadWavData(output));

        await _splitter.SplitAsync(source, output, FramesToTime(10, sampleRate), FramesToTime(20, sampleRate), Metadata);
        Assert.Equal(pcm.AsSpan(20, 20).ToArray(), ReadWavData(output));
        Assert.Equal(10, (await _splitter.ProbeAsync(output)).TotalSamples);
    }

    [Fact]
    public async Task CanHandle_AndProbe_RejectUnsupportedMalformedAndMissingFiles()
    {
        string missing = TempPath("missing.wav");
        Assert.False(_splitter.CanHandle(missing));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(missing));

        string empty = TempPath("empty.wav");
        File.WriteAllBytes(empty, []);
        Assert.False(_splitter.CanHandle(empty));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(empty));

        string garbage = TempPath("garbage.wav");
        File.WriteAllBytes(garbage, MakePattern(256, seed: 61));
        Assert.False(_splitter.CanHandle(garbage));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(garbage));

        string adpcm = TempPath("adpcm.wav");
        File.WriteAllBytes(adpcm, BuildWav(MakePattern(64, seed: 62), 1, 8000, bitsPerSample: 4, formatTag: 2));
        Assert.False(_splitter.CanHandle(adpcm));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(adpcm));

        string mp3InWav = TempPath("mp3-in-wav.wav");
        File.WriteAllBytes(mp3InWav, BuildWav(MakePattern(64, seed: 63), 1, 8000, bitsPerSample: 0, formatTag: 0x0055));
        Assert.False(_splitter.CanHandle(mp3InWav));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(mp3InWav));

        string rf64 = TempPath("rf64.wav");
        byte[] rf64Bytes = new byte[64];
        Encoding.ASCII.GetBytes("RF64").CopyTo(rf64Bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(rf64Bytes.AsSpan(4), 56);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(rf64Bytes, 8);
        File.WriteAllBytes(rf64, rf64Bytes);
        Assert.False(_splitter.CanHandle(rf64));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(rf64));

        string ima4 = TempPath("ima4.aifc");
        File.WriteAllBytes(ima4, BuildAiff(MakePattern(64, seed: 64), 1, 8000, 16, aifc: true, compression: "ima4"));
        Assert.False(_splitter.CanHandle(ima4));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(ima4));

        string truncatedWav = TempPath("truncated.wav");
        byte[] fullWav = BuildWav(MakePattern(200, seed: 65), 1, 8000, bitsPerSample: 16);
        File.WriteAllBytes(truncatedWav, fullWav[..^10]);
        Assert.False(_splitter.CanHandle(truncatedWav));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(truncatedWav));

        string truncatedAiff = TempPath("truncated.aiff");
        byte[] fullAiff = BuildAiff(MakePattern(200, seed: 66), 1, 8000, 16);
        File.WriteAllBytes(truncatedAiff, fullAiff[..^10]);
        Assert.False(_splitter.CanHandle(truncatedAiff));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(truncatedAiff));

        string badAiff = TempPath("12bit.aiff");
        File.WriteAllBytes(badAiff, BuildAiff(MakePattern(64, seed: 67), 1, 8000, 12));
        Assert.False(_splitter.CanHandle(badAiff));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(badAiff));

        string badWavBits = TempPath("20bit.wav");
        File.WriteAllBytes(badWavBits, BuildWav(MakePattern(64, seed: 68), 1, 8000, bitsPerSample: 20));
        Assert.False(_splitter.CanHandle(badWavBits));
        await Assert.ThrowsAsync<AudioSplitException>(() => _splitter.ProbeAsync(badWavBits));
    }

    [Fact]
    public async Task CanHandle_SniffsContentRegardlessOfExtension()
    {
        const int sampleRate = 8000;
        byte[] wavBytes = BuildWav(MakePattern(100, seed: 71), 1, sampleRate, 16);
        byte[] aiffBytes = BuildAiff(MakePattern(100, seed: 72), 1, sampleRate, 16);

        string wavNoExtension = TempPath("audio.dat");
        File.WriteAllBytes(wavNoExtension, wavBytes);
        Assert.True(_splitter.CanHandle(wavNoExtension));
        Assert.Equal(50, (await _splitter.ProbeAsync(wavNoExtension)).TotalSamples);

        string aiffWithWavExtension = TempPath("audio.wav");
        File.WriteAllBytes(aiffWithWavExtension, aiffBytes);
        Assert.True(_splitter.CanHandle(aiffWithWavExtension));
        Assert.Equal("pcm_s16be", (await _splitter.ProbeAsync(aiffWithWavExtension)).Codec);
    }

    [Fact]
    public async Task ProbeAsync_HonoursCancellation()
    {
        string source = TempPath("probe-cancel.wav");
        File.WriteAllBytes(source, BuildWav(MakePattern(100, seed: 73), 1, 8000, 16));
        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _splitter.ProbeAsync(source, cts.Token));
    }

    private string TempPath(string name) => Path.Combine(_dir, name);

    private static TimeSpan FramesToTime(long frames, int sampleRate) =>
        TimeSpan.FromSeconds(frames / (double)sampleRate);

    private static byte[] MakePattern(int length, int seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 37) + (seed * 11) + 5);
        }

        return data;
    }

    private static byte[] ReadWavData(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        List<(string Id, int Offset, int Size)> chunks = ReadWavChunks(bytes);
        (string Id, int Offset, int Size) data = chunks.Single(c => c.Id == "data");
        return bytes.AsSpan(data.Offset, data.Size).ToArray();
    }

    private static List<(string Id, int Offset, int Size)> ReadWavChunks(byte[] file)
    {
        Assert.True(file.Length >= 12);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(file, 8, 4));
        Assert.Equal((uint)(file.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)));

        List<(string Id, int Offset, int Size)> chunks = [];
        int pos = 12;
        while (pos + 8 <= file.Length)
        {
            string id = Encoding.ASCII.GetString(file, pos, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(pos + 4));
            chunks.Add((id, pos + 8, size));
            pos += 8 + size + (size & 1);
        }

        Assert.Equal(file.Length, pos);
        return chunks;
    }

    private static List<(string Id, int Offset, int Size)> ReadIffChunks(byte[] file, out string formType)
    {
        Assert.True(file.Length >= 12);
        Assert.Equal("FORM", Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal((uint)(file.Length - 8), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(4)));
        formType = Encoding.ASCII.GetString(file, 8, 4);

        List<(string Id, int Offset, int Size)> chunks = [];
        int pos = 12;
        while (pos + 8 <= file.Length)
        {
            string id = Encoding.ASCII.GetString(file, pos, 4);
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(pos + 4));
            chunks.Add((id, pos + 8, size));
            pos += 8 + size + (size & 1);
        }

        Assert.Equal(file.Length, pos);
        return chunks;
    }

    private static byte[] BuildWav(
        byte[] pcm,
        int channels,
        int sampleRate,
        int bitsPerSample,
        ushort formatTag = 1,
        ushort extensibleSubFormat = 0,
        (string Id, byte[] Payload)[]? chunksBeforeData = null,
        (string Id, byte[] Payload)[]? chunksAfterData = null)
    {
        bool extensible = extensibleSubFormat != 0;
        int blockAlign = channels * Math.Max(1, bitsPerSample / 8);
        int fmtSize = extensible ? 40 : 16;
        byte[] fmt = new byte[fmtSize];

        BinaryPrimitives.WriteUInt16LittleEndian(fmt, extensible ? (ushort)0xFFFE : formatTag);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(8), sampleRate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), (ushort)bitsPerSample);
        if (extensible)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(16), 22);
            BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(18), (ushort)bitsPerSample);
            BinaryPrimitives.WriteInt32LittleEndian(fmt.AsSpan(20), channels == 1 ? 0x4 : 0x3);
            byte[] guid = extensibleSubFormat == 3
                ? [0x03, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71]
                : [0x01, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71];
            guid.CopyTo(fmt, 24);
        }

        using MemoryStream chunks = new();
        WriteChunkLittleEndian(chunks, "fmt ", fmt);
        foreach ((string id, byte[] payload) in chunksBeforeData ?? [])
        {
            WriteChunkLittleEndian(chunks, id, payload);
        }

        WriteChunkLittleEndian(chunks, "data", pcm);
        foreach ((string id, byte[] payload) in chunksAfterData ?? [])
        {
            WriteChunkLittleEndian(chunks, id, payload);
        }

        byte[] body = chunks.ToArray();
        byte[] file = new byte[12 + body.Length];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(file, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(4 + body.Length));
        Encoding.ASCII.GetBytes("WAVE").CopyTo(file, 8);
        body.CopyTo(file, 12);
        return file;
    }

    private static byte[] BuildInfoPayload(params (string Id, string Value)[] entries)
    {
        using MemoryStream payload = new();
        payload.Write("INFO"u8);
        Span<byte> size = stackalloc byte[4];
        foreach ((string id, string value) in entries)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            payload.Write(Encoding.ASCII.GetBytes(id));
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(text.Length + 1));
            payload.Write(size);
            payload.Write(text);
            payload.WriteByte(0);
            if (((text.Length + 1) & 1) != 0)
            {
                payload.WriteByte(0);
            }
        }

        return payload.ToArray();
    }

    private static Dictionary<string, string> ReadInfoChunk(byte[] bytes, int offset, int size)
    {
        Dictionary<string, string> tags = new(StringComparer.Ordinal);
        Assert.Equal("INFO", Encoding.ASCII.GetString(bytes, offset, 4));
        int pos = offset + 4;
        int end = offset + size;
        while (pos + 8 <= end)
        {
            string id = Encoding.ASCII.GetString(bytes, pos, 4);
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4));
            int dataStart = pos + 8;
            Assert.InRange(dataStart + length, dataStart, end);
            int textLength = length;
            while (textLength > 0 && bytes[dataStart + textLength - 1] == 0)
            {
                textLength--;
            }

            tags[id] = Encoding.UTF8.GetString(bytes, dataStart, textLength);
            pos = dataStart + length + (length & 1);
        }

        Assert.Equal(end, pos);
        return tags;
    }

    private static byte[] BuildId3v23(params (string Id, string Value)[] frames)
    {
        using MemoryStream body = new();
        foreach ((string id, string value) in frames)
        {
            byte[] text = Encoding.Unicode.GetBytes(value);
            int payloadSize = 3 + text.Length; // encoding + BOM + text
            byte[] frame = new byte[10 + payloadSize];
            Encoding.ASCII.GetBytes(id).CopyTo(frame, 0);
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)payloadSize);
            frame[10] = 1; // UTF-16 with BOM
            frame[11] = 0xFF;
            frame[12] = 0xFE;
            text.CopyTo(frame, 13);
            body.Write(frame);
        }

        byte[] bodyBytes = body.ToArray();
        byte[] tag = new byte[10 + bodyBytes.Length];
        Encoding.ASCII.GetBytes("ID3").CopyTo(tag, 0);
        tag[3] = 3;
        tag[4] = 0;
        tag[5] = 0;
        int size = bodyBytes.Length;
        tag[6] = (byte)((size >> 21) & 0x7F);
        tag[7] = (byte)((size >> 14) & 0x7F);
        tag[8] = (byte)((size >> 7) & 0x7F);
        tag[9] = (byte)(size & 0x7F);
        bodyBytes.CopyTo(tag, 10);
        return tag;
    }

    private static byte[] BuildAiff(
        byte[] pcm,
        int channels,
        int sampleRate,
        int bitsPerSample,
        bool aifc = false,
        string compression = "NONE",
        bool includeFver = false,
        (string Id, byte[] Payload)[]? extraChunks = null,
        (string Id, byte[] Payload)[]? chunksAfterSsnd = null)
    {
        int blockAlign = channels * Math.Max(1, bitsPerSample / 8);
        int numFrames = bitsPerSample >= 8 ? pcm.Length / blockAlign : 0;

        byte[] comm = new byte[aifc ? 28 : 18];
        BinaryPrimitives.WriteInt16BigEndian(comm, (short)channels);
        BinaryPrimitives.WriteInt32BigEndian(comm.AsSpan(2), numFrames);
        BinaryPrimitives.WriteInt16BigEndian(comm.AsSpan(6), (short)bitsPerSample);
        WriteExtended80(comm.AsSpan(8), sampleRate);
        if (aifc)
        {
            Encoding.ASCII.GetBytes(compression).CopyTo(comm, 18);
            comm[22] = 4;
            Encoding.ASCII.GetBytes(compression).CopyTo(comm, 23);
            comm[27] = 0;
        }

        byte[] ssnd = new byte[8 + pcm.Length];
        pcm.CopyTo(ssnd, 8);

        using MemoryStream chunks = new();
        if (aifc && includeFver)
        {
            WriteChunkBigEndian(chunks, "FVER", [0x40, 0x28, 0x51, 0xA2]);
        }

        foreach ((string id, byte[] payload) in extraChunks ?? [])
        {
            WriteChunkBigEndian(chunks, id, payload);
        }

        WriteChunkBigEndian(chunks, "COMM", comm);
        WriteChunkBigEndian(chunks, "SSND", ssnd);
        foreach ((string id, byte[] payload) in chunksAfterSsnd ?? [])
        {
            WriteChunkBigEndian(chunks, id, payload);
        }

        byte[] body = chunks.ToArray();
        byte[] file = new byte[12 + body.Length];
        Encoding.ASCII.GetBytes("FORM").CopyTo(file, 0);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)(4 + body.Length));
        Encoding.ASCII.GetBytes(aifc ? "AIFC" : "AIFF").CopyTo(file, 8);
        body.CopyTo(file, 12);
        return file;
    }

    private static void WriteChunkLittleEndian(Stream stream, string id, byte[] payload)
    {
        stream.Write(Encoding.ASCII.GetBytes(id));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)payload.Length);
        stream.Write(size);
        stream.Write(payload);
        if ((payload.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }

    private static void WriteChunkBigEndian(Stream stream, string id, byte[] payload)
    {
        stream.Write(Encoding.ASCII.GetBytes(id));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)payload.Length);
        stream.Write(size);
        stream.Write(payload);
        if ((payload.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }

    private static void WriteExtended80(Span<byte> dest, int rate)
    {
        ulong value = (ulong)rate;
        int mostSignificantBit = 63 - BitOperations.LeadingZeroCount(value);
        BinaryPrimitives.WriteUInt16BigEndian(dest, (ushort)(16383 + mostSignificantBit));
        BinaryPrimitives.WriteUInt64BigEndian(dest[2..], value << (63 - mostSignificantBit));
    }

    private sealed class RecordingProgress : IProgress<TrackProgress>
    {
        public List<TrackProgress> Reports { get; } = [];

        public double[] SplittingValues => Reports
            .Where(r => r.Stage == TrackProgressStage.Splitting)
            .Select(r => r.Fraction)
            .ToArray();

        public void Report(TrackProgress value) => Reports.Add(value);
    }

    private sealed class SyncProgress(Action<TrackProgress> onReport) : IProgress<TrackProgress>
    {
        public void Report(TrackProgress value) => onReport(value);
    }
}
