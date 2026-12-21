using System;
using System.Collections.Generic;
using System.Linq;
using Game.Domain;
using Game.Theme;
using Godot;

namespace Game.Network;

/// <summary>
/// Host(Peer ID 1) 권한의 게임 진행 상태 머신.
/// - 상태 전이: Lobby → RoleAssign → Night → DayDiscussion → DayVote → Result (→ Lobby)
/// - 라운드 타이머 관리 및 브로드캐스트
/// - NightActionResolver / DayVoteResolver / WinConditionEvaluator 연동
/// - UI 노드를 직접 참조하지 않고 C# 이벤트와 SessionSecurityBridge로 상태를 전파한다.
/// </summary>
[GlobalClass]
public partial class GameStateMachine : Node
{
    [Export]
    public SessionSecurityBridge? SecurityBridge { get; set; }

    [Export]
    public ThemeManager? ThemeManager { get; set; }

    [ExportGroup("Phase Durations (Seconds)")]
    [Export]
    public float RoleAssignDurationSeconds { get; set; } = MatchTimerConfig.DefaultRoleAssignSeconds;

    [Export]
    public float NightDurationSeconds { get; set; } = MatchTimerConfig.DefaultNightSeconds;

    [Export]
    public float DayDiscussionDurationSeconds { get; set; } = MatchTimerConfig.DefaultDayDiscussionSeconds;

    [Export]
    public float DayVoteDurationSeconds { get; set; } = MatchTimerConfig.DefaultDayVoteSeconds;

    [Export]
    public float ResultDurationSeconds { get; set; } = MatchTimerConfig.DefaultResultSeconds;

    [ExportGroup("Session Settings")]
    [Export]
    public float TimerBroadcastIntervalSeconds { get; set; } = 0.5f;

    [Export]
    public bool AutoAdvanceWhenAllSubmitted { get; set; } = true;

    /// <summary>
    /// 0이면 비결정론적 난수(SystemRandom), 0이 아닌 값이면 해당 시드로 역할 배정·왜곡·다수 범고래 동률 처리를 재현한다.
    /// </summary>
    [Export]
    public int RandomSeed { get; set; } = 0;

    private readonly DayVoteResolver _dayVoteResolver = new();
    private readonly WinConditionEvaluator _winConditionEvaluator = new();
    private IRandom _random = new SystemRandom();
    private NightActionResolver _nightActionResolver = new();

    private float _timerBroadcastAccumulator;
    private bool _isResolvingTransition;
    private CustomRoleSetup? _hostCustomRoleSetup;
    private (float RoleAssign, float Night, float DayDiscussion, float DayVote, float Result)? _autoPlayDurationOverride;

    public MatchTimerConfig CurrentTimerConfig { get; private set; } = MatchTimerConfig.Standard;
    public VoiceRoomSettings CurrentVoiceSettings { get; private set; } = VoiceRoomSettings.Default;
    public GamePhase CurrentPhase { get; private set; } = GamePhase.Lobby;
    public int CurrentRound { get; private set; }
    public float RemainingPhaseSeconds { get; private set; }

    public bool IsHostAuthority =>
        SecurityBridge is not null && SecurityBridge.IsHostAuthority;

    public event Action<GamePhase, int, float>? OnStateChanged;
    public event Action<string>? OnErrorMessage;

    public override void _Ready()
    {
        if (Multiplayer is not null)
        {
            Multiplayer.PeerConnected += HandlePeerConnected;
            Multiplayer.PeerDisconnected += HandlePeerDisconnected;
        }

        if (SecurityBridge is not null)
        {
            SecurityBridge.OnPhaseChanged += HandleBridgePhaseChanged;
            SecurityBridge.OnTimerUpdated += HandleBridgeTimerUpdated;
            SecurityBridge.OnTimerConfigUpdated += HandleBridgeTimerConfigUpdated;
            SecurityBridge.OnVoiceSettingsUpdated += HandleBridgeVoiceSettingsUpdated;
            SecurityBridge.OnHostNightActionReceived += HandleHostNightActionReceived;
            SecurityBridge.OnHostDayVoteReceived += HandleHostDayVoteReceived;
            SecurityBridge.OnHostEarlyVoteSkipUpdated += HandleHostEarlyVoteSkipUpdated;
            SecurityBridge.OnThemeSyncReceived += HandleThemeSyncReceived;
        }

        if (ThemeManager is not null)
        {
            ThemeManager.OnThemeChanged += HandleLocalThemeChanged;
        }
    }

    public override void _ExitTree()
    {
        if (Multiplayer is not null)
        {
            Multiplayer.PeerConnected -= HandlePeerConnected;
            Multiplayer.PeerDisconnected -= HandlePeerDisconnected;
        }

        if (SecurityBridge is not null)
        {
            SecurityBridge.OnPhaseChanged -= HandleBridgePhaseChanged;
            SecurityBridge.OnTimerUpdated -= HandleBridgeTimerUpdated;
            SecurityBridge.OnTimerConfigUpdated -= HandleBridgeTimerConfigUpdated;
            SecurityBridge.OnVoiceSettingsUpdated -= HandleBridgeVoiceSettingsUpdated;
            SecurityBridge.OnHostNightActionReceived -= HandleHostNightActionReceived;
            SecurityBridge.OnHostDayVoteReceived -= HandleHostDayVoteReceived;
            SecurityBridge.OnHostEarlyVoteSkipUpdated -= HandleHostEarlyVoteSkipUpdated;
            SecurityBridge.OnThemeSyncReceived -= HandleThemeSyncReceived;
        }

        if (ThemeManager is not null)
        {
            ThemeManager.OnThemeChanged -= HandleLocalThemeChanged;
        }
    }

    public override void _Process(double delta)
    {
        if (!IsHostAuthority || CurrentPhase == GamePhase.Lobby || _isResolvingTransition)
        {
            return;
        }

        var dt = (float)delta;
        RemainingPhaseSeconds = MathF.Max(0f, RemainingPhaseSeconds - dt);
        _timerBroadcastAccumulator += dt;

        if (_timerBroadcastAccumulator >= MathF.Max(0.1f, TimerBroadcastIntervalSeconds))
        {
            _timerBroadcastAccumulator = 0f;
            SecurityBridge!.HostBroadcastTimer(RemainingPhaseSeconds);
        }

        if (RemainingPhaseSeconds <= 0f)
        {
            AdvancePhaseOnTimeout();
        }
    }

    #region Host Commands

    /// <summary>
    /// Host(Peer ID 1)가 로비에서 경기를 시작한다. (권장 인원 5~12인 검증)
    /// </summary>
    public bool HostStartGame()
    {
        if (!IsHostAuthority || SecurityBridge is null)
        {
            OnErrorMessage?.Invoke("Host 권한에서만 게임을 시작할 수 있습니다.");
            return false;
        }

        if (CurrentPhase != GamePhase.Lobby)
        {
            OnErrorMessage?.Invoke("로비 상태에서만 새 경기를 시작할 수 있습니다.");
            return false;
        }

        var peerIds = CollectConnectedPeerIds();
        if (!RolePresetTable.IsSupportedPlayerCount(peerIds.Count))
        {
            OnErrorMessage?.Invoke(
                $"게임 시작 인원은 {RolePresetTable.MinPlayers}명~{RolePresetTable.MaxPlayers}명이어야 합니다. (현재 {peerIds.Count}명)");
            return false;
        }

        foreach (var peerId in peerIds)
        {
            if (!SecurityBridge.PublicPlayers.ContainsKey(peerId))
            {
                SecurityBridge.HostRegisterOrUpdatePlayer(peerId, $"Player {peerId}", isAlive: true);
            }
        }

        _random = RandomSeed == 0 ? new SystemRandom() : new SystemRandom(RandomSeed);
        _nightActionResolver = new NightActionResolver(_random);

        var assignedRoles = _hostCustomRoleSetup is not null
            ? AssignWithCustomSetup(peerIds)
            : RolePresetTable.AssignRoles(peerIds, _random);

        if (assignedRoles is null)
        {
            return false;
        }

        SecurityBridge.HostStoreAndDispatchRoles(assignedRoles);

        if (ThemeManager?.CurrentTheme is not null &&
            !string.IsNullOrWhiteSpace(ThemeManager.CurrentTheme.ThemeId))
        {
            SecurityBridge.HostBroadcastThemeId(ThemeManager.CurrentTheme.ThemeId);
        }

        CurrentRound = 1;
        TransitionToPhase(GamePhase.RoleAssign, GetEffectiveRoleAssignSeconds());
        return true;
    }

    /// <summary>
    /// Host가 로비에서 경기 시간 프리셋(표준 5분/2분, 빠름, 테스트)을 적용하고 모든 클라이언트에 동기화한다.
    /// </summary>
    public void HostApplyTimerPreset(MatchTimerPreset preset)
    {
        HostSetTimerConfig(MatchTimerConfig.FromPreset(preset));
    }

    public void HostAdjustDayDiscussionSeconds(int deltaSeconds)
    {
        HostSetTimerConfig(CurrentTimerConfig.AdjustDayDiscussion(deltaSeconds));
    }

    public void HostAdjustNightSeconds(int deltaSeconds)
    {
        HostSetTimerConfig(CurrentTimerConfig.AdjustNight(deltaSeconds));
    }

    public void HostAdjustDayVoteSeconds(int deltaSeconds)
    {
        HostSetTimerConfig(CurrentTimerConfig.AdjustDayVote(deltaSeconds));
    }

    public void HostSetTimerConfig(MatchTimerConfig config)
    {
        if (!IsHostAuthority || SecurityBridge is null || CurrentPhase != GamePhase.Lobby)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(config);
        var clamped = config.ClampToValidRange();
        CurrentTimerConfig = clamped;
        SyncExportDurationsFromConfig(clamped);
        SecurityBridge.HostBroadcastTimerConfig(clamped);
    }

    /// <summary>
    /// Host가 로비에서 '야간 포식자 음성 밀담' 허용 여부(기본 ON)를 전환하고 전체 클라이언트에 동기화한다.
    /// </summary>
    public void HostSetAllowNightPredatorVoice(bool allow)
    {
        if (!IsHostAuthority || SecurityBridge is null || CurrentPhase != GamePhase.Lobby)
        {
            return;
        }

        CurrentVoiceSettings = new VoiceRoomSettings(allow);
        SecurityBridge.HostBroadcastVoiceSettings(CurrentVoiceSettings);
    }

    /// <summary>
    /// E2E 자동화(--autoplay) 전용 런타임 페이즈 시간 오버라이드.
    /// 로비에 표시되는 실전 기본값(CurrentTimerConfig = 표준 5:00/2:00)은 유지하면서 실제 E2E 진행 시간만 단축한다.
    /// </summary>
    public void SetAutoPlayRuntimeDurations(
        float roleAssignSeconds,
        float nightSeconds,
        float dayDiscussionSeconds,
        float dayVoteSeconds,
        float resultSeconds)
    {
        _autoPlayDurationOverride = (roleAssignSeconds, nightSeconds, dayDiscussionSeconds, dayVoteSeconds, resultSeconds);
    }

    public void ClearAutoPlayRuntimeDurations()
    {
        _autoPlayDurationOverride = null;
    }

    private void SyncExportDurationsFromConfig(MatchTimerConfig config)
    {
        RoleAssignDurationSeconds = config.RoleAssignSeconds;
        NightDurationSeconds = config.NightSeconds;
        DayDiscussionDurationSeconds = config.DayDiscussionSeconds;
        DayVoteDurationSeconds = config.DayVoteSeconds;
        ResultDurationSeconds = config.ResultSeconds;
    }

    private float GetEffectiveRoleAssignSeconds() =>
        _autoPlayDurationOverride?.RoleAssign ?? CurrentTimerConfig.RoleAssignSeconds;

    private float GetEffectiveNightSeconds() =>
        _autoPlayDurationOverride?.Night ?? CurrentTimerConfig.NightSeconds;

    private float GetEffectiveDayDiscussionSeconds() =>
        _autoPlayDurationOverride?.DayDiscussion ?? CurrentTimerConfig.DayDiscussionSeconds;

    private float GetEffectiveDayVoteSeconds() =>
        _autoPlayDurationOverride?.DayVote ?? CurrentTimerConfig.DayVoteSeconds;

    private float GetEffectiveResultSeconds() =>
        _autoPlayDurationOverride?.Result ?? CurrentTimerConfig.ResultSeconds;

    /// <summary>
    /// 현재 로비의 커스텀 역할 설정을 반환한다. 방장이 수동 편집하지 않았다면 현재 인원(5~12인 보정)의 기본 프리셋을 반환한다.
    /// </summary>
    public CustomRoleSetup GetEffectiveRoleSetup()
    {
        if (_hostCustomRoleSetup is not null)
        {
            return _hostCustomRoleSetup;
        }

        var count = CollectConnectedPeerIds().Count;
        var presetSize = Math.Clamp(count, RolePresetTable.MinPlayers, RolePresetTable.MaxPlayers);
        return CustomRoleSetup.FromPreset(presetSize);
    }

    /// <summary>
    /// 현재 접속 인원 대비 로비 역할 설정의 유효성을 검사한다.
    /// </summary>
    public RoleSetupValidationResult ValidateCurrentRoleSetup()
    {
        var count = SecurityBridge is null || !SecurityBridge.HasActiveMultiplayerPeer
            ? 0
            : IsHostAuthority
                ? CollectConnectedPeerIds().Count
                : SecurityBridge.PublicPlayers.Count;
        var setup = SecurityBridge is not null && !IsHostAuthority
            ? SecurityBridge.CurrentRoleSetup
            : GetEffectiveRoleSetup();
        return RoleSetupValidator.Validate(setup, count);
    }

    /// <summary>
    /// Host가 로비에서 특정 역할 수량을 가감한다.
    /// </summary>
    public void HostAdjustRoleCount(RoleId role, int delta)
    {
        if (!IsHostAuthority || SecurityBridge is null || CurrentPhase != GamePhase.Lobby)
        {
            return;
        }

        var baseSetup = GetEffectiveRoleSetup();
        _hostCustomRoleSetup = baseSetup.AdjustCount(role, delta);
        SecurityBridge.HostBroadcastRoleSetup(_hostCustomRoleSetup);
    }

    /// <summary>
    /// Host가 로비에서 커스텀 역할 수량 전체를 직접 지정한다.
    /// </summary>
    public void HostSetRoleSetup(CustomRoleSetup setup)
    {
        if (!IsHostAuthority || SecurityBridge is null || CurrentPhase != GamePhase.Lobby)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(setup);
        _hostCustomRoleSetup = setup;
        SecurityBridge.HostBroadcastRoleSetup(_hostCustomRoleSetup);
    }

    /// <summary>
    /// Host가 커스텀 편집을 초기화하고 현재 접속 인원(5~12인 보정)의 기본 권장 프리셋으로 자동 채운다.
    /// </summary>
    public void HostApplyDefaultPresetForCurrentPlayers()
    {
        if (!IsHostAuthority || SecurityBridge is null || CurrentPhase != GamePhase.Lobby)
        {
            return;
        }

        _hostCustomRoleSetup = null;
        SecurityBridge.HostBroadcastRoleSetup(GetEffectiveRoleSetup());
    }

    private IReadOnlyList<PlayerRoleState>? AssignWithCustomSetup(IReadOnlyList<long> peerIds)
    {
        var validation = RoleSetupValidator.Validate(_hostCustomRoleSetup!, peerIds.Count);
        if (!validation.IsValid)
        {
            OnErrorMessage?.Invoke(string.Join(" / ", validation.Messages));
            return null;
        }

        return RolePresetTable.AssignRoles(peerIds, _hostCustomRoleSetup!, _random);
    }

    /// <summary>
    /// Host가 낮 토론 페이즈를 조기 종료하고 투표 페이즈로 전환한다.
    /// </summary>
    public void HostSkipDiscussion()
    {
        if (!IsHostAuthority || CurrentPhase != GamePhase.DayDiscussion)
        {
            return;
        }

        EnterDayVotePhase();
    }

    /// <summary>
    /// Host가 결과 화면 또는 진행 중 경기를 종료하고 로비로 복귀시킨다.
    /// </summary>
    public void HostReturnToLobby()
    {
        if (!IsHostAuthority || SecurityBridge is null)
        {
            return;
        }

        SecurityBridge.HostResetMatch();
        CurrentRound = 0;
        TransitionToPhase(GamePhase.Lobby, 0f);
    }

    #endregion

    #region Phase Transitions (Host Authority Only)

    private void AdvancePhaseOnTimeout()
    {
        if (_isResolvingTransition || !IsHostAuthority)
        {
            return;
        }

        _isResolvingTransition = true;
        try
        {
            switch (CurrentPhase)
            {
                case GamePhase.RoleAssign:
                    EnterNightPhase();
                    break;

                case GamePhase.Night:
                    ResolveNightAndAdvance();
                    break;

                case GamePhase.DayDiscussion:
                    EnterDayVotePhase();
                    break;

                case GamePhase.DayVote:
                    ResolveDayVoteAndAdvance();
                    break;

                case GamePhase.Result:
                    HostReturnToLobby();
                    break;
            }
        }
        finally
        {
            _isResolvingTransition = false;
        }
    }

    private void EnterNightPhase()
    {
        SecurityBridge!.HostClearPendingNightActions();
        TransitionToPhase(GamePhase.Night, GetEffectiveNightSeconds());
        SecurityBridge.HostClearEarlyVoteSkips();
    }

    private void ResolveNightAndAdvance()
    {
        var roleStates = SecurityBridge!.HostGetRoleStatesSnapshot();
        var submittedActions = SecurityBridge.HostConsumePendingNightActions();

        var resolution = _nightActionResolver.Resolve(roleStates, submittedActions);
        SecurityBridge.HostDispatchNightResolution(resolution);

        var winResult = _winConditionEvaluator.Evaluate(resolution.UpdatedPlayers.Values);
        if (winResult.IsGameOver)
        {
            EnterResultPhase(winResult);
            return;
        }

        TransitionToPhase(GamePhase.DayDiscussion, GetEffectiveDayDiscussionSeconds());
        SecurityBridge.HostClearEarlyVoteSkips();
    }

    private void EnterDayVotePhase()
    {
        SecurityBridge!.HostClearPendingDayVotes();
        TransitionToPhase(GamePhase.DayVote, GetEffectiveDayVoteSeconds());
        SecurityBridge.HostClearEarlyVoteSkips();
    }

    private void ResolveDayVoteAndAdvance()
    {
        var roleStates = SecurityBridge!.HostGetRoleStatesSnapshot();
        var submittedVotes = SecurityBridge.HostConsumePendingDayVotes();

        var voteResult = _dayVoteResolver.Resolve(roleStates, submittedVotes);
        SecurityBridge.HostBroadcastDayVoteReport(voteResult);

        var winResult = _winConditionEvaluator.Evaluate(voteResult.UpdatedPlayers.Values);
        if (winResult.IsGameOver)
        {
            EnterResultPhase(winResult);
            return;
        }

        CurrentRound++;
        EnterNightPhase();
    }

    private void EnterResultPhase(WinConditionResult winResult)
    {
        SecurityBridge!.HostBroadcastGameResult(winResult);
        TransitionToPhase(GamePhase.Result, GetEffectiveResultSeconds());
        SecurityBridge.HostClearEarlyVoteSkips();
    }

    private void TransitionToPhase(GamePhase nextPhase, float durationSeconds)
    {
        CurrentPhase = nextPhase;
        RemainingPhaseSeconds = MathF.Max(0f, durationSeconds);
        _timerBroadcastAccumulator = 0f;

        SecurityBridge!.HostBroadcastPhase(CurrentPhase, CurrentRound, RemainingPhaseSeconds);
    }

    #endregion

    #region Event Handlers

    private void HandlePeerConnected(long peerId)
    {
        if (!IsHostAuthority || SecurityBridge is null)
        {
            return;
        }

        if (CurrentPhase == GamePhase.Lobby)
        {
            SecurityBridge.HostRegisterOrUpdatePlayer(peerId, $"Player {peerId}", isAlive: true);
            SecurityBridge.HostBroadcastPlayers();
            SecurityBridge.HostBroadcastRoleSetup(GetEffectiveRoleSetup());
            SecurityBridge.HostBroadcastTimerConfig(CurrentTimerConfig);
            SecurityBridge.HostBroadcastVoiceSettings(CurrentVoiceSettings);
        }

        if (ThemeManager?.CurrentTheme is not null &&
            !string.IsNullOrWhiteSpace(ThemeManager.CurrentTheme.ThemeId))
        {
            SecurityBridge.HostBroadcastThemeId(ThemeManager.CurrentTheme.ThemeId);
        }

        SecurityBridge.HostBroadcastPhase(CurrentPhase, CurrentRound, RemainingPhaseSeconds);
    }

    private void HandlePeerDisconnected(long peerId)
    {
        if (!IsHostAuthority || SecurityBridge is null)
        {
            return;
        }

        // PeerDisconnected 콜백 시점에는 ENet 채널이 이미 닫혀 있으므로 다음 프레임에 안전하게 브로드캐스트한다.
        Callable.From(() => ProcessPeerDisconnectedDeferred(peerId)).CallDeferred();
    }

    private void ProcessPeerDisconnectedDeferred(long peerId)
    {
        if (!IsInsideTree() || !IsHostAuthority || SecurityBridge is null)
        {
            return;
        }

        if (CurrentPhase == GamePhase.Lobby)
        {
            SecurityBridge.HostRemovePlayer(peerId);
            SecurityBridge.HostBroadcastPlayers();
            SecurityBridge.HostBroadcastRoleSetup(GetEffectiveRoleSetup());
            return;
        }

        if (SecurityBridge.HostMarkPlayerDisconnected(peerId) && CurrentPhase != GamePhase.Result)
        {
            var winResult = _winConditionEvaluator.Evaluate(SecurityBridge.HostGetRoleStatesSnapshot());
            if (winResult.IsGameOver)
            {
                EnterResultPhase(winResult);
                return;
            }

            if (CurrentPhase == GamePhase.DayDiscussion)
            {
                var skipSnap = SecurityBridge.HostReevaluateAndBroadcastEarlyVoteSkip();
                if (skipSnap.ThresholdReached && !_isResolvingTransition)
                {
                    EnterDayVotePhase();
                    return;
                }
            }

            TryAutoAdvanceCurrentPhase();
        }
    }

    private void HandleHostNightActionReceived(long actorPeerId, long targetPeerId)
    {
        if (!IsHostAuthority || CurrentPhase != GamePhase.Night)
        {
            return;
        }

        TryAutoAdvanceCurrentPhase();
    }

    private void HandleHostDayVoteReceived(long voterPeerId, long? targetPeerId)
    {
        if (!IsHostAuthority || CurrentPhase != GamePhase.DayVote)
        {
            return;
        }

        TryAutoAdvanceCurrentPhase();
    }

    private void HandleHostEarlyVoteSkipUpdated(EarlyVoteSkipSnapshot snapshot)
    {
        if (!IsHostAuthority || CurrentPhase != GamePhase.DayDiscussion || _isResolvingTransition)
        {
            return;
        }

        if (snapshot.ThresholdReached)
        {
            _isResolvingTransition = true;
            try
            {
                EnterDayVotePhase();
            }
            finally
            {
                _isResolvingTransition = false;
            }
        }
    }

    private void HandleBridgeTimerConfigUpdated(MatchTimerConfig config)
    {
        CurrentTimerConfig = config;
        SyncExportDurationsFromConfig(config);
    }

    private void HandleBridgeVoiceSettingsUpdated(VoiceRoomSettings settings)
    {
        CurrentVoiceSettings = settings;
    }

    private void TryAutoAdvanceCurrentPhase()
    {
        if (!AutoAdvanceWhenAllSubmitted || !IsHostAuthority || SecurityBridge is null || _isResolvingTransition)
        {
            return;
        }

        if (CurrentPhase == GamePhase.Night && SecurityBridge.HostHaveAllNightActorsSubmitted())
        {
            AdvancePhaseOnTimeout();
        }
        else if (CurrentPhase == GamePhase.DayVote && SecurityBridge.HostHaveAllAliveVotersSubmitted())
        {
            AdvancePhaseOnTimeout();
        }
    }

    private void HandleBridgePhaseChanged(PhaseSnapshot snapshot)
    {
        CurrentPhase = snapshot.Phase;
        CurrentRound = snapshot.RoundNumber;
        RemainingPhaseSeconds = snapshot.RemainingSeconds;
        OnStateChanged?.Invoke(snapshot.Phase, snapshot.RoundNumber, snapshot.RemainingSeconds);
    }

    private void HandleBridgeTimerUpdated(float remainingSeconds)
    {
        RemainingPhaseSeconds = remainingSeconds;
    }

    private void HandleLocalThemeChanged(ThemeData theme)
    {
        if (IsHostAuthority && SecurityBridge is not null && !string.IsNullOrWhiteSpace(theme.ThemeId))
        {
            SecurityBridge.HostBroadcastThemeId(theme.ThemeId);
            SecurityBridge.HostSyncLobbyThemeMetadata(theme.ThemeId);
        }
    }

    private void HandleThemeSyncReceived(string themeId)
    {
        if (!IsHostAuthority && ThemeManager is not null)
        {
            ThemeManager.SetThemeById(themeId);
        }
    }

    private List<long> CollectConnectedPeerIds()
    {
        var peers = new HashSet<long> { SessionSecurityBridge.HostPeerId };
        if (Multiplayer is not null && Multiplayer.HasMultiplayerPeer())
        {
            foreach (var peerId in Multiplayer.GetPeers())
            {
                peers.Add(peerId);
            }
        }

        return peers.OrderBy(id => id).ToList();
    }

    #endregion
}
