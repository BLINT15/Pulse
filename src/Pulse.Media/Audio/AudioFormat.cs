using System.Buffers.Binary;

namespace Pulse.Media.Audio;

internal enum SampleType { Float32, Int16, Int24, Int32 }

/// <summary>The parts of a WAVEFORMAT(EXTENSIBLE) that capture needs.</summary>
internal sealed record AudioFormat(int SampleRate, int Channels, int BlockAlign, SampleType Type)
{
    private const ushort WAVE_FORMAT_PCM = 1;
    private const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
    private const ushort WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    public override string ToString() => $"{SampleRate} Hz, {Channels} ch, {Type}";

    /// <summary>Parses the raw WAVEFORMATEX bytes (as returned by IAudioClient.GetMixFormat).</summary>
    public static AudioFormat? Parse(ReadOnlySpan<byte> wave)
    {
        if (wave.Length < 16) return null;
        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(wave);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(wave[2..]);
        int rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(wave[4..]);
        int blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(wave[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(wave[14..]);

        if (tag == WAVE_FORMAT_EXTENSIBLE)
        {
            if (wave.Length < 40) return null;
            // SubFormat GUID at offset 24; its first 4 bytes are the classic format tag.
            tag = (ushort)BinaryPrimitives.ReadUInt32LittleEndian(wave[24..]);
        }

        SampleType? type = (tag, bits) switch
        {
            (WAVE_FORMAT_IEEE_FLOAT, 32) => SampleType.Float32,
            (WAVE_FORMAT_PCM, 16) => SampleType.Int16,
            (WAVE_FORMAT_PCM, 24) => SampleType.Int24,
            (WAVE_FORMAT_PCM, 32) => SampleType.Int32,
            _ => null,
        };
        if (type is null || channels <= 0 || rate <= 0 || blockAlign <= 0) return null;
        return new AudioFormat(rate, channels, blockAlign, type.Value);
    }

    /// <summary>
    /// Interleaved frames to mono floats in [-1, 1]. Only the front left and right channels are
    /// used: stereo music on a 5.1/7.1 output (e.g. a TV over HDMI) leaves the others silent.
    /// </summary>
    public void ToMono(ReadOnlySpan<byte> data, int frames, Span<float> mono)
    {
        int bytesPerSample = BlockAlign / Channels;
        int used = Math.Min(Channels, 2);
        for (int f = 0; f < frames; f++)
        {
            var frame = data.Slice(f * BlockAlign, BlockAlign);
            float sum = 0;
            for (int c = 0; c < used; c++) sum += Sample(frame[(c * bytesPerSample)..]);
            mono[f] = sum / used;
        }
    }

    private float Sample(ReadOnlySpan<byte> s) => Type switch
    {
        SampleType.Float32 => BinaryPrimitives.ReadSingleLittleEndian(s),
        SampleType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
        SampleType.Int24 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
        _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
    };
}
