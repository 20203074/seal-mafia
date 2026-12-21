namespace Game.Domain;

/// <summary>
/// 외부 네이티브 라이브러리 의존성 없는 순수 C# 4-bit IMA-ADPCM 음성 코덱 (16kHz 모노 PCM <-> 4-bit ADPCM, 약 4:1 압축).
/// - 패킷당 5바이트 자립 헤더(int16 초기 예측치 + byte 스텝 인덱스 + ushort 샘플 수)를 포함하므로
///   UDP/Unreliable 환경에서 패킷 손실이 발생해도 후속 패킷의 디코딩 상태가 오염되지 않는다.
/// </summary>
public static class ImaAdpcmCodec
{
    public const int TargetSampleRateHz = 16000;
    public const int HeaderBytes = 5;
    public const int MaxSamplesPerPacket = 4096;

    private static readonly int[] IndexTable =
    {
        -1, -1, -1, -1, 2, 4, 6, 8,
        -1, -1, -1, -1, 2, 4, 6, 8
    };

    private static readonly int[] StepSizeTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
        19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
        130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
        337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
        876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
        2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
        5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
    };

    /// <summary>
    /// 16-bit 모노 PCM 샘플을 자립형 4-bit IMA-ADPCM 바이트 패킷으로 압축한다.
    /// initialStepIndex가 음수이면 초기 기울기에서 최적 스텝 인덱스를 자동 추정해 20ms 패킷 경계 과부하를 방지한다.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<short> pcmSamples, int initialStepIndex = -1)
    {
        var sampleCount = pcmSamples.Length;
        if (sampleCount == 0)
        {
            return Array.Empty<byte>();
        }

        if (sampleCount > MaxSamplesPerPacket)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pcmSamples),
                $"단일 패킷 샘플 수({sampleCount})는 최대 허용치({MaxSamplesPerPacket})를 초과할 수 없습니다.");
        }

        var stepIndex = initialStepIndex >= 0
            ? Math.Clamp(initialStepIndex, 0, StepSizeTable.Length - 1)
            : EstimateInitialStepIndex(pcmSamples);
        int predictor = pcmSamples[0];

        // 첫 샘플은 헤더의 predictor로 직접 보존하고, 나머지 (sampleCount - 1)개 샘플을 4-bit 니블로 패킹
        var remainingSamples = sampleCount - 1;
        var payloadBytes = (remainingSamples + 1) / 2;
        var output = new byte[HeaderBytes + payloadBytes];

        output[0] = (byte)(predictor & 0xFF);
        output[1] = (byte)((predictor >> 8) & 0xFF);
        output[2] = (byte)stepIndex;
        output[3] = (byte)(sampleCount & 0xFF);
        output[4] = (byte)((sampleCount >> 8) & 0xFF);

        var outIndex = HeaderBytes;
        var writeHighNibble = false;
        byte currentByte = 0;

        for (var i = 1; i < sampleCount; i++)
        {
            var step = StepSizeTable[stepIndex];
            var diff = pcmSamples[i] - predictor;
            var nibble = 0;

            if (diff < 0)
            {
                nibble = 8;
                diff = -diff;
            }

            var vpDiff = step >> 3;
            if (diff >= step)
            {
                nibble |= 4;
                diff -= step;
                vpDiff += step;
            }

            step >>= 1;
            if (diff >= step)
            {
                nibble |= 2;
                diff -= step;
                vpDiff += step;
            }

            step >>= 1;
            if (diff >= step)
            {
                nibble |= 1;
                vpDiff += step;
            }

            predictor = (nibble & 8) != 0 ? predictor - vpDiff : predictor + vpDiff;
            predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
            stepIndex = Math.Clamp(stepIndex + IndexTable[nibble], 0, StepSizeTable.Length - 1);

            if (!writeHighNibble)
            {
                currentByte = (byte)(nibble & 0x0F);
                writeHighNibble = true;
            }
            else
            {
                currentByte |= (byte)((nibble & 0x0F) << 4);
                output[outIndex++] = currentByte;
                currentByte = 0;
                writeHighNibble = false;
            }
        }

        if (writeHighNibble)
        {
            output[outIndex] = currentByte;
        }

        return output;
    }

    /// <summary>
    /// 자립형 4-bit IMA-ADPCM 바이트 패킷을 16-bit 모노 PCM 샘플 배열로 복원한다.
    /// 손상되었거나 길이가 맞지 않는 패킷은 ArgumentException을 던진다.
    /// </summary>
    public static short[] Decode(ReadOnlySpan<byte> encodedPacket)
    {
        if (encodedPacket.Length == 0)
        {
            return Array.Empty<short>();
        }

        if (!TryDecodeCore(encodedPacket, out var pcmSamples, out var error))
        {
            throw new ArgumentException(error, nameof(encodedPacket));
        }

        return pcmSamples;
    }

    /// <summary>
    /// 예외 없이 안전하게 IMA-ADPCM 패킷을 디코딩한다 (네트워크 수신 경로용).
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> encodedPacket, out short[] pcmSamples)
    {
        if (encodedPacket.Length == 0)
        {
            pcmSamples = Array.Empty<short>();
            return true;
        }

        return TryDecodeCore(encodedPacket, out pcmSamples, out _);
    }

    private static bool TryDecodeCore(ReadOnlySpan<byte> encodedPacket, out short[] pcmSamples, out string error)
    {
        pcmSamples = Array.Empty<short>();

        if (encodedPacket.Length < HeaderBytes)
        {
            error = $"IMA-ADPCM 패킷 길이가 헤더 크기({HeaderBytes}B)보다 짧습니다. ({encodedPacket.Length}B)";
            return false;
        }

        int predictor = (short)(encodedPacket[0] | (encodedPacket[1] << 8));
        int stepIndex = encodedPacket[2];
        var sampleCount = encodedPacket[3] | (encodedPacket[4] << 8);

        if (stepIndex >= StepSizeTable.Length)
        {
            error = $"유효하지 않은 IMA-ADPCM 스텝 인덱스입니다: {stepIndex}";
            return false;
        }

        if (sampleCount <= 0 || sampleCount > MaxSamplesPerPacket)
        {
            error = $"유효하지 않은 샘플 수입니다: {sampleCount} (허용 1~{MaxSamplesPerPacket})";
            return false;
        }

        var requiredPayloadBytes = ((sampleCount - 1) + 1) / 2;
        var expectedMinLength = HeaderBytes + requiredPayloadBytes;
        if (encodedPacket.Length < expectedMinLength)
        {
            error = $"IMA-ADPCM 패킷이 잘렸습니다. 필요={expectedMinLength}B, 실제={encodedPacket.Length}B";
            return false;
        }

        pcmSamples = new short[sampleCount];
        pcmSamples[0] = (short)predictor;

        var inIndex = HeaderBytes;
        var readHighNibble = false;
        byte currentByte = 0;

        for (var i = 1; i < sampleCount; i++)
        {
            int nibble;
            if (!readHighNibble)
            {
                currentByte = encodedPacket[inIndex++];
                nibble = currentByte & 0x0F;
                readHighNibble = true;
            }
            else
            {
                nibble = (currentByte >> 4) & 0x0F;
                readHighNibble = false;
            }

            var step = StepSizeTable[stepIndex];
            var vpDiff = step >> 3;
            if ((nibble & 4) != 0) vpDiff += step;
            if ((nibble & 2) != 0) vpDiff += step >> 1;
            if ((nibble & 1) != 0) vpDiff += step >> 2;

            predictor = (nibble & 8) != 0 ? predictor - vpDiff : predictor + vpDiff;
            predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
            stepIndex = Math.Clamp(stepIndex + IndexTable[nibble], 0, StepSizeTable.Length - 1);

            pcmSamples[i] = (short)predictor;
        }

        error = string.Empty;
        return true;
    }

    private static int EstimateInitialStepIndex(ReadOnlySpan<short> pcmSamples)
    {
        if (pcmSamples.Length < 2)
        {
            return 0;
        }

        var probeCount = Math.Min(pcmSamples.Length - 1, 8);
        var maxDelta = 0;
        for (var i = 0; i < probeCount; i++)
        {
            var d = Math.Abs(pcmSamples[i + 1] - pcmSamples[i]);
            if (d > maxDelta)
            {
                maxDelta = d;
            }
        }

        var targetStep = maxDelta / 2;
        for (var idx = 0; idx < StepSizeTable.Length; idx++)
        {
            if (StepSizeTable[idx] >= targetStep)
            {
                return idx;
            }
        }

        return StepSizeTable.Length - 1;
    }
}
