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
    private const double SpeakingHoldSeconds = 0.42;
    private const double VadHangoverSeconds = 0.28;

    private sealed class PeerPlaybackState
    {
        public long PeerId { get; init; }
        public AudioStreamPlayer? Player { get; set; }
        public AudioStreamGeneratorPlayback? Playback { get; set; }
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
    private uint _outgoingSequence;
    private double _lastVadAboveThresholdTimeSec = -100.0;
    private double _localSpeakingUntilSec = -100.0;
    private bool _localWasSpeaking;
    private VoiceChannelKind _localSpeakingChannel = VoiceChannelKind.Muted;

    // 피어별 재생 & 발화 상태
    private readonly Dictionary<long, PeerPlaybackState> _peers = new();

    // 진단 및 E2E 보안 검증용 카운터
    private readonly Dictionary<long, int> _receivedFramesBySender = new();
    private readonly Dictionary<long, VoiceChannelKind> _lastReceivedChannelBySender = new();

    public bool IsMicrophoneAvailable { get; private set; }
    public float LocalInputLevel01 { get; private set; }
    public bool IsLocalTransmitting { get; private set; }
    public int TotalReceivedVoiceFrames { get; private set; }
    public int TotalSentVoiceFrames { get; private set; }
    public int TotalDecodedSamples { get; private set; }

    public event Action<long, bool, VoiceChannelKind>? OnPeerSpeakingChanged;
    public event Action<float, bool>? OnLocalMicStateUpdated;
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
        Unsubscribe();
        StopAllPeerPlayback();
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
        if (_settings is not null)
        {
            _settings.VoiceInputDevice = string.IsNullOrWhiteSpace(deviceName) ? "Default" : deviceName;
            _settings.Save();
        }

        if (_isAutoPlayMode)
        {
            OnVoiceConfigOrMuteChanged?.Invoke();
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                AudioServer.InputDevice = deviceName;
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[VoiceChat] InputDevice switch skipped ({deviceName}): {ex.Message}");
        }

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
        var outgoingChannel = GetLocalOutgoingChannel();
        var hotMicBlocked = _securityBridge!.IsInHotMicCutoff;
        var canTransmitByRule =
            _securityBridge.HasActiveMultiplayerPeer &&
            !micMuted &&
            !hotMicBlocked &&
            outgoingChannel != VoiceChannelKind.Muted;

        var wantsTransmit = false;
        if (canTransmitByRule)
        {
            var usePtt = _settings?.VoiceUsePushToTalk ?? true;
            if (usePtt)
            {
                var typingInTextField = GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;
                wantsTransmit = !typingInTextField && Input.IsKeyPressed(Key.V);
            }
            else
            {
                var vadThreshold = _settings?.VoiceVadThreshold ?? 0.14f;
                if (LocalInputLevel01 >= vadThreshold)
                {
                    _lastVadAboveThresholdTimeSec = now;
                }

                wantsTransmit = (now - _lastVadAboveThresholdTimeSec) <= VadHangoverSeconds;
            }
        }

        IsLocalTransmitting = wantsTransmit;
        if (!wantsTransmit)
        {
            _capturePcmQueue.Clear();
            OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, false);
            return;
        }

        // 소프트 노이즈 게이트 + 16kHz 모노 다운샘플링
        var inputRate = MathF.Max(8000f, AudioServer.GetMixRate());
        var ratio = inputRate / ImaAdpcmCodec.TargetSampleRateHz;
        var gateGain = LocalInputLevel01 < 0.025f ? 0.0f : 1.0f;

        var pos = _resampleCarryPos;
        while (pos < stereo.Length - 1)
        {
            var idx0 = (int)pos;
            var frac = pos - idx0;
            var m0 = (stereo[idx0].X + stereo[idx0].Y) * 0.5f;
            var m1 = (stereo[idx0 + 1].X + stereo[idx0 + 1].Y) * 0.5f;
            var sample = (m0 + (m1 - m0) * frac) * gateGain;
            var pcm16 = (short)Math.Clamp((int)MathF.Round(sample * 32767f), short.MinValue, short.MaxValue);
            _capturePcmQueue.Add(pcm16);
            pos += ratio;
        }

        _resampleCarryPos = MathF.Max(0f, pos - stereo.Length);

        while (_capturePcmQueue.Count >= PacketSampleCount)
        {
            var frame = new short[PacketSampleCount];
            _capturePcmQueue.CopyTo(0, frame, 0, PacketSampleCount);
            _capturePcmQueue.RemoveRange(0, PacketSampleCount);

            var encoded = ImaAdpcmCodec.Encode(frame);
            _outgoingSequence++;
            TotalSentVoiceFrames++;
            _securityBridge.RequestSendVoiceFrame(_outgoingSequence, encoded);
            MarkLocalSpeaking(now, outgoingChannel);
        }

        OnLocalMicStateUpdated?.Invoke(LocalInputLevel01, true);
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

        var avail = state.Playback.GetFramesAvailable();
        var pushCount = Math.Min(avail, pcmSamples.Length);
        if (pushCount <= 0)
        {
            return;
        }

        var stereoOut = new Vector2[pushCount];
        var gain = state.VolumeScale / 32768f;
        for (var i = 0; i < pushCount; i++)
        {
            var s = Mathf.Clamp(pcmSamples[i] * gain, -1f, 1f);
            stereoOut[i] = new Vector2(s, s);
        }

        state.Playback.PushBuffer(stereoOut);
    }

    private void EnsurePeerGeneratorPlayback(PeerPlaybackState state)
    {
        if (state.Player is null)
        {
            var generator = new AudioStreamGenerator
            {
                MixRate = ImaAdpcmCodec.TargetSampleRateHz,
                BufferLength = 0.25f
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
        }
        else if (!state.Player.Playing)
        {
            state.Player.Play();
            state.Playback = state.Player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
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
        _capturePcmQueue.Clear();
        ClearAllSpeakingVisuals();
        OnVoiceConfigOrMuteChanged?.Invoke();
    }

    private void HandleMatchReset()
    {
        _capturePcmQueue.Clear();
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
        _capturePcmQueue.Clear();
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
