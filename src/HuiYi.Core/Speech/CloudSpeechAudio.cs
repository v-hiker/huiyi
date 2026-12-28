using System.Buffers.Binary;

namespace HuiYi.Speech;

internal static class CloudSpeechAudio
{
    public static void WritePcm16(ReadOnlySpan<float> samples, Span<byte> buffer)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            var pcm = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(buffer.Slice(i * 2, 2), pcm);
        }
    }
}
