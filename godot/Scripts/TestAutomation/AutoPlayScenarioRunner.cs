using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Game.UI;
using Godot;

namespace Game.TestAutomation;

/// <summary>
/// CLI 사용자 인자(--autoplay)가 전달된 경우에만 활성화되는 E2E 멀티플레이 자동 검증 러너.
/// 일반 F5 플레이 실행에는 일절 관여하지 않으며, 실제 네트워크/상태 머신/테마/채팅/스킨 공개 API 흐름을 그대로 구동한다.
/// </summary>
public partial class AutoPlayScenarioRunner : Node
{
    private const string AutoPlayFlag = "--autoplay";

    private sealed class ScenarioConfig
    {
        public string Role { get; init; } = "client";
        public int Slot { get; init; }
        public int Port { get; init; } = 17700;
        public string Scenario { get; init; } = "S1_LobbyAndTheme";
        public int RequestedSeed { get; init; } = 1001;
        public int EffectiveSeed { get; init; } = 1001;
        public int ExpectedPlayers { get; init; } = 5;
        public string LogDir { get; init; } = string.Empty;
        public string ScreenshotDir { get; init; } = string.Empty;
        public bool IsHost => string.Equals(Role, "host", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class PeerVerificationReport
    {
        public string Scenario { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public int Slot { get; set; }
        public long PeerId { get; set; }
        public int EffectiveSeed { get; set; }
        public int ExpectedPlayers { get; set; }
        public bool Passed { get; set; }
        public List<string> Assertions { get; set; } = new();
        public List<string> Failures { get; set; } = new();
        public List<string> SecrecyViolations { get; set; } = new();
        public List<string> ObservedPhases { get; set; } = new();
        public List<string> ObservedThemes { get; set; } = new();
        public List<int> ObservedDistinctSkins { get; set; } = new();
        public List<string> AssignedDisplayRoles { get; set; } = new();
        public List<ChatRecord> ReceivedChats { get; set; } = new();
        public List<PingRecord> ReceivedPings { get; set; } = new();
        public List<PrivateNightRecord> PrivateNightResults { get; set; } = new();
        public List<PublicNightRecord> PublicNightReports { get; set; } = new();
        public List<PublicDayVoteRecord> PublicDayVoteReports { get; set; } = new();
        public GameResultRecord? FinalGameResult { get; set; }
        public string? FatalError { get; set; }
    }

    private sealed record ChatRecord(string Channel, long SenderPeerId, string SenderName, string Message);

    private sealed record PingRecord(long SenderPeerId, string PingType, long? TargetPlayerId, bool IsFromSpectator);

    private sealed record PrivateNightRecord(
        int Round,
        string DisplayRole,
        long? TargetPlayerId,
        string Outcome,
        string? InvestigatedFaction,
        long? TrackedVisitedPlayerId,
        bool SavedFromAttack);

    private sealed record PublicNightRecord(int Round, long[] DeadPlayerIds);

    private sealed record PublicDayVoteRecord(
        int Round,
        long? EliminatedPlayerId,
        bool IsTie,
        bool IsSkipped,
        long[] TiedPlayerIds,
        int SkipVoteCount);

    private sealed record RevealedRoleRecord(long PlayerId, string TrueRole, string DisplayRole, bool IsAlive);

    private sealed record GameResultRecord(
        string Outcome,
        string? WinningFaction,
        int AliveCitizenCount,
        int AlivePredatorCount,
        List<RevealedRoleRecord> RevealedRoles);

    private SessionSecurityBridge? _securityBridge;
    private GameStateMachine? _stateMachine;
    private ThemeManager? _themeManager;
    private LobbyPanelView? _lobbyPanelView;
    private TableHudView? _tableHudView;
    private NightLogView? _nightLogView;
    private SettingsModalView? _settingsModalView;
    private AudioManagerNode? _audioManager;
    private VoiceChatManagerNode? _voiceManager;
    private ScenarioConfig _config = new();

    private readonly List<string> _observedPhases = new();
    private readonly List<string> _observedThemes = new();
    private readonly List<int> _observedRoleSetupTotals = new();
    private readonly List<MatchTimerPreset> _observedTimerPresets = new();
    private readonly List<bool> _observedNightPredatorVoiceStates = new();
    private readonly HashSet<int> _observedSkinIds = new();
    private readonly List<ClientRoleAssignment> _assignedRolesHistory = new();
    private readonly List<ChatMessagePacket> _receivedChats = new();
    private readonly List<QuickPingPacket> _receivedPings = new();
    private readonly List<(GamePhase Phase, int Round, VoiceFramePacket Packet)> _receivedVoiceFrames = new();
    private readonly HashSet<(GamePhase Phase, long PeerId, VoiceChannelKind Channel)> _observedSpeakingRings = new();
    private readonly List<(int Round, PrivateNightResult Result)> _privateNightResults = new();
    private readonly List<(int Round, PublicNightReport Report)> _publicNightReports = new();
    private readonly List<(int Round, PublicDayVoteReport Report)> _publicDayVoteReports = new();
    private readonly List<GameResultReport> _gameResults = new();
    private readonly List<string> _secrecyViolations = new();

    private readonly HashSet<string> _handledPhaseKeys = new();
    private IReadOnlyList<PlayerRoleState> _expectedSeedPlan = Array.Empty<PlayerRoleState>();

    private bool _sessionConnected;
    private bool _readyFlagWritten;
    private bool _matchStartedOnce;
    private bool _sawResultPhase;
    private bool _s6ReturnScheduled;
    private bool _returnedToLobbyAfterResult;
    private bool _lobbyResetVerified;
    private bool _lobbyLogResetVerified;
    private bool _match2Started;
    private bool _match2LogResetVerified;
    private bool _match2FeedDefaultCollapsedVerified;
    private bool _initialStandardTimerVerified;
    private bool _initialNightPredatorVoiceOnVerified;
    private bool _s1PreConnectSteamTabVerified;
    private bool _s1PostConnectHeaderSplitVerified;
    private bool _settingsModalCycleVerified;
    private bool _audioBusesVerified;
    private bool _s2NightSfxSecrecyVerified = true;
    private bool _s5RealFiveMinTimerVerified;
    private bool _s5EarlyVoteSkipTriggeredVerified;
    private bool _s5HotMicCutoffToastTriggered;
    private int _s5MaxEarlyVoteSkipCount;
    private bool _finished;
    private int _clientJoinRetries;
    private int _peakLobbyPlayerCount;

    public static bool IsAutoPlayRequested()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (string.Equals(arg, AutoPlayFlag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void Initialize(
        SessionSecurityBridge securityBridge,
        GameStateMachine stateMachine,
        ThemeManager themeManager,
        LobbyPanelView? lobbyPanelView = null,
        TableHudView? tableHudView = null,
        NightLogView? nightLogView = null,
        SettingsModalView? settingsModalView = null,
        AudioManagerNode? audioManager = null,
        VoiceChatManagerNode? voiceManager = null)
    {
        _securityBridge = securityBridge;
        _stateMachine = stateMachine;
        _themeManager = themeManager;
        _lobbyPanelView = lobbyPanelView;
        _tableHudView = tableHudView;
        _nightLogView = nightLogView;
        _settingsModalView = settingsModalView;
        _audioManager = audioManager;
        _voiceManager = voiceManager;

        _config = ParseArgs(OS.GetCmdlineUserArgs());
        _expectedSeedPlan = RolePresetTable.AssignRoles(
            Enumerable.Range(0, _config.ExpectedPlayers).Select(i => (long)i).ToArray(),
            _config.EffectiveSeed);

        if (_themeManager.CurrentTheme is not null)
        {
            _observedThemes.Add(_themeManager.CurrentTheme.ThemeId);
        }

        _audioBusesVerified = AudioManagerNode.HasRequiredAudioBuses() &&
            AudioServer.IsBusMute(AudioServer.GetBusIndex(AudioManagerNode.MasterBusName));
        _observedTimerPresets.Add(_securityBridge.CurrentTimerConfig.DetectPreset());
        _observedNightPredatorVoiceStates.Add(_securityBridge.CurrentVoiceSettings.AllowNightPredatorVoice);
        _initialNightPredatorVoiceOnVerified =
            _securityBridge.CurrentVoiceSettings.AllowNightPredatorVoice &&
            (_lobbyPanelView is null || string.Equals(_lobbyPanelView.NightPredatorVoiceStatusText, "ON", StringComparison.Ordinal));
        _initialStandardTimerVerified =
            _securityBridge.CurrentTimerConfig.DayDiscussionSeconds == MatchTimerConfig.DefaultDayDiscussionSeconds &&
            _securityBridge.CurrentTimerConfig.NightSeconds == MatchTimerConfig.DefaultNightSeconds &&
            (_lobbyPanelView is null ||
             _lobbyPanelView.DisplayedTimerSummaryText.Contains("표준 (낮 5:00 / 밤 2:00)", StringComparison.Ordinal));

        // 자동 시나리오 전용 상태 머신 런타임 타이머/시드 구성
        // - 로비 실전 기본값(CurrentTimerConfig = 표준 5:00/2:00)은 건드리지 않고 런타임 오버라이드만 분리 적용
        // - S5는 낮 토론을 실전 300초(05:00) 그대로 유지해 생존자 과반 조기 투표 전환을 실증한다.
        _stateMachine.RandomSeed = _config.EffectiveSeed;
        var s5DaySeconds = _config.Scenario == "S5_DayVoteTieAndCitizenWin"
            ? MatchTimerConfig.DefaultDayDiscussionSeconds
            : 24.0f;
        _stateMachine.SetAutoPlayRuntimeDurations(
            roleAssignSeconds: 2.65f,
            nightSeconds: 24.0f,
            dayDiscussionSeconds: s5DaySeconds,
            dayVoteSeconds: 24.0f,
            resultSeconds: 24.0f);
        _stateMachine.AutoAdvanceWhenAllSubmitted = true;

        _securityBridge.OnSessionStarted += HandleSessionStarted;
        _securityBridge.OnConnectionFailed += HandleConnectionFailed;
        _securityBridge.OnPlayersUpdated += HandlePlayersUpdated;
        _securityBridge.OnRoleSetupUpdated += HandleRoleSetupUpdated;
        _securityBridge.OnTimerConfigUpdated += HandleTimerConfigUpdated;
        _securityBridge.OnVoiceSettingsUpdated += HandleVoiceSettingsUpdated;
        _securityBridge.OnVoiceFrameReceived += HandleVoiceFrameReceived;
        _securityBridge.OnHotMicCutoffStarted += HandleHotMicCutoffStarted;
        _securityBridge.OnEarlyVoteSkipUpdated += HandleEarlyVoteSkipUpdated;
        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnLocalRoleAssigned += HandleLocalRoleAssigned;
        _securityBridge.OnLocalPrivateNightResultReceived += HandlePrivateNightResult;
        _securityBridge.OnPublicNightReportReceived += HandlePublicNightReport;
        _securityBridge.OnPublicDayVoteReportReceived += HandlePublicDayVoteReport;
        _securityBridge.OnGameResultReceived += HandleGameResult;
        _securityBridge.OnChatMessageReceived += HandleChatMessageReceived;
        _securityBridge.OnQuickPingReceived += HandleQuickPingReceived;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        if (_voiceManager is not null)
        {
            _voiceManager.OnPeerSpeakingChanged += HandlePeerSpeakingChanged;
        }

        GD.Print(
            $"[AutoPlay] Init scenario={_config.Scenario}, role={_config.Role}, slot={_config.Slot}, port={_config.Port}, players={_config.ExpectedPlayers}, seed={_config.EffectiveSeed}");

        _ = RunStartupFlowAsync();
    }

    public override void _ExitTree()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnSessionStarted -= HandleSessionStarted;
            _securityBridge.OnConnectionFailed -= HandleConnectionFailed;
            _securityBridge.OnPlayersUpdated -= HandlePlayersUpdated;
            _securityBridge.OnRoleSetupUpdated -= HandleRoleSetupUpdated;
            _securityBridge.OnTimerConfigUpdated -= HandleTimerConfigUpdated;
            _securityBridge.OnVoiceSettingsUpdated -= HandleVoiceSettingsUpdated;
            _securityBridge.OnVoiceFrameReceived -= HandleVoiceFrameReceived;
            _securityBridge.OnHotMicCutoffStarted -= HandleHotMicCutoffStarted;
            _securityBridge.OnEarlyVoteSkipUpdated -= HandleEarlyVoteSkipUpdated;
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnLocalRoleAssigned -= HandleLocalRoleAssigned;
            _securityBridge.OnLocalPrivateNightResultReceived -= HandlePrivateNightResult;
            _securityBridge.OnPublicNightReportReceived -= HandlePublicNightReport;
            _securityBridge.OnPublicDayVoteReportReceived -= HandlePublicDayVoteReport;
            _securityBridge.OnGameResultReceived -= HandleGameResult;
            _securityBridge.OnChatMessageReceived -= HandleChatMessageReceived;
            _securityBridge.OnQuickPingReceived -= HandleQuickPingReceived;
        }

        if (_voiceManager is not null)
        {
            _voiceManager.OnPeerSpeakingChanged -= HandlePeerSpeakingChanged;
        }

        if (_themeManager is not null)
        {
            _themeManager.OnThemeChanged -= HandleThemeChanged;
        }
    }

    private async Task RunStartupFlowAsync()
    {
        try
        {
            // 초기 UI(로비 셰이더 및 레이아웃) 렌더링이 완료될 때까지 프레임 대기 (검은 스플래시 제거)
            await WaitProcessFramesAsync(3);
            if (!CanContinue())
            {
                return;
            }

            if (_config.Scenario == "S1_LobbyAndTheme")
            {
                // S1은 접속 전 화면에서 🌐 Steam 릴레이 탭 전환·안전 비활성화를 녹화 및 검증한 뒤 ENet 입장한다.
                SignalReadyFlagOnce();
                _ = RunWatchdogAsync(84.0f);

                await WaitForFlagFileAsync("start.flag", 20.0f);
                if (!CanContinue())
                {
                    return;
                }

                await RunS1PreConnectSteamTabShowcaseAsync();
                if (!CanContinue())
                {
                    return;
                }
            }

            if (_config.IsHost)
            {
                var err = _securityBridge!.CreateLocalHost(
                    _config.Port,
                    RolePresetTable.MaxPlayers,
                    "Host_물범",
                    hostSkinId: _config.Slot % SealSkinCatalog.DefaultSkinCount);

                if (err != Error.Ok)
                {
                    SignalReadyFlagOnce();
                    await FailAndQuitAsync($"CreateLocalHost failed on port {_config.Port}: {err}");
                    return;
                }
            }
            else
            {
                await WaitSecondsAsync(0.28f);
                AttemptClientJoin();
            }

            // ENet 연결 완료 및 초기 로비 UI 반영 대기
            var waitConn = 0f;
            while (CanContinue() && !_sessionConnected && waitConn < 6.0f)
            {
                await WaitSecondsAsync(0.08f);
                waitConn += 0.08f;
            }

            if (CanContinue())
            {
                await WaitProcessFramesAsync(3);
                if (_config.Scenario == "S1_LobbyAndTheme")
                {
                    _s1PostConnectHeaderSplitVerified =
                        _lobbyPanelView is not null &&
                        !_lobbyPanelView.IsBackendSwitcherVisible &&
                        _lobbyPanelView.IsConnectedCompactBadgeVisible &&
                        _lobbyPanelView.ConnectedCompactBadgeText.Contains("LAN · IP", StringComparison.Ordinal);
                }
                else
                {
                    SignalReadyFlagOnce();
                    _ = RunWatchdogAsync(84.0f);
                }
            }
        }
        catch (Exception ex)
        {
            SignalReadyFlagOnce();
            await FailAndQuitAsync($"Startup exception: {ex}");
        }
    }

    private async Task RunS1PreConnectSteamTabShowcaseAsync()
    {
        if (_lobbyPanelView is null)
        {
            return;
        }

        await WaitSecondsAsync(0.25f);
        if (!CanContinue())
        {
            return;
        }

        // 모든 슬롯이 접속 전 🌐 Steam 릴레이 탭 전환·안내 문구·버튼 비활성화를 검증하고,
        // 상단 2창 + 하단 좌측 1창(Slot 0, 1, 2)은 1.45초간 화면에 유지해 녹화 QA 프레임으로 남긴다.
        _lobbyPanelView.SelectBackendModeForTest(NetworkBackendKind.SteamRelay);
        await WaitProcessFramesAsync(2);
        if (!CanContinue())
        {
            return;
        }

        _s1PreConnectSteamTabVerified =
            _lobbyPanelView.IsBackendSwitcherVisible &&
            _lobbyPanelView.IsSteamPanelVisible &&
            _lobbyPanelView.AreSteamActionButtonsDisabled &&
            _lobbyPanelView.SteamNoticeText.Contains("GodotSteam", StringComparison.Ordinal);

        if (_config.Slot <= 2)
        {
            await WaitSecondsAsync(1.45f);
            if (!CanContinue())
            {
                return;
            }

            _lobbyPanelView.SelectBackendModeForTest(NetworkBackendKind.ENetDirect);
        }
        else
        {
            await WaitSecondsAsync(0.15f);
            if (!CanContinue())
            {
                return;
            }

            _lobbyPanelView.SelectBackendModeForTest(NetworkBackendKind.ENetDirect);
            await WaitSecondsAsync(1.30f);
        }
    }

    private void AttemptClientJoin()
    {
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var err = _securityBridge.JoinLocalHost("127.0.0.1", _config.Port);
        if (err != Error.Ok)
        {
            _ = RetryJoinAfterDelayAsync($"JoinLocalHost error: {err}");
        }
    }

    private async Task RetryJoinAfterDelayAsync(string reason)
    {
        _clientJoinRetries++;
        if (_clientJoinRetries > 8)
        {
            await FailAndQuitAsync($"Client failed to join after retries ({reason})");
            return;
        }

        await WaitSecondsAsync(0.8f);
        if (CanContinue() && !_sessionConnected)
        {
            AttemptClientJoin();
        }
    }

    private async Task RunWatchdogAsync(float timeoutSeconds)
    {
        await WaitSecondsAsync(timeoutSeconds);
        if (CanContinue())
        {
            await FailAndQuitAsync($"Scenario watchdog timeout ({timeoutSeconds}s) at phase {_stateMachine?.CurrentPhase}");
        }
    }

    private void HandleSessionStarted(long peerId, bool isHost)
    {
        _sessionConnected = true;
        if (!isHost && _securityBridge is not null)
        {
            _securityBridge.RequestSetDisplayName($"P{_config.Slot}_물범");
            _securityBridge.RequestSetSkin(_config.Slot % SealSkinCatalog.DefaultSkinCount);
        }
    }

    private void HandleConnectionFailed()
    {
        if (!_config.IsHost && CanContinue())
        {
            _ = RetryJoinAfterDelayAsync("ConnectionFailed signal");
        }
    }

    private void HandleThemeChanged(ThemeData theme)
    {
        if (_observedThemes.Count == 0 ||
            !string.Equals(_observedThemes[^1], theme.ThemeId, StringComparison.Ordinal))
        {
            _observedThemes.Add(theme.ThemeId);
        }

        if (_config.Scenario == "S1_LobbyAndTheme" &&
            !_config.IsHost &&
            _securityBridge is not null &&
            _peakLobbyPlayerCount >= _config.ExpectedPlayers &&
            HasCompletedS1ThemeCycle())
        {
            _ = CompleteScenarioAsync(2.3f);
        }
    }

    private void HandleRoleSetupUpdated(CustomRoleSetup setup)
    {
        _observedRoleSetupTotals.Add(setup.TotalCount);
    }

    private void HandleTimerConfigUpdated(MatchTimerConfig config)
    {
        var preset = config.DetectPreset();
        if (_observedTimerPresets.Count == 0 || _observedTimerPresets[^1] != preset)
        {
            _observedTimerPresets.Add(preset);
        }

        // S1에서 클라이언트가 '빠름' 프리셋 동기화를 수신한 직후 슬롯 1에서도 설정 모달 열기/닫기 검증 수행
        if (_config.Scenario == "S1_LobbyAndTheme" &&
            !_config.IsHost &&
            preset == MatchTimerPreset.Fast &&
            !_settingsModalCycleVerified)
        {
            _ = RunS1SettingsModalCheckAsync();
        }
    }

    private void HandleEarlyVoteSkipUpdated(EarlyVoteSkipSnapshot snapshot)
    {
        if (snapshot.AgreedCount > _s5MaxEarlyVoteSkipCount)
        {
            _s5MaxEarlyVoteSkipCount = snapshot.AgreedCount;
        }

        if (snapshot.ThresholdReached)
        {
            _s5EarlyVoteSkipTriggeredVerified = true;
        }
    }

    private void HandleVoiceSettingsUpdated(VoiceRoomSettings settings)
    {
        if (_observedNightPredatorVoiceStates.Count == 0 ||
            _observedNightPredatorVoiceStates[^1] != settings.AllowNightPredatorVoice)
        {
            _observedNightPredatorVoiceStates.Add(settings.AllowNightPredatorVoice);
        }
    }

    private void HandleHotMicCutoffStarted()
    {
        _s5HotMicCutoffToastTriggered = true;
    }

    private void HandleVoiceFrameReceived(VoiceFramePacket packet)
    {
        var snap = _securityBridge?.CurrentPhaseSnapshot ?? new PhaseSnapshot(GamePhase.Lobby, 0, 0f);
        _receivedVoiceFrames.Add((snap.Phase, snap.RoundNumber, packet));

        if (snap.Phase is GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote)
        {
            // 음성 보안 감시 1: 시민 진영(점박이 물범 포함)은 밤에 어떤 음성도(특히 포식자 밀담) 수신 불가
            if (packet.Channel == VoiceChannelKind.PredatorNightWhisper &&
                (GetMyPlannedTrueRole().GetFaction() != Faction.Predator || !IsLocalPlayerAlive()))
            {
                _secrecyViolations.Add($"Unauthorized peer (Role={GetMyPlannedTrueRole()}, Alive={IsLocalPlayerAlive()}) received PredatorNightWhisper voice!");
            }

            // 음성 보안 감시 2: 생존자는 탈락자 관전 음성 수신 불가
            if (packet.Channel == VoiceChannelKind.SpectatorOnly && IsLocalPlayerAlive())
            {
                _secrecyViolations.Add($"Alive peer (Slot {_config.Slot}) received SpectatorOnly voice!");
            }

            // 음성 보안 감시 3: 밤에 생존 시민군(Insane 포함)은 어떠한 음성 프레임도 수신 불가
            if (snap.Phase == GamePhase.Night &&
                IsLocalPlayerAlive() &&
                GetMyPlannedTrueRole().GetFaction() != Faction.Predator)
            {
                _secrecyViolations.Add($"Alive citizen-side peer ({GetMyPlannedTrueRole()}) received night voice packet on channel {packet.Channel}!");
            }
        }
    }

    private void HandlePeerSpeakingChanged(long peerId, bool isSpeaking, VoiceChannelKind channel)
    {
        if (!isSpeaking || channel == VoiceChannelKind.Muted)
        {
            return;
        }

        var phase = _securityBridge?.CurrentPhaseSnapshot.Phase ?? GamePhase.Lobby;
        _observedSpeakingRings.Add((phase, peerId, channel));

        // 발화 링 보안 감시: 밤에 생존 시민·점박이 물범 화면에는 어떠한 발화 링도 표시되어서는 안 됨
        if (phase == GamePhase.Night &&
            IsLocalPlayerAlive() &&
            GetMyPlannedTrueRole().GetFaction() != Faction.Predator)
        {
            _secrecyViolations.Add($"Alive citizen-side peer ({GetMyPlannedTrueRole()}) displayed speaking ring ({channel}) during Night!");
        }
    }

    private void HandlePlayersUpdated(IReadOnlyList<LobbyPlayerInfo> players)
    {
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        foreach (var p in players)
        {
            _observedSkinIds.Add(p.SkinId);
        }

        if (_securityBridge.CurrentPhaseSnapshot.Phase == GamePhase.Lobby &&
            players.Count > _peakLobbyPlayerCount)
        {
            _peakLobbyPlayerCount = players.Count;
        }

        if (_config.IsHost &&
            !_matchStartedOnce &&
            _securityBridge.CurrentPhaseSnapshot.Phase == GamePhase.Lobby &&
            players.Count >= _config.ExpectedPlayers)
        {
            _matchStartedOnce = true;
            _ = WaitForStartFlagAndKickoffHostScenarioAsync();
        }
    }

    private async Task WaitForStartFlagAndKickoffHostScenarioAsync()
    {
        // PowerShell이 모든 창의 ready 플래그를 확인하고 ffmpeg 녹화를 시작한 뒤 생성하는 start.flag를 대기한다.
        await WaitForFlagFileAsync("start.flag", 20.0f);
        if (!CanContinue())
        {
            return;
        }

        if (_config.Scenario == "S1_LobbyAndTheme")
        {
            await RunS1HostLobbyShowcaseAsync();
        }
        else if (_config.Scenario == "S3_NightProtectAndDistort")
        {
            // S3는 '탈출! 아쿠아리움' 테마로 본 경기(RoleAssign -> Night -> DayDiscussion)까지 진행해
            // 영상에서 북극 유빙 마을과 아쿠아리움 두 무대의 실제 테이블 플레이를 모두 비교할 수 있게 한다.
            _themeManager?.SetThemeById(SealThemeFactory.AquariumThemeId);
            await StartMatchAfterDelayAsync(1.4f);
        }
        else
        {
            // 녹화 시작 직후 접속 완료된 로비 화면(스킨 타일·클라이언트 조합 유효 표시)이 선명히 보이도록 짧은 홀드 후 시작
            await StartMatchAfterDelayAsync(1.4f);
        }
    }

    private async Task RunS1HostLobbyShowcaseAsync()
    {
        // 1) 로비 5인 + 초기 기본 타이머 '표준 (낮 5:00 / 밤 2:00)' + 물범 스킨 확인 + 로비 채팅
        await WaitSecondsAsync(1.5f);
        if (!CanContinue() || _securityBridge is null || _stateMachine is null || _themeManager is null)
        {
            return;
        }

        _securityBridge.RequestSendChatMessage("북극 유빙 마을 로비에 오신 걸 환영합니다!");
        _securityBridge.RequestSetSkin(7); // Host가 고등어 모자 스킨으로 변경 시연

        // 2) Host 경기 시간 프리셋 전환 + 야간 포식자 음성 밀담 토글(ON -> OFF -> ON) + ⚙ 설정 모달 열기/닫기 시연
        await WaitSecondsAsync(1.2f);
        if (!CanContinue()) return;
        _stateMachine.HostApplyTimerPreset(MatchTimerPreset.Fast);
        _stateMachine.HostSetAllowNightPredatorVoice(false);
        await RunS1SettingsModalCheckAsync();

        await WaitSecondsAsync(0.6f);
        if (!CanContinue()) return;
        _stateMachine.HostApplyTimerPreset(MatchTimerPreset.Standard);
        _stateMachine.HostSetAllowNightPredatorVoice(true);

        // 3) 방장 커스텀 역할 수량 조정 (+1 -> 무효 상태 확인 -> 기본 프리셋 복원)
        await WaitSecondsAsync(1.1f);
        if (!CanContinue()) return;
        _stateMachine.HostAdjustRoleCount(RoleId.Citizen, +1);

        await WaitSecondsAsync(1.1f);
        if (!CanContinue()) return;
        _stateMachine.HostApplyDefaultPresetForCurrentPlayers();

        // 4) 실시간 무대 테마 전환: 북극 유빙 마을 -> 탈출! 아쿠아리움 -> 북극 유빙 마을
        await WaitSecondsAsync(1.1f);
        if (!CanContinue()) return;
        _themeManager.SetThemeById(SealThemeFactory.AquariumThemeId);
        _securityBridge.RequestSendChatMessage("탈출! 아쿠아리움 테마로 전환!");

        await WaitSecondsAsync(2.4f);
        if (!CanContinue()) return;
        _themeManager.SetThemeById(SealThemeFactory.ArcticThemeId);

        await WaitSecondsAsync(1.5f);
        if (!CanContinue()) return;
        await CompleteScenarioAsync(0.2f);
    }

    private async Task RunS1SettingsModalCheckAsync()
    {
        if (_settingsModalView is null || _settingsModalCycleVerified)
        {
            return;
        }

        // Host(Slot 0)는 탭 1(오디오·음성 + 내 목소리 테스트), Client Slot 1은 탭 2(화면·방 정보)를
        // 화면에 나란히 노출해 S1 QA 프레임에서 두 탭을 동시에 육안 검증한다.
        var holdOpen = _config.Slot is 0 or 1;
        _settingsModalView.Open(SettingsModalView.TabAudioVoice);
        var tab0Ok = _settingsModalView.IsOpen &&
                     _settingsModalView.HasVoiceSettingsUi &&
                     _settingsModalView.HasTwoTabLayout &&
                     _settingsModalView.ActiveTabIndex == SettingsModalView.TabAudioVoice;

        _settingsModalView.SelectTab(SettingsModalView.TabDisplayRoom, playClick: false);
        var tab1Ok = _settingsModalView.ActiveTabIndex == SettingsModalView.TabDisplayRoom;

        if (_config.Slot == 0)
        {
            _settingsModalView.SelectTab(SettingsModalView.TabAudioVoice, playClick: false);
        }

        await WaitSecondsAsync(holdOpen ? 2.1f : 0.15f);
        if (!CanContinue())
        {
            return;
        }

        _settingsModalView.Close();
        var closed = !_settingsModalView.IsOpen;
        _settingsModalCycleVerified = tab0Ok && tab1Ok && closed;
    }

    private async Task StartMatchAfterDelayAsync(float delaySeconds)
    {
        await WaitSecondsAsync(delaySeconds);
        if (!CanContinue() || _stateMachine is null)
        {
            return;
        }

        if (!_stateMachine.HostStartGame())
        {
            await FailAndQuitAsync("HostStartGame() returned false.");
        }
    }

    private void HandleLocalRoleAssigned(ClientRoleAssignment assignment)
    {
        _assignedRolesHistory.Add(assignment);

        if (assignment.DisplayRole == RoleId.Insane)
        {
            _secrecyViolations.Add($"DisplayRole leaked RoleId.Insane to peer {assignment.PlayerId}");
        }

        if (_securityBridge is not null && _securityBridge.LastGameResult is not null)
        {
            _secrecyViolations.Add("LastGameResult was non-null during RoleAssign.");
        }
    }

    private void HandlePrivateNightResult(PrivateNightResult result)
    {
        var round = _securityBridge?.CurrentPhaseSnapshot.RoundNumber ?? 0;
        _privateNightResults.Add((round, result));
    }

    private void HandlePublicNightReport(PublicNightReport report)
    {
        var round = _securityBridge?.CurrentPhaseSnapshot.RoundNumber ?? 0;
        _publicNightReports.Add((round, report));
    }

    private void HandlePublicDayVoteReport(PublicDayVoteReport report)
    {
        var round = _securityBridge?.CurrentPhaseSnapshot.RoundNumber ?? 0;
        _publicDayVoteReports.Add((round, report));
    }

    private void HandleGameResult(GameResultReport report)
    {
        _gameResults.Add(report);
    }

    private void HandleChatMessageReceived(ChatMessagePacket packet)
    {
        _receivedChats.Add(packet);

        var phase = _securityBridge?.CurrentPhaseSnapshot.Phase ?? GamePhase.Lobby;
        if (phase is GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote)
        {
            // 보안 감시 1: 시민 진영(Insane 포함)이 [포식자 밀담]을 수신하면 즉시 위반 기록
            if (packet.Channel == ChatChannel.PredatorNight && GetMyPlannedTrueRole().GetFaction() != Faction.Predator)
            {
                _secrecyViolations.Add($"Citizen-side role ({GetMyPlannedTrueRole()}) received PredatorNight chat!");
            }

            // 보안 감시 2: 생존자가 [관전] 채팅을 수신하면 즉시 위반 기록
            if (packet.Channel == ChatChannel.Spectator && IsLocalPlayerAlive())
            {
                _secrecyViolations.Add($"Alive player (Slot {_config.Slot}) received Spectator chat!");
            }
        }
    }

    private void HandleQuickPingReceived(QuickPingPacket packet)
    {
        _receivedPings.Add(packet);

        // 보안 감시 3: 탈락자가 추리 핑 또는 대상 지목 핑을 보낸 것이 수신되면 위반 기록
        if (packet.IsFromSpectator && (!packet.PingType.IsReactionOnly() || packet.TargetPlayerId.HasValue))
        {
            _secrecyViolations.Add($"Spectator ping violated reaction-only rule: {packet.PingType}, target={packet.TargetPlayerId}");
        }
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var phaseEntry = $"{snapshot.Phase}#R{snapshot.RoundNumber}";
        _observedPhases.Add(phaseEntry);
        CaptureFallbackScreenshotIfEnabled($"phase_{_observedPhases.Count:00}_{snapshot.Phase}_R{snapshot.RoundNumber}");

        // 진행 중 TrueRole 은닉 불변 조건 실시간 감시
        if (snapshot.Phase is GamePhase.RoleAssign or GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote)
        {
            if (_securityBridge.LastGameResult is not null)
            {
                _secrecyViolations.Add($"LastGameResult was exposed during active phase {phaseEntry}");
            }

            if (!_config.IsHost && _securityBridge.HostGetRoleStatesSnapshot().Count > 0)
            {
                _secrecyViolations.Add($"Client held HostRoleStates during {phaseEntry}");
            }
        }

        if (snapshot.Phase == GamePhase.Result)
        {
            _sawResultPhase = true;
        }

        var phaseKey = $"{(_sawResultPhase ? "post" : "pre")}_{snapshot.Phase}_R{snapshot.RoundNumber}_{_assignedRolesHistory.Count}";
        if (!_handledPhaseKeys.Add(phaseKey))
        {
            return;
        }

        switch (_config.Scenario)
        {
            case "S2_SecrecyAndInsane":
                HandleS2Phase(snapshot);
                break;
            case "S3_NightProtectAndDistort":
                HandleS3Phase(snapshot);
                break;
            case "S4_Blocker7Players":
                HandleS4Phase(snapshot);
                break;
            case "S5_DayVoteTieAndCitizenWin":
                HandleS5Phase(snapshot);
                break;
            case "S6_PredatorWinAndRestart":
                HandleS6Phase(snapshot);
                break;
        }
    }

    private void HandleS2Phase(PhaseSnapshot snapshot)
    {
        if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 1)
        {
            _ = RunS2NightSecrecyChecksAsync();
        }
    }

    private async Task RunS2NightSecrecyChecksAsync()
    {
        await WaitSecondsAsync(1.20f);
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var sfxCountBeforeWhisper = _audioManager?.PlayedSfxCount ?? 0;
        await WaitSecondsAsync(0.45f);
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var myRole = GetMyPlannedTrueRole();
        if (myRole == RoleId.Mafia)
        {
            _securityBridge.RequestSendChatMessage("범고래 밀담 테스트: 시민에겐 안 보임!");
        }
        else if (myRole is RoleId.Citizen or RoleId.Insane)
        {
            // 시민/점박이 물범의 밤 채팅은 Host가 반드시 차단해야 함
            _securityBridge.RequestSendChatMessage("밤에 몰래 보내기 시도");
        }

        await WaitSecondsAsync(1.60f);
        if (!CanContinue())
        {
            return;
        }

        // 보안 검증: 시민·점박이 물범 창에서는 포식자 야간 밀담이나 차단된 채팅으로 어떠한 SFX도 재생되지 않아야 함
        if (myRole != RoleId.Mafia && _audioManager is not null)
        {
            _s2NightSfxSecrecyVerified = _audioManager.PlayedSfxCount == sfxCountBeforeWhisper;
        }

        await CompleteScenarioAsync(0.90f);
    }

    private void HandleS3Phase(PhaseSnapshot snapshot)
    {
        if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 1)
        {
            _ = SubmitS3NightActionAsync();
        }
        else if (snapshot.Phase == GamePhase.DayDiscussion && snapshot.RoundNumber == 1)
        {
            _ = RunS3DayChatAndPingShowcaseAsync();
        }
    }

    private async Task SubmitS3NightActionAsync()
    {
        await WaitSecondsAsync(1.65f + _config.Slot * 0.30f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);

        switch (myTrueRole)
        {
            case RoleId.Mafia:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Doctor:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Police:
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
        }
    }

    private async Task RunS3DayChatAndPingShowcaseAsync()
    {
        // 중앙 페이즈 배너(약 1.5초)가 완전히 사라진 뒤 말풍선·의심 화살표가 선명히 노출되도록 타이밍 조정
        await WaitSecondsAsync(1.65f + _config.Slot * 0.25f);
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var myRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);

        switch (myRole)
        {
            case RoleId.Doctor:
                _securityBridge.RequestSendChatMessage("제가 어젯밤 습격을 막았어요!");
                _securityBridge.RequestSendQuickPing(QuickPingType.Innocent, citizenPeerId);
                break;
            case RoleId.Police:
                _securityBridge.RequestSendChatMessage("조사 완료! 범고래 찾았습니다!");
                _securityBridge.RequestSendQuickPing(QuickPingType.Suspect, mafiaPeerId);
                break;
            case RoleId.Insane:
                _securityBridge.RequestSendChatMessage("이상하네? 제 결과는 시민인데요?");
                _securityBridge.RequestSendQuickPing(QuickPingType.Question, mafiaPeerId);
                break;
            case RoleId.Citizen:
                _securityBridge.RequestSendQuickPing(QuickPingType.Clap);
                break;
        }

        await CompleteScenarioAsync(2.8f);
    }

    private void HandleS4Phase(PhaseSnapshot snapshot)
    {
        if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 1)
        {
            _ = SubmitS4Round1NightActionAsync();
        }
        else if (snapshot.Phase == GamePhase.DayDiscussion && snapshot.RoundNumber == 1)
        {
            _ = RunS4Round1DaySpectatorCheckAsync();
        }
        else if (snapshot.Phase == GamePhase.DayVote && snapshot.RoundNumber == 1)
        {
            _ = SubmitSkipVoteAsync(1.5f + _config.Slot * 0.1f);
        }
        else if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 2)
        {
            _ = SubmitS4Round2NightActionAsync();
        }
        else if (snapshot.Phase == GamePhase.DayDiscussion && snapshot.RoundNumber == 2)
        {
            _ = CompleteScenarioAsync(2.6f);
        }
    }

    private async Task SubmitS4Round1NightActionAsync()
    {
        // 포식자 진영(Mafia + Blocker) 밤 밀담 채팅 + 합성 음성 밀담 주입 -> 이후 밤 행동 제출
        var myTrueRole = GetMyPlannedTrueRole();
        if (myTrueRole == RoleId.Mafia)
        {
            await WaitSecondsAsync(1.55f);
            if (CanContinue() && _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.Night)
            {
                _securityBridge.RequestSendChatMessage("레오파드! 하프 물범 막아줘!");
                _ = SendSyntheticVoiceBurstAsync(frames: 8, intervalSeconds: 0.14f, toneHz: 392f);
            }
        }
        else if (myTrueRole == RoleId.Blocker)
        {
            await WaitSecondsAsync(1.90f);
            if (CanContinue() && _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.Night)
            {
                _securityBridge.RequestSendChatMessage("오케이! 하프 물범 방해 들어간다!");
            }
        }

        await WaitSecondsAsync(2.35f + _config.Slot * 0.14f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var doctorPeerId = GetPeerIdForPlannedRole(RoleId.Doctor);
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);
        var blockerPeerId = GetPeerIdForPlannedRole(RoleId.Blocker);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        switch (myTrueRole)
        {
            case RoleId.Blocker:
                SubmitNightActionWithVisual(doctorPeerId);
                break;
            case RoleId.Doctor:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Mafia:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Investigator:
                SubmitNightActionWithVisual(doctorPeerId);
                break;
            case RoleId.Police:
                SubmitNightActionWithVisual(blockerPeerId);
                break;
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
        }
    }

    private async Task RunS4Round1DaySpectatorCheckAsync()
    {
        await WaitSecondsAsync(1.65f);
        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        var myRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        if (myRole == RoleId.Citizen && !IsLocalPlayerAlive())
        {
            // 탈락한 시민: [관전] 채팅 + 탈락자 합성 음성(생존자에겐 절대 전달되지 않아야 함) + 금지된 추리 핑 + 허용 리액션 박수
            _securityBridge.RequestSendChatMessage("헉 첫날 탈락! 관전 채널 테스트");
            _ = SendSyntheticVoiceBurstAsync(frames: 5, intervalSeconds: 0.12f, toneHz: 523f);
            _securityBridge.RequestSendQuickPing(QuickPingType.Suspect, mafiaPeerId);
            _securityBridge.RequestSendQuickPing(QuickPingType.Clap, mafiaPeerId);
        }
        else if (myRole == RoleId.Doctor)
        {
            _securityBridge.RequestSendChatMessage("방해받아서 보호를 못 했어요!");
        }

        if (_config.IsHost)
        {
            await SkipDiscussionAfterDelayAsync(2.3f);
        }
    }

    private async Task SubmitS4Round2NightActionAsync()
    {
        await WaitSecondsAsync(1.75f + _config.Slot * 0.14f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        if (!IsLocalPlayerAlive())
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var insanePeerId = GetPeerIdForPlannedRole(RoleId.Insane);
        var policePeerId = GetPeerIdForPlannedRole(RoleId.Police);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        switch (myTrueRole)
        {
            case RoleId.Blocker:
                SubmitNightActionWithVisual(insanePeerId);
                break;
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
            case RoleId.Doctor:
                SubmitNightActionWithVisual(policePeerId);
                break;
            case RoleId.Mafia:
                SubmitNightActionWithVisual(policePeerId);
                break;
            case RoleId.Investigator:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
            case RoleId.Police:
                SubmitNightActionWithVisual(insanePeerId);
                break;
        }
    }

    private void HandleS5Phase(PhaseSnapshot snapshot)
    {
        if (snapshot.Phase == GamePhase.Night)
        {
            _ = SubmitS5NightActionAsync();
        }
        else if (snapshot.Phase == GamePhase.DayDiscussion)
        {
            _ = RunS5DayDiscussionAsync(snapshot.RoundNumber);
        }
        else if (snapshot.Phase == GamePhase.DayVote && snapshot.RoundNumber == 1)
        {
            _ = SubmitS5Round1TieVoteAsync();
        }
        else if (snapshot.Phase == GamePhase.DayVote && snapshot.RoundNumber == 2)
        {
            _ = SubmitS5Round2ExecuteMafiaVoteAsync();
        }
        else if (snapshot.Phase == GamePhase.Result)
        {
            _ = CompleteScenarioAsync(4.0f);
        }
    }

    private async Task RunS5DayDiscussionAsync(int round)
    {
        // 실전 5분(05:00) 낮 토론 타이머 표시 검증
        if (_securityBridge is not null &&
            _securityBridge.CurrentPhaseSnapshot.RemainingSeconds >= 280f &&
            (_tableHudView is null || _tableHudView.DisplayedTimerText.StartsWith("04:", StringComparison.Ordinal) ||
             _tableHudView.DisplayedTimerText.StartsWith("05:", StringComparison.Ordinal)))
        {
            _s5RealFiveMinTimerVerified = true;
        }

        var myRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        // 밤->낮 직후 1.0초 Hot-Mic 오발 보호 구간 검증 (0.25초 시점 송신 시도는 차단되어야 함)
        if (round == 1 && myRole == RoleId.Police)
        {
            await WaitSecondsAsync(0.25f);
            if (CanContinue() && _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.DayDiscussion)
            {
                _voiceManager?.InjectSyntheticVoiceFrameForAutoPlay(toneHz: 600f);
            }

            await WaitSecondsAsync(1.40f);
        }
        else
        {
            // 중앙 배너(1.5초)가 페이드아웃된 뒤 토론 말풍선·의심 붉은 화살표 + 시안 발화 링 + 조기 투표 연출
            await WaitSecondsAsync(1.65f);
        }

        if (!CanContinue() || _securityBridge is null)
        {
            return;
        }

        if (round == 1 && myRole == RoleId.Police)
        {
            _securityBridge.RequestSendChatMessage("범고래 의심됩니다! 바로 투표합시다!");
            _securityBridge.RequestSendQuickPing(QuickPingType.Suspect, mafiaPeerId);
            _ = SendSyntheticVoiceBurstAsync(frames: 8, intervalSeconds: 0.14f, toneHz: 440f);
        }
        else if (round == 2 && myRole == RoleId.Doctor)
        {
            _securityBridge.RequestSendChatMessage("동률이었으니 이번엔 범고래로 모읍시다!");
            _securityBridge.RequestSendQuickPing(QuickPingType.Agree, mafiaPeerId);
            _ = SendSyntheticVoiceBurstAsync(frames: 6, intervalSeconds: 0.14f, toneHz: 494f);
        }

        // 생존자 5명 중 과반(3명: Slot 0, 1, 2)이 순차적으로 '투표 바로 시작'에 동의해 5분 토론을 즉시 DayVote로 전환
        if (_config.Slot is 0 or 1 or 2)
        {
            await WaitSecondsAsync(0.75f + _config.Slot * 0.55f);
            if (CanContinue() &&
                _securityBridge.CurrentPhaseSnapshot.Phase == GamePhase.DayDiscussion &&
                IsLocalPlayerAlive())
            {
                _securityBridge.RequestSetEarlyVoteSkip(true);
            }
        }
    }

    private async Task SubmitS5NightActionAsync()
    {
        await WaitSecondsAsync(1.65f + _config.Slot * 0.25f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        switch (myTrueRole)
        {
            case RoleId.Mafia:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Doctor:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Police:
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
        }
    }

    private async Task SubmitS5Round1TieVoteAsync()
    {
        // 실시간 득표 배지(1표 -> 2표)와 지목 화살표가 영상에서 명확히 보이도록 슬롯별 0.42초 간격으로 투표
        await WaitSecondsAsync(1.70f + _config.Slot * 0.42f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.DayVote)
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);

        switch (myTrueRole)
        {
            case RoleId.Doctor:
            case RoleId.Police:
                SubmitDayVoteWithVisual(mafiaPeerId);
                break;
            case RoleId.Insane:
            case RoleId.Mafia:
                SubmitDayVoteWithVisual(citizenPeerId);
                break;
            case RoleId.Citizen:
                SubmitDayVoteWithVisual(null);
                break;
        }
    }

    private async Task SubmitS5Round2ExecuteMafiaVoteAsync()
    {
        await WaitSecondsAsync(1.70f + _config.Slot * 0.42f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.DayVote)
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);

        if (myTrueRole == RoleId.Mafia)
        {
            SubmitDayVoteWithVisual(citizenPeerId);
        }
        else
        {
            SubmitDayVoteWithVisual(mafiaPeerId);
        }
    }

    private void HandleS6Phase(PhaseSnapshot snapshot)
    {
        if (_returnedToLobbyAfterResult && snapshot.Phase == GamePhase.RoleAssign)
        {
            _match2Started = true;
            _match2FeedDefaultCollapsedVerified = _nightLogView is null || !_nightLogView.Visible;
            _ = VerifyS6Match2AndCompleteAsync();
            return;
        }

        if (_sawResultPhase && snapshot.Phase == GamePhase.Lobby)
        {
            _returnedToLobbyAfterResult = true;
            VerifyLobbyResetForS6();
            if (_config.IsHost)
            {
                _ = StartMatchAfterDelayAsync(1.8f);
            }

            return;
        }

        if (snapshot.Phase == GamePhase.Result)
        {
            // 결과 플립 공개(약 1.2초) + 확인 버퍼 후 약 4.4초만에 자연스럽게 로비 복귀 (기존 20초 정지 버그 해소)
            if (_config.IsHost && !_s6ReturnScheduled)
            {
                _s6ReturnScheduled = true;
                _ = ReturnToLobbyAfterDelayAsync(4.4f);
            }

            return;
        }

        if (_sawResultPhase)
        {
            return;
        }

        if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 1)
        {
            _ = SubmitS6Round1NightActionAsync();
        }
        else if (snapshot.Phase == GamePhase.DayDiscussion && _config.IsHost)
        {
            _ = SkipDiscussionAfterDelayAsync(2.0f);
        }
        else if (snapshot.Phase == GamePhase.DayVote && snapshot.RoundNumber == 1)
        {
            _ = SubmitS6Round1MislynchDoctorAsync();
        }
        else if (snapshot.Phase == GamePhase.Night && snapshot.RoundNumber == 2)
        {
            _ = SubmitS6Round2NightActionAsync();
        }
    }

    private async Task VerifyS6Match2AndCompleteAsync()
    {
        await WaitSecondsAsync(1.10f);
        if (!CanContinue())
        {
            return;
        }

        _match2LogResetVerified = !HasStaleMatch1Logs(_nightLogView?.GetLogPlainText());

        // Host(Slot 0)에서만 우측 오버레이 피드를 잠시 펼쳐, 테이블을 밀지 않으면서 1판째 로그가 0건임을 육안 QA로도 입증한다.
        if (_config.IsHost && _nightLogView is not null)
        {
            _nightLogView.SetDrawerVisible(true);
            _tableHudView?.UpdateFeedToggleBadge(true, _nightLogView.UnreadCount);
        }

        await CompleteScenarioAsync(1.30f);
    }

    private async Task SubmitS6Round1NightActionAsync()
    {
        await WaitSecondsAsync(1.65f + _config.Slot * 0.22f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var citizenPeerId = GetPeerIdForPlannedRole(RoleId.Citizen);
        var policePeerId = GetPeerIdForPlannedRole(RoleId.Police);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        switch (myTrueRole)
        {
            case RoleId.Mafia:
                SubmitNightActionWithVisual(citizenPeerId);
                break;
            case RoleId.Doctor:
                SubmitNightActionWithVisual(policePeerId);
                break;
            case RoleId.Police:
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
        }
    }

    private async Task SubmitS6Round1MislynchDoctorAsync()
    {
        await WaitSecondsAsync(1.65f + _config.Slot * 0.32f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.DayVote)
        {
            return;
        }

        if (!IsLocalPlayerAlive())
        {
            return;
        }

        var myTrueRole = GetMyPlannedTrueRole();
        var doctorPeerId = GetPeerIdForPlannedRole(RoleId.Doctor);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        if (myTrueRole == RoleId.Doctor)
        {
            SubmitDayVoteWithVisual(mafiaPeerId);
        }
        else
        {
            SubmitDayVoteWithVisual(doctorPeerId);
        }
    }

    private async Task SubmitS6Round2NightActionAsync()
    {
        var myTrueRole = GetMyPlannedTrueRole();

        // 탈락한 시민 + 탈락한 의사가 [관전] 채널에서 서로 대화(생존자에겐 비노출)
        if (!IsLocalPlayerAlive())
        {
            await WaitSecondsAsync(1.60f + _config.Slot * 0.18f);
            if (CanContinue() && _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.Night)
            {
                var msg = myTrueRole == RoleId.Citizen ? "관전방 합류 환영합니다 ㅠㅠ" : "억울하게 처형됐어요 ㅋㅋ";
                _securityBridge.RequestSendChatMessage(msg);
                _securityBridge.RequestSendQuickPing(QuickPingType.Laugh);
                _ = SendSyntheticVoiceBurstAsync(frames: 5, intervalSeconds: 0.12f, toneHz: myTrueRole == RoleId.Citizen ? 440f : 554f);
            }

            return;
        }

        await WaitSecondsAsync(2.10f + _config.Slot * 0.20f);
        if (!CanContinue() || _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var policePeerId = GetPeerIdForPlannedRole(RoleId.Police);
        var mafiaPeerId = GetPeerIdForPlannedRole(RoleId.Mafia);

        switch (myTrueRole)
        {
            case RoleId.Mafia:
                SubmitNightActionWithVisual(policePeerId);
                break;
            case RoleId.Police:
            case RoleId.Insane:
                SubmitNightActionWithVisual(mafiaPeerId);
                break;
        }
    }

    private void VerifyLobbyResetForS6()
    {
        if (_securityBridge is null)
        {
            return;
        }

        var allAlive = _securityBridge.PublicPlayers.Count == _config.ExpectedPlayers &&
                       _securityBridge.PublicPlayers.Values.All(p => p.IsAlive);

        _lobbyResetVerified =
            _securityBridge.LocalRoleAssignment is null &&
            _securityBridge.LastPrivateNightResult is null &&
            _securityBridge.LastGameResult is null &&
            allAlive;

        _lobbyLogResetVerified = !HasStaleMatch1Logs(_nightLogView?.GetLogPlainText());
    }

    private static bool HasStaleMatch1Logs(string? plainLogText)
    {
        if (string.IsNullOrEmpty(plainLogText))
        {
            return false;
        }

        return plainLogText.Contains("게임 종료", StringComparison.Ordinal) ||
               plainLogText.Contains("포식자 진영 승리", StringComparison.Ordinal) ||
               plainLogText.Contains("실제 직업 공개", StringComparison.Ordinal) ||
               plainLogText.Contains("점박이 물범", StringComparison.Ordinal);
    }

    private void SubmitNightActionWithVisual(long targetPeerId)
    {
        _tableHudView?.SelectLocalNightTarget(targetPeerId);
        _securityBridge?.RequestSubmitNightAction(targetPeerId);
    }

    private void SubmitDayVoteWithVisual(long? targetPeerId)
    {
        _tableHudView?.SelectLocalDayVoteTarget(targetPeerId);
        _securityBridge?.RequestSubmitDayVote(targetPeerId);
    }

    private async Task SkipDiscussionAfterDelayAsync(float delaySeconds)
    {
        await WaitSecondsAsync(delaySeconds);
        if (CanContinue() && _stateMachine?.CurrentPhase == GamePhase.DayDiscussion)
        {
            _stateMachine.HostSkipDiscussion();
        }
    }

    private async Task SubmitSkipVoteAsync(float delaySeconds)
    {
        await WaitSecondsAsync(delaySeconds);
        if (CanContinue() &&
            _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.DayVote &&
            IsLocalPlayerAlive())
        {
            SubmitDayVoteWithVisual(null);
        }
    }

    private async Task ReturnToLobbyAfterDelayAsync(float delaySeconds)
    {
        await WaitSecondsAsync(delaySeconds);
        if (CanContinue() && _stateMachine?.CurrentPhase == GamePhase.Result)
        {
            _stateMachine.HostReturnToLobby();
        }
    }

    private async Task CompleteScenarioAsync(float visualHoldSeconds)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        await WaitSecondsAsync(visualHoldSeconds);
        if (!IsInsideTree())
        {
            return;
        }

        var report = BuildVerificationReport();
        WriteReport(report);
        WriteFlagFile($"done_slot_{_config.Slot}.flag");

        // PowerShell이 모든 창이 화면에 떠 있는 상태에서 ffmpeg 녹화를 먼저 정상 종료한 뒤 quit.flag를 생성할 때까지 대기한다.
        await WaitForFlagFileAsync("quit.flag", 25.0f);
        if (!IsInsideTree())
        {
            return;
        }

        if (_config.IsHost)
        {
            await WaitSecondsAsync(0.25f);
        }

        _securityBridge?.DisconnectSession();
        if (IsInsideTree())
        {
            GetTree().Quit(report.Passed ? 0 : 1);
        }
    }

    private async Task FailAndQuitAsync(string error)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        GD.PushError($"[AutoPlay][{_config.Scenario}][Slot {_config.Slot}] {error}");

        var report = BuildVerificationReport();
        report.Passed = false;
        report.FatalError = error;
        report.Failures.Add(error);
        WriteReport(report);
        WriteFlagFile($"done_slot_{_config.Slot}.flag");

        await WaitForFlagFileAsync("quit.flag", 12.0f);
        _securityBridge?.DisconnectSession();
        if (IsInsideTree())
        {
            GetTree().Quit(1);
        }
    }

    private PeerVerificationReport BuildVerificationReport()
    {
        var report = new PeerVerificationReport
        {
            Scenario = _config.Scenario,
            Role = _config.Role,
            Slot = _config.Slot,
            PeerId = _securityBridge?.LocalPeerId ?? 0L,
            EffectiveSeed = _config.EffectiveSeed,
            ExpectedPlayers = _config.ExpectedPlayers,
            SecrecyViolations = new List<string>(_secrecyViolations),
            ObservedPhases = new List<string>(_observedPhases),
            ObservedThemes = new List<string>(_observedThemes),
            ObservedDistinctSkins = _observedSkinIds.OrderBy(x => x).ToList(),
            AssignedDisplayRoles = _assignedRolesHistory.Select(a => a.DisplayRole.ToString()).ToList(),
            ReceivedChats = _receivedChats
                .Select(c => new ChatRecord(c.Channel.ToString(), c.SenderPeerId, c.SenderDisplayName, c.Message))
                .ToList(),
            ReceivedPings = _receivedPings
                .Select(p => new PingRecord(p.SenderPeerId, p.PingType.ToString(), p.TargetPlayerId, p.IsFromSpectator))
                .ToList(),
            PrivateNightResults = _privateNightResults
                .Select(x => new PrivateNightRecord(
                    x.Round,
                    x.Result.DisplayRole.ToString(),
                    x.Result.TargetPlayerId,
                    x.Result.Outcome.ToString(),
                    x.Result.InvestigatedFaction?.ToString(),
                    x.Result.TrackedVisitedPlayerId,
                    x.Result.SavedFromAttack))
                .ToList(),
            PublicNightReports = _publicNightReports
                .Select(x => new PublicNightRecord(x.Round, x.Report.DeadPlayerIds.ToArray()))
                .ToList(),
            PublicDayVoteReports = _publicDayVoteReports
                .Select(x => new PublicDayVoteRecord(
                    x.Round,
                    x.Report.EliminatedPlayerId,
                    x.Report.IsTie,
                    x.Report.IsSkipped,
                    x.Report.TiedPlayerIds.ToArray(),
                    x.Report.SkipVoteCount))
                .ToList()
        };

        var lastResult = _gameResults.LastOrDefault();
        if (lastResult is not null)
        {
            report.FinalGameResult = new GameResultRecord(
                lastResult.Outcome.ToString(),
                lastResult.WinningFaction?.ToString(),
                lastResult.AliveCitizenCount,
                lastResult.AlivePredatorCount,
                lastResult.RevealedRoles
                    .Select(r => new RevealedRoleRecord(
                        r.PlayerId,
                        r.TrueRole.ToString(),
                        r.DisplayRole.ToString(),
                        r.IsAlive))
                    .ToList());
        }

        void AssertCheck(bool condition, string description)
        {
            if (condition)
            {
                report.Assertions.Add($"PASS: {description}");
            }
            else
            {
                report.Failures.Add($"FAIL: {description}");
            }
        }

        AssertCheck(_sessionConnected, "ENet 세션 연결 성공");
        AssertCheck(_secrecyViolations.Count == 0, "진행 중 TrueRole 은닉 및 채널 격리 불변 조건 유지");
        AssertCheck(_audioBusesVerified, "오디오 버스(Master/BGM/SFX/Voice) 초기화 및 --autoplay 안전 음소거 확인");

        switch (_config.Scenario)
        {
            case "S1_LobbyAndTheme":
                AssertCheck(_peakLobbyPlayerCount >= 5, "로비 5인 접속 동기화");
                AssertCheck(
                    _securityBridge is not null &&
                    !_securityBridge.IsSteamAvailable &&
                    _securityBridge.SelectedBackendKind == NetworkBackendKind.ENetDirect &&
                    (_lobbyPanelView is null || _lobbyPanelView.HasDualTransportUi),
                    "듀얼 전송 UI 렌더링 및 --autoplay/미설치 환경 ENet 자동 폴백 확인");
                AssertCheck(_s1PreConnectSteamTabVerified, "접속 전 🌐 Steam 릴레이 탭 전환·안내 문구·버튼 안전 비활성화 확인");
                AssertCheck(_s1PostConnectHeaderSplitVerified, "방 입장 후 상단 모드 전환 바 숨김 및 콤팩트 🔌 LAN · IP 배지 표시 확인");
                AssertCheck(_initialStandardTimerVerified, "로비 초기 실전 기본 타이머 '표준 (낮 5:00 / 밤 2:00)' 표시 확인");
                AssertCheck(_initialNightPredatorVoiceOnVerified, "로비 '야간 포식자 음성 밀담: ON' 기본값 표시 확인");
                AssertCheck(HasCompletedS1TimerCycle(), "Host 경기 시간 프리셋 변경(표준 → 빠름 → 표준) 전체 동기화");
                AssertCheck(HasCompletedS1VoiceToggleCycle(), "Host '야간 포식자 음성 밀담' 토글(ON → OFF → ON) 전체 동기화");
                AssertCheck(_settingsModalCycleVerified, "⚙ 설정 모달(Voice 볼륨·PTT/VAD·장치·게이지) 열기/닫기 정상 동작 확인");
                AssertCheck(_observedSkinIds.Count >= 5, "물범 스킨 5종 이상 실시간 동기화(고등어 모자 포함)");
                AssertCheck(_observedRoleSetupTotals.Contains(6) && _observedRoleSetupTotals.Contains(5),
                    "방장 커스텀 역할 수량 가감(6명) 및 기본 프리셋(5명) 동기화");
                AssertCheck(HasCompletedS1ThemeCycle(), "실시간 테마 전환(arctic → aquarium → arctic) 수신·반영");
                AssertCheck(_receivedChats.Any(c => c.Channel == ChatChannel.Public), "로비 전체 채팅 수신");
                break;

            case "S2_SecrecyAndInsane":
                AssertCheck(_assignedRolesHistory.Count == 1, "DisplayRole 1:1 수신 완료");
                AssertCheck(_assignedRolesHistory.All(a => a.DisplayRole != RoleId.Insane), "클라이언트에 RoleId.Insane 미노출");
                AssertCheck(_securityBridge?.LastGameResult is null, "진행 중 GameResultReport 미전송");
                var s2Role = GetMyPlannedTrueRole();
                if (s2Role == RoleId.Mafia)
                {
                    AssertCheck(_receivedChats.Any(c => c.Channel == ChatChannel.PredatorNight),
                        "밤 [포식자 밀담] 포식자 진영 정상 수신");
                }
                else
                {
                    AssertCheck(_receivedChats.Count == 0 && _s2NightSfxSecrecyVerified,
                        "밤 시민·점박이 물범 채팅 차단, [포식자 밀담] 비노출 및 비밀 SFX 무재생(0건) 확인");
                }

                if (_config.IsHost)
                {
                    var hostStates = _securityBridge!.HostGetRoleStatesSnapshot();
                    var insaneState = hostStates.FirstOrDefault(p => p.TrueRole == RoleId.Insane);
                    AssertCheck(hostStates.Count == 5 && insaneState is not null && insaneState.DisplayRole == RoleId.Investigator,
                        "Host 메모리 TrueRole 보관 및 0명 프리셋 Investigator 위장 확인");
                }
                else
                {
                    AssertCheck(_securityBridge!.HostGetRoleStatesSnapshot().Count == 0, "클라이언트 메모리 TrueRole 0건");
                }

                break;

            case "S3_NightProtectAndDistort":
                AssertCheck(_observedThemes.Contains(SealThemeFactory.AquariumThemeId),
                    "탈출! 아쿠아리움(aquarium) 무대 테마 동기화 및 본 경기 진행");
                AssertCheck(_publicNightReports.Count >= 1 && _publicNightReports[0].Report.DeadPlayerIds.Count == 0,
                    "하프 물범 보호 성공으로 간밤 탈락자 0명");
                AssertCheck(_receivedChats.Count >= 3, "낮 토론 한국어 채팅 말풍선 수신");
                AssertCheck(_receivedPings.Any(p => p.PingType == QuickPingType.Suspect && p.TargetPlayerId.HasValue),
                    "낮 토론 '의심!' 대상 지목 퀵 핑 브로드캐스트 수신");

                var s3Role = GetMyPlannedTrueRole();
                if (s3Role == RoleId.Doctor)
                {
                    var r = _privateNightResults.FirstOrDefault().Result;
                    AssertCheck(r is not null && r.Outcome == NightActionOutcome.Succeeded && r.SavedFromAttack,
                        "하프 물범 개별 결과: 보호 성공(SavedFromAttack=true)");
                }
                else if (s3Role == RoleId.Mafia)
                {
                    var r = _privateNightResults.FirstOrDefault().Result;
                    AssertCheck(r is not null && r.Outcome == NightActionOutcome.Prevented,
                        "범고래 개별 결과: 보호로 습격 저지(Prevented)");
                }
                else if (s3Role == RoleId.Police)
                {
                    var r = _privateNightResults.FirstOrDefault().Result;
                    AssertCheck(r is not null && r.Outcome == NightActionOutcome.Succeeded && r.InvestigatedFaction == Faction.Predator,
                        "진짜 코끼리 물범 조사 결과: 범고래 = Predator");
                }
                else if (s3Role == RoleId.Insane)
                {
                    var r = _privateNightResults.FirstOrDefault().Result;
                    AssertCheck(
                        r is not null && r.DisplayRole == RoleId.Police && r.InvestigatedFaction == Faction.Citizen,
                        "점박이 물범(Police 위장) 왜곡 결과: 범고래 → 반대 진영(Citizen)");
                }

                break;

            case "S4_Blocker7Players":
                var citizenId = GetPeerIdForPlannedRole(RoleId.Citizen);
                var policeId = GetPeerIdForPlannedRole(RoleId.Police);
                if (_config.IsHost)
                {
                    var hostRoles = _securityBridge!.HostGetRoleStatesSnapshot().Select(p => p.TrueRole).Distinct().Count();
                    AssertCheck(hostRoles == 7, "7인 프리셋 물범 7종 전원 배정");
                }

                AssertCheck(_observedSkinIds.Count >= 7, "7인 각기 다른 물범 스킨 동기화");
                AssertCheck(_publicNightReports.Count >= 2 && _publicNightReports[0].Report.DeadPlayerIds.Contains(citizenId),
                    "R1: 레오파드 물범 방해로 보호 무효화 → 시민 탈락");
                AssertCheck(_publicNightReports.Count >= 2 && _publicNightReports[1].Report.DeadPlayerIds.Count == 0,
                    "R2: 방해 없는 하프 물범 보호 성공 → 탈락자 0명");

                // 관전 리액션 박수(대상 제거) 수신 + 관전자 추리 핑 차단 확인
                AssertCheck(
                    _receivedPings.Any(p => p.IsFromSpectator && p.PingType == QuickPingType.Clap && p.TargetPlayerId is null),
                    "탈락자 리액션 이모티콘(박수, 타깃 제거) 브로드캐스트 허용");
                AssertCheck(
                    !_receivedPings.Any(p => p.IsFromSpectator && p.PingType == QuickPingType.Suspect),
                    "탈락자 추리 핑(의심!) 송신 차단");

                var s4Role = GetMyPlannedTrueRole();
                var s4MafiaId = GetPeerIdForPlannedRole(RoleId.Mafia);
                if (s4Role is RoleId.Mafia or RoleId.Blocker)
                {
                    AssertCheck(_receivedChats.Count(c => c.Channel == ChatChannel.PredatorNight) >= 2,
                        "밤 [포식자 밀담] 범고래·레오파드 물범 2인 양방향 수신");
                    if (s4Role == RoleId.Blocker)
                    {
                        var receivedPredatorVoice = _receivedVoiceFrames.Any(v =>
                            v.Phase == GamePhase.Night &&
                            v.Packet.SenderPeerId == s4MafiaId &&
                            v.Packet.Channel == VoiceChannelKind.PredatorNightWhisper);
                        var sawRedRing = _observedSpeakingRings.Contains((GamePhase.Night, s4MafiaId, VoiceChannelKind.PredatorNightWhisper));
                        AssertCheck(receivedPredatorVoice && sawRedRing,
                            "밤 포식자(Blocker) 창에서 범고래 야간 음성 밀담 수신 및 붉은 발화 링 표시 확인");
                    }
                }
                else
                {
                    AssertCheck(!_receivedChats.Any(c => c.Channel == ChatChannel.PredatorNight),
                        "밤 [포식자 밀담] 시민·점박이 물범 비노출 확인");
                    var nightVoiceLeaks = _receivedVoiceFrames.Count(v => v.Phase == GamePhase.Night);
                    var nightRingLeaks = _observedSpeakingRings.Count(r => r.Phase == GamePhase.Night);
                    AssertCheck(nightVoiceLeaks == 0 && nightRingLeaks == 0,
                        "밤 시민·점박이 물범 창에서 포식자 음성 수신 0건 및 발화 링 0건 격리 확인");
                }

                if (s4Role == RoleId.Citizen)
                {
                    AssertCheck(_receivedChats.Any(c => c.Channel == ChatChannel.Spectator),
                        "탈락자 본인의 [관전] 채팅 격리 수신 확인");
                }
                else
                {
                    AssertCheck(!_receivedChats.Any(c => c.Channel == ChatChannel.Spectator),
                        "생존자에게 탈락자 [관전] 채팅 비노출 격리 확인");
                    AssertCheck(!_receivedVoiceFrames.Any(v => v.Packet.Channel == VoiceChannelKind.SpectatorOnly),
                        "생존자에게 탈락자 [관전] 음성 수신 0건 격리 확인");
                }

                if (s4Role == RoleId.Doctor)
                {
                    AssertCheck(_privateNightResults.Count >= 2 && _privateNightResults[0].Result.Outcome == NightActionOutcome.Blocked,
                        "R1 하프 물범: Blocked");
                    AssertCheck(_privateNightResults.Count >= 2 && _privateNightResults[1].Result.SavedFromAttack,
                        "R2 하프 물범: 보호 성공");
                }
                else if (s4Role == RoleId.Insane)
                {
                    AssertCheck(_privateNightResults.Count >= 2 && _privateNightResults[1].Result.Outcome == NightActionOutcome.Blocked,
                        "R2 점박이 물범 Blocker 피격 시 Blocked 수신");
                }
                else if (s4Role == RoleId.Investigator)
                {
                    AssertCheck(_privateNightResults.Count >= 2 && _privateNightResults[0].Result.TrackedVisitedPlayerId is null,
                        "R1 바이칼 물범: 방해받은 의사 추적 → null");
                    AssertCheck(_privateNightResults.Count >= 2 && _privateNightResults[1].Result.TrackedVisitedPlayerId == policeId,
                        "R2 바이칼 물범: 범고래 방문 대상 정확 추적");
                }

                break;

            case "S5_DayVoteTieAndCitizenWin":
                var s5MafiaId = GetPeerIdForPlannedRole(RoleId.Mafia);
                var s5PoliceId = GetPeerIdForPlannedRole(RoleId.Police);
                var s5Role = GetMyPlannedTrueRole();
                AssertCheck(_s5RealFiveMinTimerVerified, "낮 토론 실전 05:00(MM:SS) 타이머 표시 확인");
                AssertCheck(_s5HotMicCutoffToastTriggered, "밤→낮 전환 시 Hot-Mic 1초 보호 트리거 확인");
                if (s5Role != RoleId.Police)
                {
                    var gotDayPublicVoice = _receivedVoiceFrames.Any(v =>
                        v.Phase == GamePhase.DayDiscussion &&
                        v.Packet.SenderPeerId == s5PoliceId &&
                        v.Packet.Channel == VoiceChannelKind.Public);
                    var sawCyanRing = _observedSpeakingRings.Contains((GamePhase.DayDiscussion, s5PoliceId, VoiceChannelKind.Public));
                    AssertCheck(gotDayPublicVoice && sawCyanRing,
                        "낮 생존자(Police) Public 음성 수신 및 시안 발화 링 표시 확인");
                }
                AssertCheck(_s5EarlyVoteSkipTriggeredVerified && _s5MaxEarlyVoteSkipCount >= 3,
                    "낮 토론 생존자 과반(3/3) '투표 바로 시작' 동의로 즉시 DayVote 전환 확인");
                AssertCheck(_publicDayVoteReports.Count >= 2 && _publicDayVoteReports[0].Report.IsTie,
                    "R1 낮 투표 동률 부결");
                AssertCheck(_publicDayVoteReports.Count >= 2 && _publicDayVoteReports[1].Report.EliminatedPlayerId == s5MafiaId,
                    "R2 낮 재투표 범고래 처형");
                AssertCheck(
                    lastResult is not null &&
                    lastResult.Outcome == GameOutcome.CitizenWin &&
                    lastResult.RevealedRoles.Count == 5,
                    "시민 승리 및 Result 전체 5인 TrueRole 플립 공개");
                break;

            case "S6_PredatorWinAndRestart":
                var s6Role = GetMyPlannedTrueRole();
                if (s6Role is RoleId.Citizen or RoleId.Doctor)
                {
                    AssertCheck(_receivedChats.Count(c => c.Channel == ChatChannel.Spectator) >= 2,
                        "탈락자 2인(시민·의사) 간 [관전] 채널 양방향 통신 확인");
                    AssertCheck(_receivedVoiceFrames.Any(v => v.Packet.Channel == VoiceChannelKind.SpectatorOnly),
                        "탈락자 2인(시민·의사) 간 [관전] 음성 채널 양방향 수신 확인");
                }
                else
                {
                    AssertCheck(!_receivedChats.Any(c => c.Channel == ChatChannel.Spectator),
                        "생존자에게 2인 [관전] 채팅 비노출 격리 확인");
                    AssertCheck(!_receivedVoiceFrames.Any(v => v.Packet.Channel == VoiceChannelKind.SpectatorOnly),
                        "생존자에게 2인 [관전] 음성 수신 0건 격리 확인");
                }

                AssertCheck(
                    lastResult is not null &&
                    lastResult.Outcome == GameOutcome.PredatorWin &&
                    lastResult.RevealedRoles.Count == 5,
                    "1판째 포식자 승리(PredatorWin) 및 전체 TrueRole 공개");
                AssertCheck(_returnedToLobbyAfterResult && _lobbyResetVerified,
                    "로비 복귀 후 상태 초기화 및 전원 생존 복구 확인");
                AssertCheck(_lobbyLogResetVerified,
                    "로비 복귀 시 NightLogView 1판째 결과 로그 초기화 확인");
                AssertCheck(_match2Started && _assignedRolesHistory.Count >= 2 && _securityBridge?.LastGameResult is null,
                    "2판째 정상 시작 및 보안 초기화 유지");
                AssertCheck(_match2FeedDefaultCollapsedVerified,
                    "2판째 진입 시 우측 사건 피드(NightLogView) 기본 접힘 유지");
                AssertCheck(_match2LogResetVerified,
                    "2판째 시작 시 1판째 결과·직업 공개 로그 잔존 0건 확인");
                break;
        }

        report.Passed = report.Failures.Count == 0 && report.SecrecyViolations.Count == 0;
        return report;
    }

    private void WriteReport(PeerVerificationReport report)
    {
        if (string.IsNullOrWhiteSpace(_config.LogDir))
        {
            return;
        }

        Directory.CreateDirectory(_config.LogDir);
        var fileName = $"peer_slot{_config.Slot}_{_config.Role}.json";
        var fullPath = Path.Combine(_config.LogDir, fileName);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(fullPath, json);
        GD.Print($"[AutoPlay] Wrote report: {fullPath} (Passed={report.Passed})");
    }

    private bool HasCompletedS1ThemeCycle()
    {
        var aquariumIdx = _observedThemes.IndexOf(SealThemeFactory.AquariumThemeId);
        if (aquariumIdx < 0)
        {
            return false;
        }

        for (var i = aquariumIdx + 1; i < _observedThemes.Count; i++)
        {
            if (string.Equals(_observedThemes[i], SealThemeFactory.ArcticThemeId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasCompletedS1TimerCycle()
    {
        var fastIdx = _observedTimerPresets.IndexOf(MatchTimerPreset.Fast);
        if (fastIdx < 0)
        {
            return false;
        }

        for (var i = fastIdx + 1; i < _observedTimerPresets.Count; i++)
        {
            if (_observedTimerPresets[i] == MatchTimerPreset.Standard)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasCompletedS1VoiceToggleCycle()
    {
        var offIdx = _observedNightPredatorVoiceStates.IndexOf(false);
        if (offIdx < 0)
        {
            return false;
        }

        for (var i = offIdx + 1; i < _observedNightPredatorVoiceStates.Count; i++)
        {
            if (_observedNightPredatorVoiceStates[i])
            {
                return true;
            }
        }

        return false;
    }

    private async Task SendSyntheticVoiceBurstAsync(int frames, float intervalSeconds, float toneHz)
    {
        if (_voiceManager is null)
        {
            return;
        }

        for (var i = 0; i < frames; i++)
        {
            if (!CanContinue())
            {
                return;
            }

            _voiceManager.InjectSyntheticVoiceFrameForAutoPlay(toneHz);
            if (i < frames - 1)
            {
                await WaitSecondsAsync(intervalSeconds);
            }
        }
    }

    private List<LobbyPlayerInfo> GetSortedPublicPlayers() =>
        _securityBridge is null
            ? new List<LobbyPlayerInfo>()
            : _securityBridge.PublicPlayers.Values.OrderBy(p => p.PeerId).ToList();

    private RoleId GetMyPlannedTrueRole()
    {
        var sorted = GetSortedPublicPlayers();
        var myPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var myIndex = sorted.FindIndex(p => p.PeerId == myPeerId);
        if (myIndex < 0 || myIndex >= _expectedSeedPlan.Count)
        {
            return RoleId.Citizen;
        }

        return _expectedSeedPlan[myIndex].TrueRole;
    }

    private long GetPeerIdForPlannedRole(RoleId role)
    {
        var sorted = GetSortedPublicPlayers();
        for (var i = 0; i < _expectedSeedPlan.Count && i < sorted.Count; i++)
        {
            if (_expectedSeedPlan[i].TrueRole == role)
            {
                return sorted[i].PeerId;
            }
        }

        return SessionSecurityBridge.HostPeerId;
    }

    private bool IsLocalPlayerAlive() =>
        _securityBridge is not null &&
        _securityBridge.PublicPlayers.TryGetValue(_securityBridge.LocalPeerId, out var info) &&
        info.IsAlive;

    private void CaptureFallbackScreenshotIfEnabled(string tag)
    {
        if (string.IsNullOrWhiteSpace(_config.ScreenshotDir) || !IsInsideTree())
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_config.ScreenshotDir);
            var img = GetViewport()?.GetTexture()?.GetImage();
            if (img is not null)
            {
                var path = Path.Combine(_config.ScreenshotDir, $"slot{_config.Slot}_{tag}.png");
                img.SavePng(path);
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[AutoPlay] Screenshot fallback failed: {ex.Message}");
        }
    }

    private void SignalReadyFlagOnce()
    {
        if (_readyFlagWritten)
        {
            return;
        }

        _readyFlagWritten = true;
        WriteFlagFile($"ready_slot_{_config.Slot}.flag");
    }

    private void WriteFlagFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(_config.LogDir))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_config.LogDir);
            File.WriteAllText(Path.Combine(_config.LogDir, fileName), "ok");
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[AutoPlay] Failed to write flag {fileName}: {ex.Message}");
        }
    }

    private async Task WaitForFlagFileAsync(string fileName, float timeoutSeconds)
    {
        if (string.IsNullOrWhiteSpace(_config.LogDir))
        {
            return;
        }

        var flagPath = Path.Combine(_config.LogDir, fileName);
        var elapsed = 0f;
        while (IsInsideTree() && elapsed < timeoutSeconds)
        {
            if (File.Exists(flagPath))
            {
                return;
            }

            await WaitSecondsAsync(0.06f);
            elapsed += 0.06f;
        }
    }

    private async Task WaitProcessFramesAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!IsInsideTree())
            {
                return;
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private bool CanContinue() => !_finished && IsInsideTree();

    private async Task WaitSecondsAsync(float seconds)
    {
        if (!IsInsideTree())
        {
            return;
        }

        var timer = GetTree().CreateTimer(MathF.Max(0.05f, seconds));
        await ToSignal(timer, SceneTreeTimer.SignalName.Timeout);
    }

    private static ScenarioConfig ParseArgs(string[] userArgs)
    {
        var role = "client";
        var slot = 0;
        var port = 17700;
        var scenario = "S1_LobbyAndTheme";
        var requestedSeed = 1001;
        var players = 5;
        var logDir = string.Empty;
        var screenshotDir = string.Empty;

        foreach (var arg in userArgs)
        {
            if (arg.StartsWith("--role=", StringComparison.OrdinalIgnoreCase))
            {
                role = arg["--role=".Length..].Trim();
            }
            else if (arg.StartsWith("--slot=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--slot=".Length..], out var parsedSlot))
            {
                slot = parsedSlot;
            }
            else if (arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--port=".Length..], out var parsedPort))
            {
                port = parsedPort;
            }
            else if (arg.StartsWith("--scenario=", StringComparison.OrdinalIgnoreCase))
            {
                scenario = arg["--scenario=".Length..].Trim();
            }
            else if (arg.StartsWith("--seed=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--seed=".Length..], out var parsedSeed))
            {
                requestedSeed = parsedSeed;
            }
            else if (arg.StartsWith("--players=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--players=".Length..], out var parsedPlayers))
            {
                players = parsedPlayers;
            }
            else if (arg.StartsWith("--log-dir=", StringComparison.OrdinalIgnoreCase))
            {
                logDir = arg["--log-dir=".Length..].Trim().Trim('"');
            }
            else if (arg.StartsWith("--screenshot-dir=", StringComparison.OrdinalIgnoreCase))
            {
                screenshotDir = arg["--screenshot-dir=".Length..].Trim().Trim('"');
            }
        }

        var effectiveSeed = ResolveEffectiveSeed(scenario, players, requestedSeed);

        return new ScenarioConfig
        {
            Role = role,
            Slot = slot,
            Port = port,
            Scenario = scenario,
            RequestedSeed = requestedSeed,
            EffectiveSeed = effectiveSeed,
            ExpectedPlayers = players,
            LogDir = logDir,
            ScreenshotDir = screenshotDir
        };
    }

    private static int ResolveEffectiveSeed(string scenario, int playerCount, int requestedSeed)
    {
        if (!RolePresetTable.IsSupportedPlayerCount(playerCount))
        {
            return requestedSeed;
        }

        var dummyIds = Enumerable.Range(0, playerCount).Select(i => (long)i).ToArray();
        var startSeed = requestedSeed == 0 ? 1 : requestedSeed;

        for (var candidate = startSeed; candidate < startSeed + 500; candidate++)
        {
            var assigned = RolePresetTable.AssignRoles(dummyIds, candidate);
            var insaneIndex = -1;
            PlayerRoleState? insane = null;
            for (var i = 0; i < assigned.Count; i++)
            {
                if (assigned[i].TrueRole == RoleId.Insane)
                {
                    insaneIndex = i;
                    insane = assigned[i];
                    break;
                }
            }

            if (insane is null)
            {
                continue;
            }

            var matches = scenario switch
            {
                "S2_SecrecyAndInsane" => insaneIndex > 0 && insane.DisplayRole == RoleId.Investigator,
                "S3_NightProtectAndDistort" => insane.DisplayRole == RoleId.Police,
                "S4_Blocker7Players" => insane.DisplayRole == RoleId.Police,
                _ => true
            };

            if (matches)
            {
                return candidate;
            }
        }

        return startSeed;
    }
}
