using System;
using System.Collections.Generic;
using Game.Domain;
using Game.Network;
using Godot;

namespace Game.UI;

/// <summary>
/// 로컬 마이크 캡처(16kHz 모노 다운샘플링 + 소프트 노이즈 게이트 + IMA-ADPCM 인코딩),
/// 피어별 지터 버퍼 재생(Voice 버스 + AudioStreamGenerator), 플레이어별 개별 음소거/볼륨(0~150%),
/// 및 보안 격리 발화 상태 추적을 담당하는 인게임 음성 채팅 매니저 노드.
/// - 마이크가 없거나 --autoplay E2E 환경에서는 하드웨어 캡처를 에러 없이 안전 우회한다.
/// - 수신 측 발화 상태(OnPeerSpeakingChanged)는 오직 Host 릴레이로부터 실제로 도착한 음성 프레임에서만 갱신된다.
/// </summary>
[GlobalClass]
public partial class VoiceChatManagerNode : Node
{
    public const string CaptureBusName = "VoiceCapture";
    public const int PacketSampleCount = 320; // 20ms @ 16kHz
    private const float GeneratorBufferSeconds = 0.24f; // 3840 frames @ 16kHz
    private const int DefaultGeneratorCapacityFrames = (int)(ImaAdpcmCodec.TargetSampleRateHz * GeneratorBufferSeconds);
    private const int MaxJitterBufferQueuedFrames = 2240; // ~140ms 지연 상한 (초과 시 오래된 버퍼 정리)
    private const int JitterPreRollFrames = PacketSampleCount; // 20ms 초기 지터 쿠션
    private const int FadeInSamples = 16; // 1ms 팝 방지 페이드인
    private const double SpeakingHoldSeconds = 0.42;
    private const double VadHangoverSeconds = 0.28;

    private sealed class PeerPlaybackState
    {
        public long PeerId { get; init; }
        public AudioStreamPlayer? Player { get; set; }
        public AudioStreamGeneratorPlayback? Playback { get; set; }
        public int CapacityFrames { get; set; } = DefaultGeneratorCapacityFrames;
        public bool NeedsFadeIn { get; set; } = true;
        public float VolumeScale { get; set; } = 1.0f;
        public bool IsMuted { get; set; }
        public bool IsSpeaking { get; set; }
        public VoiceChannelKind ActiveChannel { get; set; } = VoiceChannelKind.Muted;
        public double LastVoiceFrameTimeSec { get; set; } = -100.0;
        public uint LastSequenceNumber { get; set; }
        public bool HasSequence { get; set; }
    }

    private SessionSecurityBridge? _securityBridge;
    private UserSettingsStore? _settings;
    private bool _isAutoPlayMode;

    // 로컬 마이크 캡처 파이프라인
    private AudioStreamPlayer? _micPlayer;
    private AudioEffectCapture? _captureEffect;
    private readonly List<short> _capturePcmQueue = new(1024);
    private float _resampleCarryPos;
    private float _prevCaptureMono;
    private float _smoothedGateGain;
    private uint _outgoingSequence;
    private double _lastVadAboveThresholdTimeSec = -100.0;
    private double _localSpeakingUntilSec = -100.0;
    private bool _localWasSpeaking;
    private VoiceChannelKind _localSpeakingChannel = VoiceChannelKind.Muted;

    // 1인 코덱 루프백 테스트 전용 재생기 (Voice 버스 경유, 네트워크 미송신)
    private AudioStreamPlayer? _loopbackPlayer;
    private AudioStreamGeneratorPlayback? _loopbackPlayback;
    private int _loopbackCapacityFrames = DefaultGeneratorCapacityFrames;
    private bool _loopbackNeedsFadeIn = true;

    // 피어별 재생 & 발화 상태
    private readonly Dictionary<long, PeerPlaybackState> _peers = new();

    // 진단 및 E2E 보안 검증용 카운터
    private readonly Dictionary<long, int> _receivedFramesBySender = new();
    private readonly Dictionary<long, VoiceChannelKind> _lastReceivedChannelBySender = new();

    public bool IsMicrophoneAvailable { get; private set; }
    public bool IsLoopbackTestEnabled { get; private set; }
    public float LocalInputLevel01 { get; private set; }
    public bool IsLocalTransmitting { get; private set; }
    public int TotalReceivedVoiceFrames { get; private set; }
    public int TotalSentVoiceFrames { get; private set; }
    public int TotalDecodedSamples { get; private set; }
    public int TotalLoopbackFrames { get; private set; }

    public event Action<long, bool, VoiceChannelKind>? OnPeerSpeakingChanged;
    public event Action<float, bool>? OnLocalMicStateUpdated;
    public event Action<bool>? OnLoopbackStateChanged;
    public event Action? OnVoiceConfigOrMuteChanged;

    public void Initialize(
        SessionSecurityBridge securityBridge,
        UserSettingsStore settings,
        bool isAutoPlayMode)
    {
        Unsubscribe();

        _securityBridge = securityBridge;
        _settings = settings;
        _isAutoPlayMode = isAutoPlayMode;

        _securityBridge.OnVoiceFrameReceived += HandleVoiceFrameReceived;
        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnMatchReset += HandleMatchReset;
        _securityBridge.OnPlayersUpdated += HandlePlayersUpdated;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _securityBridge.OnVoiceSettingsUpdated += HandleVoiceSettingsUpdated;

        AudioManagerNode.EnsureAudioBuses();
        SetupLocalMicrophoneCaptureSafely();
    }

    public override void _ExitTree()
    {
        SetLoopbackTestEnabled(false);
        Unsubscribe();
        StopAllPeerPlayback();
        if (_loopbackPlayer is not null)
        {
            _loopbackPlayer.Stop();
            _loopbackPlayer.QueueFree();
            _loopbackPlayer = null;
            _loopbackPlayback = null;
        }

        if (_micPlayer is not null && _micPlayer.Playing)
        {
            _micPlayer.Stop();
        }
    }

    public override void _Process(double delta)
    {
        if (_securityBridge is null)
        {
            return;
        }

        var now = GetNowSeconds();
        ProcessLocalCapture(now, (float)delta);
        UpdateSpeakingExpirations(now);
    }

    #region Public Controls & Queries

    public static string[] GetAvailableInputDevices()
    {
        try
        {
            var devices = AudioServer.GetInputDeviceList();
            return devices is { Length: > 0 } ? devices : new[] { "Default" };
        }
        catch
        {
            return new[] { "Default" };
        }
    }

    public void SelectInputDevice(string deviceName)
    {
        var safeName = string.IsNullOrWhiteSpace(deviceName) ? "Default" : deviceName;
        if (_settings is not null)
        {
            _settings.VoiceInputDevice = safeName;
            _settings.Save();
        }

        if (_isAutoPlayMode)
        {
            OnVoiceConfigOrMuteChanged?.Invoke();
            return;
        }

        try
        {
            AudioServer.InputDevice = safeName;
            EnsureCaptureBus();
            ResetCaptureResamplerState();

            if (_micPlayer is null || _captureEffect is null)
            {
                SetupLocalMicrophoneCaptureSafely();
            }
            else
            {
                _captureEffect.ClearBuffer();
                _micPlayer.Stop();
                _micPlayer.Play();
                IsMicrophoneAvailable = true;
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[VoiceChat] InputDevice switch skipped ({safeName}): {ex.Message}");
        }

        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    /// <summary>
    /// 설정 모달용 '내 목소리 테스트(코덱 루프백)'를 켜거나 끈다.
    /// ON 시 실제 송신과 동일한 16kHz 다운샘플링 → 소프트 노이즈 게이트 → IMA-ADPCM 인코딩/디코딩 → Voice 버스 경로로
    /// 본인에게만 재생하며, 네트워크 릴레이 송신과는 완전히 분리된다.
    /// </summary>
    public void SetLoopbackTestEnabled(bool enabled)
    {
        var effective = enabled && !_isAutoPlayMode && IsMicrophoneAvailable;
        if (IsLoopbackTestEnabled == effective)
        {
            if (!effective)
            {
                StopLoopbackPlayback();
            }

            return;
        }

        IsLoopbackTestEnabled = effective;
        ResetCaptureResamplerState();

        if (effective)
        {
            EnsureCaptureBus();
            EnsureLoopbackPlayback();
            _loopbackPlayback?.ClearBuffer();
            _loopbackNeedsFadeIn = true;
            ClearLocalSpeaking(GetNowSeconds());
        }
        else
        {
            StopLoopbackPlayback();
        }

        OnLoopbackStateChanged?.Invoke(IsLoopbackTestEnabled);
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    public void SetLocalMicMuted(bool muted)
    {
        if (_settings is null)
        {
            return;
        }

        _settings.LocalMicMuted = muted;
        _settings.Save();
        if (muted)
        {
            ClearLocalSpeaking(GetNowSeconds());
        }

        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    public void SetPushToTalkMode(bool usePushToTalk)
    {
        if (_settings is null)
        {
            return;
        }

        _settings.VoiceUsePushToTalk = usePushToTalk;
        _settings.Save();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    public void SetVadThreshold(float threshold01)
    {
        if (_settings is null)
        {
            return;
        }

        _settings.VoiceVadThreshold = Mathf.Clamp(threshold01, 0.02f, 0.65f);
        _settings.Save();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    public float GetPeerVolumeScale(long peerId) =>
        _peers.TryGetValue(peerId, out var state) ? state.VolumeScale : 1.0f;

    public bool IsPeerIndividuallyMuted(long peerId) =>
        _peers.TryGetValue(peerId, out var state) && state.IsMuted;

    public void SetPeerVolumeScale(long peerId, float scale0To150)
    {
        var state = GetOrCreatePeerState(peerId);
        state.VolumeScale = Mathf.Clamp(scale0To150, 0f, 1.5f);
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    public void SetPeerIndividuallyMuted(long peerId, bool muted)
    {
        var state = GetOrCreatePeerState(peerId);
        state.IsMuted = muted;
        if (muted)
        {
            state.Playback?.ClearBuffer();
        }

        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    /// <summary>
    /// 현재 로컬 플레이어가 사용 중인 음성 송신 채널(DisplayRole 기반 판정 — TrueRole 은닉 불변 조건 준수).
    /// </summary>
    public VoiceChannelKind GetLocalOutgoingChannel()
    {
        if (_securityBridge is null)
        {
            return VoiceChannelKind.Muted;
        }

        var phase = _securityBridge.CurrentPhaseSnapshot.Phase;
        if (phase is GamePhase.Lobby or GamePhase.RoleAssign or GamePhase.Result)
        {
            return VoiceChannelKind.Public;
        }

        var localPeerId = _securityBridge.LocalPeerId;
        var localAlive = _securityBridge.PublicPlayers.TryGetValue(localPeerId, out var info) && info.IsAlive;
        var displayRole = _securityBridge.LocalRoleAssignment?.DisplayRole ?? RoleId.Citizen;
        var allowNightPredator = _securityBridge.CurrentVoiceSettings.AllowNightPredatorVoice;

        return VoiceRoutingPolicy.GetOutgoingChannel(
            phase.ToCommunicationPhase(),
            localAlive,
            displayRole,
            allowNightPredator);
    }

    public int GetReceivedFrameCountFrom(long senderPeerId) =>
        _receivedFramesBySender.TryGetValue(senderPeerId, out var count) ? count : 0;

    public VoiceChannelKind? GetLastReceivedChannelFrom(long senderPeerId) =>
        _lastReceivedChannelBySender.TryGetValue(senderPeerId, out var ch) ? ch : null;

    public void ResetDiagnosticCounters()
    {
        TotalReceivedVoiceFrames = 0;
        TotalSentVoiceFrames = 0;
        TotalDecodedSamples = 0;
        _receivedFramesBySender.Clear();
        _lastReceivedChannelBySender.Clear();
    }

    /// <summary>
    /// E2E 자동 검증(--autoplay) 전용: 합성 16kHz 사인파 PCM을 IMA-ADPCM으로 압축해
    /// 실제 Host 릴레이(RequestSendVoiceFrame -> ServerReceiveVoiceFrame -> VoiceRoutingPolicy -> RpcId)로 전송한다.
    /// </summary>
    public void InjectSyntheticVoiceFrameForAutoPlay(float toneHz = 440f)
    {
        if (_securityBridge is null || !_securityBridge.HasActiveMultiplayerPeer)
        {
            return;
        }

        var pcm = new short[PacketSampleCount];
        for (var i = 0; i < pcm.Length; i++)
        {
            var t = (i + _outgoingSequence * PacketSampleCount) / (float)ImaAdpcmCodec.TargetSampleRateHz;
            pcm[i] = (short)MathF.Round(MathF.Sin(MathF.Tau * toneHz * t) * 14000f);
        }

        var encoded = ImaAdpcmCodec.Encode(pcm);
        _outgoingSequence++;
        TotalSentVoiceFrames++;
        _securityBridge.RequestSendVoiceFrame(_outgoingSequence, encoded);

        // 로컬 발화 링은 로컬이 실제 송신 가능한 채널이고 Hot-Mic 차단이 아닐 때만 활성화
        var now = GetNowSeconds();
        var channel = GetLocalOutgoingChannel();
        if (channel != VoiceChannelKind.Muted && !_securityBridge.IsInHotMicCutoff)
        {
            LocalInputLevel01 = 0.72f;
            MarkLocalSpeaking(now, channel);
        }
    }

    #endregion

    #region Local Microphone Capture

    private void SetupLocalMicrophoneCaptureSafely()
    {
        // --autoplay 다중 인스턴스 실행 시에는 하드웨어 마이크 장치를 점유하지 않는다.
        if (_isAutoPlayMode)
        {
            IsMicrophoneAvailable = false;
            return;
        }

        try
        {
            var devices = AudioServer.GetInputDeviceList();
            if (devices is null || devices.Length == 0)
            {
                IsMicrophoneAvailable = false;
                return;
            }

            if (_settings is not null && !string.IsNullOrWhiteSpace(_settings.VoiceInputDevice))
            {
                foreach (var dev in devices)
                {
                    if (string.Equals(dev, _settings.VoiceInputDevice, StringComparison.Ordinal))
                    {
                        AudioServer.InputDevice = dev;
                        break;
                    }
                }
            }

            EnsureCaptureBus();
            var busIdx = AudioServer.GetBusIndex(CaptureBusName);
            if (busIdx < 0)
            {
                IsMicrophoneAvailable = false;
                return;
            }

            _captureEffect = EnsureCaptureEffectOnBus(busIdx);
            if (_captureEffect is null)
            {
                IsMicrophoneAvailable = false;
                return;
            }

            _micPlayer = new AudioStreamPlayer
            {
                Name = "LocalMicCapturePlayer",
                Bus = CaptureBusName,
                Stream = new AudioStreamMicrophone()
            };
            AddChild(_micPlayer);
            _micPlayer.Play();
            IsMicrophoneAvailable = true;
        }
        catch (Exception ex)
        {
            IsMicrophoneAvailable = false;
            GD.Print($"[VoiceChat] Microphone unavailable; capture safely disabled: {ex.Message}");
        }
    }

    private static void EnsureCaptureBus()
    {
        var idx = AudioServer.GetBusIndex(CaptureBusName);
        if (idx < 0)
        {
            idx = AudioServer.BusCount;
            AudioServer.AddBus(idx);
            AudioServer.SetBusName(idx, CaptureBusName);
            AudioServer.SetBusSend(idx, AudioManagerNode.MasterBusName);
        }

        // 내 목소리가 로컬 스피커로 되돌아 나오는 하울링을 원천 방지하기 위해 캡처 버스는 항상 뮤트
        AudioServer.SetBusMute(idx, true);
    }

    private static AudioEffectCapture? EnsureCaptureEffectOnBus(int busIdx)
    {
        var count = AudioServer.GetBusEffectCount(busIdx);
        for (var i = 0; i < count; i++)
        {
            if (AudioServer.GetBusEffect(busIdx, i) is AudioEffectCapture existing)
            {
                return existing;
            }
        }

        var effect = new AudioEffectCapture { BufferLength = 0.25f };
        AudioServer.AddBusEffect(busIdx, effect);
        return effect;
    }

    private void ProcessLocalCapture(double now, float delta)
    {
        if (_captureEffect is null || !IsMicrophoneAvailable)
        {
            if (!_isAutoPlayMode)
            {
                LocalInputLevel01 = Mathf.MoveToward(LocalInputLevel01, 0f, delta * 3.5f);
                OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, false);
            }
            else
            {
                if (now > _localSpeakingUntilSec)
                {
                    LocalInputLevel01 = Mathf.MoveToward(LocalInputLevel01, 0f, delta * 3.5f);
                }

                OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, _localWasSpeaking);
            }

            return;
        }

        var available = _captureEffect.GetFramesAvailable();
        if (available <= 0)
        {
            LocalInputLevel01 = Mathf.MoveToward(LocalInputLevel01, 0f, delta * 3.0f);
            OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, _localWasSpeaking);
            return;
        }

        var stereo = _captureEffect.GetBuffer(available);
        if (stereo.Length == 0)
        {
            return;
        }

        // RMS 레벨 측정 (설정 모달 테스트 게이지 및 VAD 공용)
        double sumSq = 0.0;
        for (var i = 0; i < stereo.Length; i++)
        {
            var mono = (stereo[i].X + stereo[i].Y) * 0.5f;
            sumSq += mono * mono;
        }

        var rms = MathF.Sqrt((float)(sumSq / stereo.Length));
        var scaledLevel = Mathf.Clamp(rms * 4.5f, 0f, 1f);
        LocalInputLevel01 = Mathf.Lerp(LocalInputLevel01, scaledLevel, 0.45f);

        var micMuted = _settings?.LocalMicMuted ?? false;
        var loopbackActive = IsLoopbackTestEnabled && !micMuted;

        var outgoingChannel = GetLocalOutgoingChannel();
        var hotMicBlocked = _securityBridge!.IsInHotMicCutoff;
        var canTransmitByRule =
            !loopbackActive &&
            _securityBridge.HasActiveMultiplayerPeer &&
            !micMuted &&
            !hotMicBlocked &&
            outgoingChannel != VoiceChannelKind.Muted;

        var wantsNetworkTransmit = false;
        if (canTransmitByRule)
        {
            var usePtt = _settings?.VoiceUsePushToTalk ?? true;
            if (usePtt)
            {
                var typingInTextField = GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;
                wantsNetworkTransmit = !typingInTextField && Input.IsKeyPressed(Key.V);
            }
            else
            {
                var vadThreshold = _settings?.VoiceVadThreshold ?? 0.14f;
                if (LocalInputLevel01 >= vadThreshold)
                {
                    _lastVadAboveThresholdTimeSec = now;
                }

                wantsNetworkTransmit = (now - _lastVadAboveThresholdTimeSec) <= VadHangoverSeconds;
            }
        }

        IsLocalTransmitting = wantsNetworkTransmit;
        if (!wantsNetworkTransmit && !loopbackActive)
        {
            ResetCaptureResamplerState();
            OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, false);
            return;
        }

        // 16kHz 모노 안티앨리어싱 다운샘플링 + 부드러운 소프트 노이즈 게이트 (경계 샘플 보존으로 위상 드롭/클릭 방지)
        var inputRate = MathF.Max(8000f, AudioServer.GetMixRate());
        var ratio = inputRate / ImaAdpcmCodec.TargetSampleRateHz;
        var targetGate = Mathf.SmoothStep(0.012f, 0.045f, LocalInputLevel01);
        _smoothedGateGain = Mathf.Lerp(_smoothedGateGain, targetGate, 0.35f);
        var gateGain = _smoothedGateGain;

        DownsampleStereoChunkTo16kMono(stereo, ratio, gateGain);

        while (_capturePcmQueue.Count >= PacketSampleCount)
        {
            var frame = new short[PacketSampleCount];
            _capturePcmQueue.CopyTo(0, frame, 0, PacketSampleCount);
            _capturePcmQueue.RemoveRange(0, PacketSampleCount);

            var encoded = ImaAdpcmCodec.Encode(frame);
            if (loopbackActive)
            {
                // 설정 모달 '내 목소리 테스트': 네트워크 송신 없이 코덱 인코딩→디코딩→Voice 버스 로컬 재생만 수행
                if (ImaAdpcmCodec.TryDecode(encoded, out var decoded) && decoded.Length > 0)
                {
                    EnsureLoopbackPlayback();
                    if (_loopbackPlayback is not null)
                    {
                        PushDecodedPcmToPlayback(
                            _loopbackPlayback,
                            ref _loopbackCapacityFrames,
                            ref _loopbackNeedsFadeIn,
                            decoded,
                            volumeScale: 1.0f);
                        TotalLoopbackFrames++;
                    }
                }
            }
            else
            {
                _outgoingSequence++;
                TotalSentVoiceFrames++;
                _securityBridge.RequestSendVoiceFrame(_outgoingSequence, encoded);
                MarkLocalSpeaking(now, outgoingChannel);
            }
        }

        OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, wantsNetworkTransmit);
    }

    private void DownsampleStereoChunkTo16kMono(Vector2[] stereo, float ratio, float gateGain)
    {
        var len = stereo.Length;
        if (len == 0)
        {
            return;
        }

        var halfWindow = Math.Max(0, (int)MathF.Floor(ratio * 0.5f));
        var pos = _resampleCarryPos;

        while (pos < len - 1)
        {
            float sample;
            if (pos < 0f)
            {
                // 직전 청크의 마지막 샘플과 현재 청크의 첫 샘플 사이 선형 보간 (경계 위상 드롭 0)
                var frac = pos + 1f;
                var m1 = (stereo[0].X + stereo[0].Y) * 0.5f;
                sample = _prevCaptureMono + (m1 - _prevCaptureMono) * frac;
            }
            else if (halfWindow >= 1)
            {
                // 44.1/48kHz -> 16kHz 데시메이션 전 경량 박스카 안티앨리어싱 평균 + 선형 보간
                var center = (int)pos;
                var from = Math.Max(0, center - halfWindow);
                var to = Math.Min(len - 1, center + halfWindow);
                var sum = 0f;
                var count = 0;
                for (var k = from; k <= to; k++)
                {
                    sum += (stereo[k].X + stereo[k].Y) * 0.5f;
                    count++;
                }

                sample = count > 0 ? sum / count : 0f;
            }
            else
            {
                var idx0 = (int)pos;
                var frac = pos - idx0;
                var m0 = (stereo[idx0].X + stereo[idx0].Y) * 0.5f;
                var m1 = (stereo[idx0 + 1].X + stereo[idx0 + 1].Y) * 0.5f;
                sample = m0 + (m1 - m0) * frac;
            }

            var gated = sample * gateGain;
            var pcm16 = (short)Math.Clamp((int)MathF.Round(gated * 32767f), short.MinValue, short.MaxValue);
            _capturePcmQueue.Add(pcm16);
            pos += ratio;
        }

        _prevCaptureMono = (stereo[len - 1].X + stereo[len - 1].Y) * 0.5f;
        // pos가 [len - 1, len)에 남았으면 음수 오프셋으로 이월해 다음 청크 첫 구간에서 정확히 보간
        _resampleCarryPos = pos - len;
    }

    private void ResetCaptureResamplerState()
    {
        _capturePcmQueue.Clear();
        _resampleCarryPos = 0f;
        _prevCaptureMono = 0f;
        _smoothedGateGain = 0f;
    }

    private void EnsureLoopbackPlayback()
    {
        if (_loopbackPlayer is null)
        {
            var generator = new AudioStreamGenerator
            {
                MixRate = ImaAdpcmCodec.TargetSampleRateHz,
                BufferLength = GeneratorBufferSeconds
            };
            var player = new AudioStreamPlayer
            {
                Name = "VoiceLoopbackSelfTestPlayer",
                Bus = AudioManagerNode.VoiceBusName,
                Stream = generator
            };
            AddChild(player);
            player.Play();

            _loopbackPlayer = player;
            _loopbackPlayback = player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            _loopbackCapacityFrames = _loopbackPlayback is not null
                ? Math.Max(DefaultGeneratorCapacityFrames, _loopbackPlayback.GetFramesAvailable())
                : DefaultGeneratorCapacityFrames;
            _loopbackNeedsFadeIn = true;
        }
        else if (!_loopbackPlayer.Playing)
        {
            _loopbackPlayer.Play();
            _loopbackPlayback = _loopbackPlayer.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            _loopbackNeedsFadeIn = true;
        }
    }

    private void StopLoopbackPlayback()
    {
        _loopbackPlayback?.ClearBuffer();
        if (_loopbackPlayer is not null && _loopbackPlayer.Playing)
        {
            _loopbackPlayer.Stop();
        }

        _loopbackNeedsFadeIn = true;
    }

    #endregion

    #region Remote Playback & Speaking State

    private void HandleVoiceFrameReceived(VoiceFramePacket packet)
    {
        if (!ImaAdpcmCodec.TryDecode(packet.AdpcmPayload, out var pcmSamples) || pcmSamples.Length == 0)
        {
            return;
        }

        TotalReceivedVoiceFrames++;
        TotalDecodedSamples += pcmSamples.Length;
        _receivedFramesBySender[packet.SenderPeerId] = GetReceivedFrameCountFrom(packet.SenderPeerId) + 1;
        _lastReceivedChannelBySender[packet.SenderPeerId] = packet.Channel;

        var state = GetOrCreatePeerState(packet.SenderPeerId);
        // 오래된 순서 역전 UDP 패킷 폐기 (시퀀스 래핑 허용)
        if (state.HasSequence && packet.SequenceNumber < state.LastSequenceNumber &&
            (state.LastSequenceNumber - packet.SequenceNumber) < 1000)
        {
            return;
        }

        state.HasSequence = true;
        state.LastSequenceNumber = packet.SequenceNumber;
        state.LastVoiceFrameTimeSec = GetNowSeconds();

        var channelChanged = state.ActiveChannel != packet.Channel;
        state.ActiveChannel = packet.Channel;

        if (!state.IsSpeaking || channelChanged)
        {
            state.IsSpeaking = true;
            OnPeerSpeakingChanged?.Invoke(packet.SenderPeerId, true, packet.Channel);
        }

        // 개별 음소거 또는 --autoplay 실행 중에는 오디오 장치 버퍼 푸시를 생략(디코딩·발화 UI 검증은 유지)
        if (state.IsMuted || state.VolumeScale <= 0.001f || _isAutoPlayMode)
        {
            return;
        }

        EnsurePeerGeneratorPlayback(state);
        if (state.Playback is null)
        {
            return;
        }

        var capacity = state.CapacityFrames;
        var needsFadeIn = state.NeedsFadeIn;
        PushDecodedPcmToPlayback(state.Playback, ref capacity, ref needsFadeIn, pcmSamples, state.VolumeScale);
        state.CapacityFrames = capacity;
        state.NeedsFadeIn = needsFadeIn;
    }

    private static void PushDecodedPcmToPlayback(
        AudioStreamGeneratorPlayback playback,
        ref int capacityFrames,
        ref bool needsFadeIn,
        short[] pcmSamples,
        float volumeScale)
    {
        var avail = playback.GetFramesAvailable();
        if (avail > capacityFrames)
        {
            capacityFrames = avail;
        }

        var queued = Math.Max(0, capacityFrames - avail);

        // 버퍼 지연 누적 상한(~140ms) 초과 또는 1프레임 공간 부족 시 오래된 잔여 버퍼를 비워 실시간성 유지
        if (queued > MaxJitterBufferQueuedFrames || avail < pcmSamples.Length)
        {
            playback.ClearBuffer();
            avail = playback.GetFramesAvailable();
            if (avail > capacityFrames)
            {
                capacityFrames = avail;
            }

            queued = 0;
            needsFadeIn = true;
        }

        if (avail < pcmSamples.Length)
        {
            return;
        }

        // 언더런 직후/새 발화 시작 시 20ms 무음 지터 쿠션을 선삽입해 다음 UDP 패킷 지터로 인한 딱딱 끊김 방지
        if (queued <= 64 && avail >= pcmSamples.Length + JitterPreRollFrames)
        {
            var preRoll = new Vector2[JitterPreRollFrames];
            playback.PushBuffer(preRoll);
            needsFadeIn = true;
        }

        var stereoOut = new Vector2[pcmSamples.Length];
        var gain = volumeScale / 32768f;
        var fadeLen = needsFadeIn ? Math.Min(FadeInSamples, pcmSamples.Length) : 0;
        for (var i = 0; i < pcmSamples.Length; i++)
        {
            var fade = i < fadeLen ? (i + 1) / (float)fadeLen : 1.0f;
            var s = Mathf.Clamp(pcmSamples[i] * gain * fade, -1f, 1f);
            stereoOut[i] = new Vector2(s, s);
        }

        playback.PushBuffer(stereoOut);
        needsFadeIn = false;
    }

    private void EnsurePeerGeneratorPlayback(PeerPlaybackState state)
    {
        if (state.Player is null)
        {
            var generator = new AudioStreamGenerator
            {
                MixRate = ImaAdpcmCodec.TargetSampleRateHz,
                BufferLength = GeneratorBufferSeconds
            };
            var player = new AudioStreamPlayer
            {
                Name = $"VoicePeer_{state.PeerId}",
                Bus = AudioManagerNode.VoiceBusName,
                Stream = generator
            };
            AddChild(player);
            player.Play();

            state.Player = player;
            state.Playback = player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            state.CapacityFrames = state.Playback is not null
                ? Math.Max(DefaultGeneratorCapacityFrames, state.Playback.GetFramesAvailable())
                : DefaultGeneratorCapacityFrames;
            state.NeedsFadeIn = true;
        }
        else if (!state.Player.Playing)
        {
            state.Player.Play();
            state.Playback = state.Player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
            state.NeedsFadeIn = true;
        }
    }

    private PeerPlaybackState GetOrCreatePeerState(long peerId)
    {
        if (!_peers.TryGetValue(peerId, out var state))
        {
            state = new PeerPlaybackState { PeerId = peerId };
            _peers[peerId] = state;
        }

        return state;
    }

    private void MarkLocalSpeaking(double now, VoiceChannelKind channel)
    {
        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        if (localPeerId <= 0)
        {
            return;
        }

        _localSpeakingUntilSec = now + SpeakingHoldSeconds;
        var changed = !_localWasSpeaking || _localSpeakingChannel != channel;
        _localWasSpeaking = true;
        _localSpeakingChannel = channel;
        if (changed)
        {
            OnPeerSpeakingChanged?.Invoke(localPeerId, true, channel);
        }
    }

    private void ClearLocalSpeaking(double now)
    {
        _localSpeakingUntilSec = now - 1.0;
        if (_localWasSpeaking)
        {
            _localWasSpeaking = false;
            _localSpeakingChannel = VoiceChannelKind.Muted;
            var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
            if (localPeerId > 0)
            {
                OnPeerSpeakingChanged?.Invoke(localPeerId, false, VoiceChannelKind.Muted);
            }
        }
    }

    private void UpdateSpeakingExpirations(double now)
    {
        if (_localWasSpeaking && now > _localSpeakingUntilSec)
        {
            ClearLocalSpeaking(now);
        }

        foreach (var state in _peers.Values)
        {
            if (state.IsSpeaking && (now - state.LastVoiceFrameTimeSec) > SpeakingHoldSeconds)
            {
                state.IsSpeaking = false;
                state.ActiveChannel = VoiceChannelKind.Muted;
                OnPeerSpeakingChanged?.Invoke(state.PeerId, false, VoiceChannelKind.Muted);
            }
        }
    }

    private void ClearAllSpeakingVisuals()
    {
        ClearLocalSpeaking(GetNowSeconds());
        foreach (var state in _peers.Values)
        {
            if (state.IsSpeaking)
            {
                state.IsSpeaking = false;
                state.ActiveChannel = VoiceChannelKind.Muted;
                OnPeerSpeakingChanged?.Invoke(state.PeerId, false, VoiceChannelKind.Muted);
            }

            state.Playback?.ClearBuffer();
        }
    }

    private void StopAllPeerPlayback()
    {
        foreach (var state in _peers.Values)
        {
            state.Player?.Stop();
            state.Player?.QueueFree();
            state.Player = null;
            state.Playback = null;
        }

        _peers.Clear();
    }

    #endregion

    #region Event Handlers

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        // 경기가 시작되거나 페이즈가 전환되면 실전 하울링 사고 방지를 위해 코덱 루프백 테스트를 자동 OFF
        if (IsLoopbackTestEnabled)
        {
            SetLoopbackTestEnabled(false);
        }

        ResetCaptureResamplerState();
        ClearAllSpeakingVisuals();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void HandleMatchReset()
    {
        if (IsLoopbackTestEnabled)
        {
            SetLoopbackTestEnabled(false);
        }

        ResetCaptureResamplerState();
        ClearAllSpeakingVisuals();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void HandlePlayersUpdated(IReadOnlyList<LobbyPlayerInfo> players)
    {
        var activeIds = new HashSet<long>();
        foreach (var p in players)
        {
            activeIds.Add(p.PeerId);
        }

        var toRemove = new List<long>();
        foreach (var peerId in _peers.Keys)
        {
            if (!activeIds.Contains(peerId))
            {
                toRemove.Add(peerId);
            }
        }

        foreach (var peerId in toRemove)
        {
            var state = _peers[peerId];
            if (state.IsSpeaking)
            {
                OnPeerSpeakingChanged?.Invoke(peerId, false, VoiceChannelKind.Muted);
            }

            state.Player?.Stop();
            state.Player?.QueueFree();
            _peers.Remove(peerId);
        }

        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void HandleSessionDisconnected()
    {
        if (IsLoopbackTestEnabled)
        {
            SetLoopbackTestEnabled(false);
        }

        ResetCaptureResamplerState();
        ClearAllSpeakingVisuals();
        StopAllPeerPlayback();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void HandleVoiceSettingsUpdated(VoiceRoomSettings settings)
    {
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnVoiceFrameReceived -= HandleVoiceFrameReceived;
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnMatchReset -= HandleMatchReset;
            _securityBridge.OnPlayersUpdated -= HandlePlayersUpdated;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
            _securityBridge.OnVoiceSettingsUpdated -= HandleVoiceSettingsUpdated;
        }
    }

    private static double GetNowSeconds() => Time.GetTicksMsec() / 1000.0;

    #endregion
}
