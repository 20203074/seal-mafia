using Game.Domain;
using Xunit;

namespace Game.Domain.Tests;

public sealed class ImaAdpcmCodecTests
{
    [Theory]
    [InlineData(320)] // 20ms @ 16kHz
    [InlineData(640)] // 40ms @ 16kHz
    [InlineData(321)] // 홀수 길이 샘플 검증
    [InlineData(1)]   // 단일 샘플
    public void EncodeDecode_SineWave_PreservesLengthAndHighSignalFidelity(int sampleCount)
    {
        var input = new short[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            var t = i / (double)ImaAdpcmCodec.TargetSampleRateHz;
            input[i] = (short)Math.Round(Math.Sin(2.0 * Math.PI * 440.0 * t) * 16000.0);
        }

        var encoded = ImaAdpcmCodec.Encode(input);
        var decoded = ImaAdpcmCodec.Decode(encoded);

        Assert.Equal(sampleCount, decoded.Length);
        Assert.Equal(input[0], decoded[0]);

        // 320+ 샘플에서 약 4:1 압축 비율 확인 (원본 2B/샘플 vs 헤더 5B + 0.5B/샘플)
        if (sampleCount >= 320)
        {
            var rawBytes = sampleCount * 2;
            Assert.True(encoded.Length < rawBytes / 3, $"Expected ~4:1 compression, got {encoded.Length}B vs {rawBytes}B");

            // SNR(신호 대 잡음비) 20 dB 이상으로 음성 복원 무결성 검증
            double signalPower = 0;
            double noisePower = 0;
            for (var i = 0; i < sampleCount; i++)
            {
                double s = input[i];
                double e = input[i] - decoded[i];
                signalPower += s * s;
                noisePower += e * e;
            }

            var snrDb = 10.0 * Math.Log10(signalPower / Math.Max(1.0, noisePower));
            Assert.True(snrDb > 20.0, $"Expected SNR > 20 dB, got {snrDb:F2} dB");
        }
    }

    [Fact]
    public void EncodeDecode_EmptyBuffer_ReturnsEmptySafely()
    {
        var encoded = ImaAdpcmCodec.Encode(Array.Empty<short>());
        Assert.Empty(encoded);

        var decoded = ImaAdpcmCodec.Decode(Array.Empty<byte>());
        Assert.Empty(decoded);

        Assert.True(ImaAdpcmCodec.TryDecode(Array.Empty<byte>(), out var tryDecoded));
        Assert.Empty(tryDecoded);
    }

    [Fact]
    public void EncodeDecode_ExtremePeaks_DoesNotOverflow()
    {
        var extremes = new short[]
        {
            short.MaxValue, short.MinValue, short.MaxValue, short.MinValue,
            0, 0, short.MaxValue, short.MaxValue, short.MinValue, short.MinValue
        };

        var encoded = ImaAdpcmCodec.Encode(extremes);
        var decoded = ImaAdpcmCodec.Decode(encoded);

        Assert.Equal(extremes.Length, decoded.Length);
        Assert.Equal(extremes[0], decoded[0]);
    }

    [Fact]
    public void Encode_ExceedingMaxSamplesPerPacket_ThrowsArgumentOutOfRangeException()
    {
        var oversized = new short[ImaAdpcmCodec.MaxSamplesPerPacket + 1];
        Assert.Throws<ArgumentOutOfRangeException>(() => ImaAdpcmCodec.Encode(oversized));
    }

    [Fact]
    public void Decode_MalformedOrTruncatedPackets_ThrowsAndTryDecodeReturnsFalse()
    {
        // 헤더 미만 짧은 패킷
        var shortPacket = new byte[] { 1, 2, 3 };
        Assert.Throws<ArgumentException>(() => ImaAdpcmCodec.Decode(shortPacket));
        Assert.False(ImaAdpcmCodec.TryDecode(shortPacket, out _));

        // 잘못된 스텝 인덱스 (89 이상)
        var badStep = new byte[] { 0, 0, 99, 10, 0, 0, 0, 0, 0, 0 };
        Assert.Throws<ArgumentException>(() => ImaAdpcmCodec.Decode(badStep));
        Assert.False(ImaAdpcmCodec.TryDecode(badStep, out _));

        // 헤더의 샘플 수보다 실제 페이로드가 잘린 패킷
        var truncated = new byte[] { 0, 0, 0, 100, 0, 1, 2 };
        Assert.Throws<ArgumentException>(() => ImaAdpcmCodec.Decode(truncated));
        Assert.False(ImaAdpcmCodec.TryDecode(truncated, out _));

        // 최대 샘플 수 초과 위조 헤더 (DoS 방어)
        var dosHeader = new byte[] { 0, 0, 0, 0xFF, 0x7F, 0, 0 };
        Assert.Throws<ArgumentException>(() => ImaAdpcmCodec.Decode(dosHeader));
        Assert.False(ImaAdpcmCodec.TryDecode(dosHeader, out _));
    }
}
