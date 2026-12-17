using System;
using System.Collections.Generic;
using Godot;

namespace Game.Theme;

/// <summary>
/// BGM / SFX 오디오 드롭인 로더 + 따뜻한 보드게임 톤 프로시저럴 WAV 폴백 합성기.
/// - res://Assets/Audio/BGM/<key>.ogg(.wav) 및 res://Assets/Audio/SFX/<key>.ogg(.wav)에
///   외부 음원이 존재하면 자동으로 우선 로드한다.
/// - 파일이 아직 없는 경우에도 날카로운 단순 사인파 대신 부드러운 ADSR 엔벨로프와 배음 감쇠가 적용된
///   마림바·하프·우드블록·따뜻한 신스 패드 톤의 PCM16 WAV를 메모리에서 생성·캐싱한다.
/// </summary>
public static class AudioAssetLoader
{
    public const int DefaultSampleRate = 22050;

    // BGM 키 상수
    public const string BgmLobbyArctic = "bgm_lobby_arctic";
    public const string BgmLobbyAquarium = "bgm_lobby_aquarium";
    public const string BgmDayArctic = "bgm_day_arctic";
    public const string BgmDayAquarium = "bgm_day_aquarium";
    public const string BgmVote = "bgm_vote";
    public const string BgmNight = "bgm_night";
    public const string BgmResultCitizen = "bgm_result_citizen";
    public const string BgmResultPredator = "bgm_result_predator";

    // SFX 키 상수
    public const string SfxUiClick = "sfx_ui_click";
    public const string SfxSkinSelect = "sfx_skin_select";
    public const string SfxThemeSwitch = "sfx_theme_switch";
    public const string SfxCardFlip = "sfx_card_flip";
    public const string SfxPhaseNight = "sfx_phase_night";
    public const string SfxPhaseDay = "sfx_phase_day";
    public const string SfxPhaseVote = "sfx_phase_vote";
    public const string SfxNightTarget = "sfx_night_target";
    public const string SfxVoteSubmit = "sfx_vote_submit";
    public const string SfxPingSuspect = "sfx_ping_suspect";
    public const string SfxPingChat = "sfx_ping_chat";
    public const string SfxEarlySkip = "sfx_early_skip";
    public const string SfxCountdownTick = "sfx_countdown_tick";
    public const string SfxElimination = "sfx_elimination";
    public const string SfxVictory = "sfx_victory";
    public const string SfxDefeat = "sfx_defeat";

    private static readonly Dictionary<string, AudioStream> Cache = new(StringComparer.Ordinal);

    public static AudioStream LoadOrCreateBgm(string bgmKey)
    {
        var cacheKey = $"BGM:{bgmKey}";
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var loaded = TryLoadDropInAudio($"res://Assets/Audio/BGM/{bgmKey}", loop: true)
            ?? SynthesizeProceduralBgm(bgmKey);

        Cache[cacheKey] = loaded;
        return loaded;
    }

    public static AudioStream LoadOrCreateSfx(string sfxKey)
    {
        var cacheKey = $"SFX:{sfxKey}";
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var loaded = TryLoadDropInAudio($"res://Assets/Audio/SFX/{sfxKey}", loop: false)
            ?? SynthesizeProceduralSfx(sfxKey);

        Cache[cacheKey] = loaded;
        return loaded;
    }

    public static void ClearCache()
    {
        Cache.Clear();
    }

    private static AudioStream? TryLoadDropInAudio(string basePathWithoutExt, bool loop)
    {
        return TryLoadSingleAudio(basePathWithoutExt + ".ogg", isOgg: true, loop)
            ?? TryLoadSingleAudio(basePathWithoutExt + ".wav", isOgg: false, loop);
    }

    private static AudioStream? TryLoadSingleAudio(string resPath, bool isOgg, bool loop)
    {
        // 1. Godot 임포트 캐시(.import)가 이미 존재하면 ResourceLoader 우선 사용
        if (FileAccess.FileExists(resPath + ".import") && ResourceLoader.Exists(resPath))
        {
            var resStream = ResourceLoader.Load<AudioStream>(resPath);
            if (resStream is not null)
            {
                ConfigureLoop(resStream, loop);
                return resStream;
            }
        }

        // 2. CLI/초기 드롭인 실행 등 .import가 없는 경우 바이트 직접 로드 (경고 로그 0건)
        if (!FileAccess.FileExists(resPath))
        {
            return null;
        }

        var bytes = FileAccess.GetFileAsBytes(resPath);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        AudioStream? stream = isOgg
            ? AudioStreamOggVorbis.LoadFromBuffer(bytes)
            : AudioStreamWav.LoadFromBuffer(bytes);

        if (stream is not null)
        {
            ConfigureLoop(stream, loop);
        }

        return stream;
    }

    private static void ConfigureLoop(AudioStream stream, bool loop)
    {
        if (stream is AudioStreamOggVorbis ogg)
        {
            ogg.Loop = loop;
        }
        else if (stream is AudioStreamWav wav)
        {
            wav.LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
            if (loop && wav.Data is not null && wav.Data.Length > 0 && wav.LoopEnd <= 0)
            {
                var bytesPerFrame = (wav.Format == AudioStreamWav.FormatEnum.Format16Bits ? 2 : 1) * (wav.Stereo ? 2 : 1);
                wav.LoopBegin = 0;
                wav.LoopEnd = wav.Data.Length / Math.Max(1, bytesPerFrame);
            }
        }
    }

    #region Procedural Warm Board-Game BGM Synthesis

    private static AudioStreamWav SynthesizeProceduralBgm(string bgmKey)
    {
        const float duration = 8.0f;
        var sampleCount = (int)(DefaultSampleRate * duration);
        var mix = new float[sampleCount];

        switch (bgmKey)
        {
            case BgmLobbyAquarium:
                // 밝고 경쾌한 아쿠아리움 마림바 + 부드러운 수중 화음 패드 (F Major 9th)
                AddLoopingWarmPad(mix, duration,
                    new[] { 174.61f, 220.00f, 261.63f, 329.63f },
                    new[] { 196.00f, 246.94f, 293.66f, 349.23f },
                    gain: 0.14f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 523.25f, 659.25f, 783.99f, 659.25f, 587.33f, 698.46f, 880.00f, 698.46f,
                            523.25f, 659.25f, 783.99f, 1046.50f, 880.00f, 783.99f, 659.25f, 587.33f },
                    gain: 0.14f, brightness: 0.35f);
                break;

            case BgmDayArctic:
                // 맑은 북극 낮: 포근한 펜타토닉 캘림바/마림바 + 투명한 빙하 패드 (C Major Pentatonic)
                AddLoopingWarmPad(mix, duration,
                    new[] { 130.81f, 196.00f, 261.63f, 329.63f },
                    new[] { 146.83f, 220.00f, 293.66f, 349.23f },
                    gain: 0.13f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 523.25f, 587.33f, 659.25f, 783.99f, 659.25f, 587.33f, 523.25f, 392.00f,
                            440.00f, 523.25f, 659.25f, 783.99f, 880.00f, 783.99f, 659.25f, 587.33f },
                    gain: 0.13f, brightness: 0.28f);
                break;

            case BgmDayAquarium:
                // 경쾌한 아쿠아리움 낮 토론: 통통 튀는 산호 마림바 리듬 (G Major)
                AddLoopingWarmPad(mix, duration,
                    new[] { 196.00f, 246.94f, 293.66f, 392.00f },
                    new[] { 164.81f, 246.94f, 329.63f, 392.00f },
                    gain: 0.12f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 392.00f, 493.88f, 587.33f, 783.99f, 659.25f, 587.33f, 493.88f, 587.33f,
                            523.25f, 659.25f, 783.99f, 659.25f, 587.33f, 493.88f, 440.00f, 493.88f },
                    gain: 0.15f, brightness: 0.38f);
                break;

            case BgmVote:
                // 낮 처형 투표: 긴장감 있는 따뜻한 우드블록 펄스 + D 단조 서스펜스 패드
                AddLoopingWarmPad(mix, duration,
                    new[] { 146.83f, 174.61f, 220.00f, 261.63f },
                    new[] { 130.81f, 174.61f, 220.00f, 293.66f },
                    gain: 0.14f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 293.66f, 349.23f, 440.00f, 349.23f, 329.63f, 349.23f, 440.00f, 466.16f,
                            293.66f, 349.23f, 440.00f, 523.25f, 440.00f, 349.23f, 329.63f, 293.66f },
                    gain: 0.15f, brightness: 0.25f);
                AddLoopingWoodPulse(mix, duration, beats: 16, gain: 0.08f);
                break;

            case BgmNight:
                // 심야 미스터리 앰비언트: 깊은 극야 저음 패드 + 희미한 오로라 첼레스타 울림 (A Minor 9)
                AddLoopingWarmPad(mix, duration,
                    new[] { 110.00f, 164.81f, 196.00f, 246.94f },
                    new[] { 98.00f, 146.83f, 196.00f, 220.00f },
                    gain: 0.17f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 440.00f, 0f, 523.25f, 0f, 659.25f, 0f, 493.88f, 0f,
                            392.00f, 0f, 493.88f, 0f, 587.33f, 0f, 440.00f, 0f },
                    gain: 0.10f, brightness: 0.18f);
                break;

            case BgmResultCitizen:
                // 시민 승리 후 잔잔한 축하 마무리 루프
                AddLoopingWarmPad(mix, duration,
                    new[] { 130.81f, 164.81f, 196.00f, 246.94f },
                    new[] { 174.61f, 220.00f, 261.63f, 329.63f },
                    gain: 0.14f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 523.25f, 659.25f, 783.99f, 1046.50f, 783.99f, 659.25f, 587.33f, 659.25f,
                            698.46f, 880.00f, 1046.50f, 880.00f, 783.99f, 659.25f, 587.33f, 523.25f },
                    gain: 0.12f, brightness: 0.30f);
                break;

            case BgmResultPredator:
                // 포식자 승리 후 묵직하고 여운 있는 심해 엔딩 루프
                AddLoopingWarmPad(mix, duration,
                    new[] { 110.00f, 130.81f, 164.81f, 220.00f },
                    new[] { 87.31f, 130.81f, 174.61f, 196.00f },
                    gain: 0.16f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 329.63f, 0f, 293.66f, 261.63f, 220.00f, 0f, 261.63f, 0f,
                            293.66f, 0f, 261.63f, 246.94f, 220.00f, 0f, 196.00f, 0f },
                    gain: 0.11f, brightness: 0.18f);
                break;

            default:
                // BgmLobbyArctic: 포근한 북극 유빙 마을 보드게임 로비 (D Major Pentatonic)
                AddLoopingWarmPad(mix, duration,
                    new[] { 146.83f, 220.00f, 293.66f, 369.99f },
                    new[] { 123.47f, 185.00f, 246.94f, 329.63f },
                    gain: 0.14f);
                AddLoopingMarimbaPattern(mix, duration,
                    new[] { 587.33f, 0f, 739.99f, 880.00f, 739.99f, 0f, 659.25f, 587.33f,
                            493.88f, 0f, 587.33f, 739.99f, 659.25f, 0f, 587.33f, 440.00f },
                    gain: 0.13f, brightness: 0.28f);
                break;
        }

        // 루프 경계 클릭음 완전 제거 (양 끝 40ms 코사인 크로스페이드)
        SmoothLoopEdges(mix, fadeSamples: DefaultSampleRate / 25);
        return CreateWavFromMono(mix, loop: true);
    }

    private static void AddLoopingWarmPad(
        float[] mix,
        float duration,
        float[] chordA,
        float[] chordB,
        float gain)
    {
        var half = duration * 0.5f;
        var count = mix.Length;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)DefaultSampleRate;
            var phase = t / duration;
            // 두 화음 사이를 부드러운 코사인 크로스페이드로 순환
            var blendB = 0.5f - 0.5f * MathF.Cos(MathF.PI * 2f * phase);
            var blendA = 1f - blendB;
            var breathe = 0.85f + 0.15f * MathF.Sin(MathF.PI * 2f * (t / half));

            var sampleA = 0f;
            foreach (var f in chordA)
            {
                var w = MathF.Tau * f * t;
                sampleA += MathF.Sin(w) + 0.22f * MathF.Sin(w * 2f) + 0.06f * MathF.Sin(w * 3f);
            }

            var sampleB = 0f;
            foreach (var f in chordB)
            {
                var w = MathF.Tau * f * t;
                sampleB += MathF.Sin(w) + 0.22f * MathF.Sin(w * 2f) + 0.06f * MathF.Sin(w * 3f);
            }

            var normA = chordA.Length > 0 ? sampleA / chordA.Length : 0f;
            var normB = chordB.Length > 0 ? sampleB / chordB.Length : 0f;
            mix[i] += (normA * blendA + normB * blendB) * gain * breathe;
        }
    }

    private static void AddLoopingMarimbaPattern(
        float[] mix,
        float duration,
        float[] notesHz,
        float gain,
        float brightness)
    {
        if (notesHz.Length == 0)
        {
            return;
        }

        var stepDuration = duration / notesHz.Length;
        for (var idx = 0; idx < notesHz.Length; idx++)
        {
            var freq = notesHz[idx];
            if (freq <= 1f)
            {
                continue;
            }

            var startSample = (int)(idx * stepDuration * DefaultSampleRate);
            AddWarmPluckNote(mix, startSample, freq, noteDuration: MathF.Min(0.55f, stepDuration * 1.15f), gain, brightness, wrapLoop: true);
        }
    }

    private static void AddLoopingWoodPulse(float[] mix, float duration, int beats, float gain)
    {
        var step = duration / beats;
        for (var b = 0; b < beats; b++)
        {
            var start = (int)(b * step * DefaultSampleRate);
            var accent = (b % 4 == 0) ? 1.0f : (b % 2 == 0 ? 0.65f : 0.35f);
            var freq = (b % 4 == 0) ? 310f : 420f;
            AddWoodblockHit(mix, start, freq, duration: 0.055f, gain: gain * accent, wrapLoop: true);
        }
    }

    #endregion

    #region Procedural Warm Board-Game SFX Synthesis

    private static AudioStreamWav SynthesizeProceduralSfx(string sfxKey)
    {
        float[] buf;
        switch (sfxKey)
        {
            case SfxUiClick:
                buf = NewBuffer(0.085f);
                AddWoodblockHit(buf, 0, freqHz: 680f, duration: 0.055f, gain: 0.36f);
                AddWarmPluckNote(buf, 0, freqHz: 1020f, noteDuration: 0.05f, gain: 0.14f, brightness: 0.2f);
                break;

            case SfxSkinSelect:
                buf = NewBuffer(0.19f);
                AddWarmPluckNote(buf, 0, 523.25f, 0.11f, 0.32f, 0.35f);
                AddWarmPluckNote(buf, Samples(0.055f), 783.99f, 0.13f, 0.34f, 0.35f);
                break;

            case SfxThemeSwitch:
                buf = NewBuffer(0.46f);
                AddWarmPluckNote(buf, 0, 440.00f, 0.22f, 0.24f, 0.30f);
                AddWarmPluckNote(buf, Samples(0.07f), 554.37f, 0.24f, 0.24f, 0.32f);
                AddWarmPluckNote(buf, Samples(0.14f), 659.25f, 0.26f, 0.26f, 0.34f);
                AddWarmPluckNote(buf, Samples(0.21f), 880.00f, 0.24f, 0.28f, 0.36f);
                break;

            case SfxCardFlip:
                buf = NewBuffer(0.32f);
                AddSoftFilteredNoise(buf, 0, duration: 0.12f, gain: 0.18f, seed: 42);
                AddWarmPluckNote(buf, Samples(0.06f), 587.33f, 0.18f, 0.26f, 0.28f);
                AddWarmPluckNote(buf, Samples(0.12f), 880.00f, 0.20f, 0.28f, 0.32f);
                break;

            case SfxPhaseNight:
                buf = NewBuffer(0.68f);
                AddWarmBell(buf, 0, 293.66f, 0.52f, 0.30f);
                AddWarmBell(buf, Samples(0.14f), 220.00f, 0.54f, 0.32f);
                break;

            case SfxPhaseDay:
                buf = NewBuffer(0.56f);
                AddWarmPluckNote(buf, 0, 523.25f, 0.28f, 0.26f, 0.32f);
                AddWarmPluckNote(buf, Samples(0.09f), 659.25f, 0.28f, 0.28f, 0.34f);
                AddWarmPluckNote(buf, Samples(0.18f), 783.99f, 0.36f, 0.32f, 0.36f);
                break;

            case SfxPhaseVote:
                buf = NewBuffer(0.45f);
                AddWoodblockHit(buf, 0, 340f, 0.08f, 0.36f);
                AddWoodblockHit(buf, Samples(0.11f), 280f, 0.10f, 0.42f);
                AddWarmBell(buf, Samples(0.11f), 349.23f, 0.32f, 0.22f);
                break;

            case SfxNightTarget:
                buf = NewBuffer(0.24f);
                AddWarmBell(buf, 0, 440.00f, 0.18f, 0.24f);
                AddWarmPluckNote(buf, Samples(0.04f), 659.25f, 0.18f, 0.22f, 0.22f);
                break;

            case SfxVoteSubmit:
                buf = NewBuffer(0.22f);
                AddWoodblockHit(buf, 0, 460f, 0.07f, 0.40f);
                AddWarmPluckNote(buf, Samples(0.03f), 587.33f, 0.16f, 0.26f, 0.24f);
                break;

            case SfxPingSuspect:
                buf = NewBuffer(0.36f);
                AddWarmPluckNote(buf, 0, 554.37f, 0.14f, 0.34f, 0.48f);
                AddWarmPluckNote(buf, Samples(0.09f), 523.25f, 0.24f, 0.36f, 0.50f);
                AddWoodblockHit(buf, 0, 380f, 0.07f, 0.28f);
                break;

            case SfxPingChat:
                buf = NewBuffer(0.15f);
                AddWarmPluckNote(buf, 0, 740.00f, 0.12f, 0.24f, 0.26f);
                break;

            case SfxEarlySkip:
                buf = NewBuffer(0.24f);
                AddWarmPluckNote(buf, 0, 587.33f, 0.12f, 0.28f, 0.30f);
                AddWarmPluckNote(buf, Samples(0.07f), 880.00f, 0.16f, 0.30f, 0.32f);
                break;

            case SfxCountdownTick:
                buf = NewBuffer(0.08f);
                AddWoodblockHit(buf, 0, 860f, 0.045f, 0.28f);
                break;

            case SfxElimination:
                buf = NewBuffer(0.62f);
                AddWarmBell(buf, 0, 196.00f, 0.42f, 0.36f);
                AddWarmBell(buf, Samples(0.12f), 146.83f, 0.48f, 0.40f);
                AddSoftFilteredNoise(buf, 0, 0.18f, 0.16f, seed: 99);
                break;

            case SfxVictory:
                buf = NewBuffer(0.86f);
                AddWarmPluckNote(buf, 0, 523.25f, 0.25f, 0.28f, 0.34f);
                AddWarmPluckNote(buf, Samples(0.10f), 659.25f, 0.25f, 0.30f, 0.34f);
                AddWarmPluckNote(buf, Samples(0.20f), 783.99f, 0.28f, 0.32f, 0.36f);
                AddWarmBell(buf, Samples(0.30f), 1046.50f, 0.54f, 0.36f);
                AddWarmBell(buf, Samples(0.30f), 523.25f, 0.54f, 0.24f);
                break;

            case SfxDefeat:
                buf = NewBuffer(0.80f);
                AddWarmBell(buf, 0, 392.00f, 0.28f, 0.28f);
                AddWarmBell(buf, Samples(0.16f), 349.23f, 0.28f, 0.28f);
                AddWarmBell(buf, Samples(0.32f), 293.66f, 0.46f, 0.34f);
                AddWarmBell(buf, Samples(0.32f), 196.00f, 0.46f, 0.24f);
                break;

            default:
                buf = NewBuffer(0.12f);
                AddWarmPluckNote(buf, 0, 659.25f, 0.10f, 0.25f, 0.25f);
                break;
        }

        return CreateWavFromMono(buf, loop: false);
    }

    #endregion

    #region DSP Building Blocks

    private static float[] NewBuffer(float seconds) =>
        new float[Math.Max(64, (int)(DefaultSampleRate * seconds))];

    private static int Samples(float seconds) =>
        Math.Max(0, (int)(DefaultSampleRate * seconds));

    private static void AddWarmPluckNote(
        float[] buf,
        int startSample,
        float freqHz,
        float noteDuration,
        float gain,
        float brightness,
        bool wrapLoop = false)
    {
        var len = Math.Max(32, (int)(DefaultSampleRate * noteDuration));
        var attack = Math.Max(16, (int)(DefaultSampleRate * 0.008f));

        for (var i = 0; i < len; i++)
        {
            var idx = startSample + i;
            if (wrapLoop)
            {
                idx %= buf.Length;
            }
            else if (idx < 0 || idx >= buf.Length)
            {
                continue;
            }

            var t = i / (float)DefaultSampleRate;
            var attackEnv = i < attack ? (i / (float)attack) : 1.0f;
            var decayEnv = MathF.Exp(-t * (5.2f / MathF.Max(0.08f, noteDuration)));
            var tailFade = i > len - 64 ? (len - i) / 64f : 1f;
            var env = attackEnv * decayEnv * tailFade;

            var w = MathF.Tau * freqHz * t;
            // 고차 배음이 기본음보다 빠르게 감쇠해 따뜻한 목재 마림바/하프 음색 형성
            var harmDecay = MathF.Exp(-t * 14f);
            var sig = MathF.Sin(w)
                + brightness * 0.45f * harmDecay * MathF.Sin(w * 2.0f)
                + brightness * 0.20f * harmDecay * MathF.Sin(w * 3.0f);

            buf[idx] += sig * env * gain;
        }
    }

    private static void AddWarmBell(
        float[] buf,
        int startSample,
        float freqHz,
        float duration,
        float gain)
    {
        var len = Math.Max(64, (int)(DefaultSampleRate * duration));
        var attack = Math.Max(24, (int)(DefaultSampleRate * 0.015f));

        for (var i = 0; i < len; i++)
        {
            var idx = startSample + i;
            if (idx < 0 || idx >= buf.Length)
            {
                continue;
            }

            var t = i / (float)DefaultSampleRate;
            var attackEnv = i < attack ? (i / (float)attack) : 1.0f;
            var decay = MathF.Exp(-t * (3.6f / MathF.Max(0.15f, duration)));
            var tail = i > len - 96 ? (len - i) / 96f : 1f;
            var env = attackEnv * decay * tail;

            var w = MathF.Tau * freqHz * t;
            var overtoneDecay = MathF.Exp(-t * 7.5f);
            var sig = MathF.Sin(w)
                + 0.30f * overtoneDecay * MathF.Sin(w * 2.0f)
                + 0.12f * overtoneDecay * MathF.Sin(w * 2.98f);

            buf[idx] += sig * env * gain;
        }
    }

    private static void AddWoodblockHit(
        float[] buf,
        int startSample,
        float freqHz,
        float duration,
        float gain,
        bool wrapLoop = false)
    {
        var len = Math.Max(24, (int)(DefaultSampleRate * duration));
        var attack = Math.Max(8, (int)(DefaultSampleRate * 0.0025f));

        for (var i = 0; i < len; i++)
        {
            var idx = startSample + i;
            if (wrapLoop)
            {
                idx %= buf.Length;
            }
            else if (idx < 0 || idx >= buf.Length)
            {
                continue;
            }

            var t = i / (float)DefaultSampleRate;
            var attackEnv = i < attack ? (i / (float)attack) : 1.0f;
            var decay = MathF.Exp(-t * (7.0f / MathF.Max(0.02f, duration)));
            var env = attackEnv * decay;

            // 우드블록 특유의 빠른 피치 드롭 + 2.4배 비정수 배음
            var pitchSweep = freqHz * (1.0f + 0.16f * MathF.Exp(-t * 80f));
            var w = MathF.Tau * pitchSweep * t;
            var sig = MathF.Sin(w) + 0.28f * MathF.Exp(-t * 45f) * MathF.Sin(w * 2.42f);

            buf[idx] += sig * env * gain;
        }
    }

    private static void AddSoftFilteredNoise(float[] buf, int startSample, float duration, float gain, int seed)
    {
        var rng = new Random(seed);
        var len = Math.Max(32, (int)(DefaultSampleRate * duration));
        var lp = 0f;

        for (var i = 0; i < len; i++)
        {
            var idx = startSample + i;
            if (idx < 0 || idx >= buf.Length)
            {
                continue;
            }

            var norm = i / (float)len;
            var env = MathF.Sin(MathF.PI * norm) * MathF.Exp(-norm * 1.8f);
            var white = (float)(rng.NextDouble() * 2.0 - 1.0);
            lp = lp * 0.72f + white * 0.28f;
            buf[idx] += lp * env * gain;
        }
    }

    private static void SmoothLoopEdges(float[] buf, int fadeSamples)
    {
        var n = Math.Min(fadeSamples, buf.Length / 4);
        for (var i = 0; i < n; i++)
        {
            var k = 0.5f - 0.5f * MathF.Cos(MathF.PI * i / n);
            buf[i] *= k;
            buf[buf.Length - 1 - i] *= k;
        }
    }

    private static AudioStreamWav CreateWavFromMono(float[] samples, bool loop)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            // 부드러운 소프트 클리핑으로 피크 왜곡 방지
            var shaped = MathF.Tanh(samples[i] * 0.92f);
            var val = (short)Math.Clamp((int)MathF.Round(shaped * 30000f), short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)(val & 0xFF);
            pcm[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = DefaultSampleRate,
            Stereo = false,
            Data = pcm,
            LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
            LoopBegin = 0,
            LoopEnd = samples.Length
        };
    }

    #endregion
}
