using System;
using Godot;

namespace Game.UI;

/// <summary>
/// user://settings.cfg 기반 오디오·화면 사용자 설정 저장소.
/// - Master / BGM / SFX / Voice(Phase 7-2 예약) 볼륨 및 음소거 상태를 저장·복원한다.
/// - --autoplay E2E 실행 시에는 창 크기/전체화면 설정 적용과 디스크 덮어쓰기를 강제 우회하고,
///   다중 인스턴스 스피커 폭주를 막기 위해 안전 음소거를 적용한다.
/// </summary>
public sealed class UserSettingsStore
{
    public const string ConfigPath = "user://settings.cfg";

    private const string SectionAudio = "audio";
    private const string SectionVoice = "voice";
    private const string SectionDisplay = "display";

    public static readonly Vector2I[] ResolutionPresets =
    {
        new(1280, 720),
        new(1600, 900),
        new(1920, 1080)
    };

    public float MasterVolume { get; set; } = 0.85f;
    public float BgmVolume { get; set; } = 0.65f;
    public float SfxVolume { get; set; } = 0.80f;
    public float VoiceVolume { get; set; } = 1.00f;

    public bool MasterMuted { get; set; }
    public bool BgmMuted { get; set; }
    public bool SfxMuted { get; set; }
    public bool VoiceMuted { get; set; }

    public bool VoiceUsePushToTalk { get; set; } = true;
    public float VoiceVadThreshold { get; set; } = 0.14f;
    public string VoiceInputDevice { get; set; } = "Default";
    public bool LocalMicMuted { get; set; }

    public bool BorderlessFullscreen { get; set; }
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 720;

    public bool IsAutoPlayMode { get; }
    public bool PreserveStartupWindow { get; }

    public UserSettingsStore(bool isAutoPlayMode, bool preserveStartupWindow = false)
    {
        IsAutoPlayMode = isAutoPlayMode;
        PreserveStartupWindow = preserveStartupWindow;
    }

    public void Load()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(ConfigPath) != Error.Ok)
        {
            return;
        }

        MasterVolume = Clamp01((float)cfg.GetValue(SectionAudio, "master_volume", MasterVolume));
        BgmVolume = Clamp01((float)cfg.GetValue(SectionAudio, "bgm_volume", BgmVolume));
        SfxVolume = Clamp01((float)cfg.GetValue(SectionAudio, "sfx_volume", SfxVolume));
        VoiceVolume = Clamp01((float)cfg.GetValue(SectionAudio, "voice_volume", VoiceVolume));

        MasterMuted = (bool)cfg.GetValue(SectionAudio, "master_muted", MasterMuted);
        BgmMuted = (bool)cfg.GetValue(SectionAudio, "bgm_muted", BgmMuted);
        SfxMuted = (bool)cfg.GetValue(SectionAudio, "sfx_muted", SfxMuted);
        VoiceMuted = (bool)cfg.GetValue(SectionAudio, "voice_muted", VoiceMuted);

        VoiceUsePushToTalk = (bool)cfg.GetValue(SectionVoice, "use_push_to_talk", VoiceUsePushToTalk);
        VoiceVadThreshold = Mathf.Clamp((float)cfg.GetValue(SectionVoice, "vad_threshold", VoiceVadThreshold), 0.02f, 0.65f);
        VoiceInputDevice = (string)cfg.GetValue(SectionVoice, "input_device", VoiceInputDevice);
        LocalMicMuted = (bool)cfg.GetValue(SectionVoice, "local_mic_muted", LocalMicMuted);

        BorderlessFullscreen = (bool)cfg.GetValue(SectionDisplay, "borderless_fullscreen", BorderlessFullscreen);
        var loadedW = (int)cfg.GetValue(SectionDisplay, "window_width", WindowWidth);
        var loadedH = (int)cfg.GetValue(SectionDisplay, "window_height", WindowHeight);
        if (loadedW >= 640 && loadedH >= 480)
        {
            WindowWidth = loadedW;
            WindowHeight = loadedH;
        }
    }

    public void Save()
    {
        // E2E 자동 실행 중에는 개발자의 개인 설정 파일(user://settings.cfg)을 덮어쓰지 않는다.
        if (IsAutoPlayMode)
        {
            return;
        }

        var cfg = new ConfigFile();
        cfg.SetValue(SectionAudio, "master_volume", Clamp01(MasterVolume));
        cfg.SetValue(SectionAudio, "bgm_volume", Clamp01(BgmVolume));
        cfg.SetValue(SectionAudio, "sfx_volume", Clamp01(SfxVolume));
        cfg.SetValue(SectionAudio, "voice_volume", Clamp01(VoiceVolume));

        cfg.SetValue(SectionAudio, "master_muted", MasterMuted);
        cfg.SetValue(SectionAudio, "bgm_muted", BgmMuted);
        cfg.SetValue(SectionAudio, "sfx_muted", SfxMuted);
        cfg.SetValue(SectionAudio, "voice_muted", VoiceMuted);

        cfg.SetValue(SectionVoice, "use_push_to_talk", VoiceUsePushToTalk);
        cfg.SetValue(SectionVoice, "vad_threshold", Mathf.Clamp(VoiceVadThreshold, 0.02f, 0.65f));
        cfg.SetValue(SectionVoice, "input_device", string.IsNullOrWhiteSpace(VoiceInputDevice) ? "Default" : VoiceInputDevice);
        cfg.SetValue(SectionVoice, "local_mic_muted", LocalMicMuted);

        cfg.SetValue(SectionDisplay, "borderless_fullscreen", BorderlessFullscreen);
        cfg.SetValue(SectionDisplay, "window_width", WindowWidth);
        cfg.SetValue(SectionDisplay, "window_height", WindowHeight);

        var err = cfg.Save(ConfigPath);
        if (err != Error.Ok)
        {
            GD.PushWarning($"[Settings] Failed to save {ConfigPath}: {err}");
        }
    }

    public void ApplyAudioSettings()
    {
        AudioManagerNode.EnsureAudioBuses();

        // --autoplay 다중 인스턴스 동시 실행 시 스피커 폭주를 막기 위해 Master 버스를 안전 음소거한다.
        AudioManagerNode.ApplyBusVolumeAndMute(
            AudioManagerNode.MasterBusName,
            MasterVolume,
            MasterMuted || IsAutoPlayMode);
        AudioManagerNode.ApplyBusVolumeAndMute(AudioManagerNode.BgmBusName, BgmVolume, BgmMuted);
        AudioManagerNode.ApplyBusVolumeAndMute(AudioManagerNode.SfxBusName, SfxVolume, SfxMuted);
        AudioManagerNode.ApplyBusVolumeAndMute(AudioManagerNode.VoiceBusName, VoiceVolume, VoiceMuted);
    }

    public void ApplyDisplaySettings(bool isStartup = false)
    {
        // --autoplay E2E 실행 또는 --preserve-window 시작 시에는 CLI 창 배치를 덮어쓰지 않는다.
        if (IsAutoPlayMode || (isStartup && PreserveStartupWindow))
        {
            return;
        }

        if (BorderlessFullscreen)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
            return;
        }

        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        var usable = DisplayServer.ScreenGetUsableRect();
        var targetW = Math.Clamp(WindowWidth, 800, Math.Max(800, usable.Size.X));
        var targetH = Math.Clamp(WindowHeight, 540, Math.Max(540, usable.Size.Y));
        DisplayServer.WindowSetSize(new Vector2I(targetW, targetH));
    }

    private static float Clamp01(float value) =>
        float.IsNaN(value) || float.IsInfinity(value) ? 0.8f : Mathf.Clamp(value, 0f, 1f);
}
