using System;
using System.Collections.Generic;
using System.Linq;
using Game.Domain;
using Game.Theme;
using Godot;

namespace Game.Network;

/// <summary>
/// 보안 경계 및 RPC 전송 브리지.
/// - 실제 직업(TrueRole)을 포함한 PlayerRoleState는 오직 Host(Peer ID 1) 메모리에만 보관한다.
/// - 게임 진행 중 각 클라이언트에는 RpcId(targetPeerId, ...)를 통해 본인의 DisplayRole(ClientRoleAssignment),
///   개별 밤 결과(PrivateNightResult), 격리 채널 채팅([관전], [포식자 밀담])만 안전하게 전송한다.
/// - 전체 브로드캐스트(Rpc)는 공개 정보(플레이어 목록·스킨, 로비 역할 수량 설정, 사망자 목록, 페이즈, 타이머,
///   투표 결과, 공개 채팅, 검증된 퀵 핑/이모티콘)만 포함하며, 전체 TrueRole 목록은 오직 게임 종료(Result)에만 공개한다.
/// - UI 노드를 직접 참조하지 않고 C# 이벤트로 상태를 전파한다.
/// </summary>
[GlobalClass]
public partial class SessionSecurityBridge : Node
{
    public const long HostPeerId = 1;
    private const long NoTargetSentinel = -1L;
    private const int NoEnumSentinel = -1;
    private const int MaxVoicePayloadBytes = 2200;

    // 듀얼 전송 백엔드 (ENet 직접 연결 + 런타임 안전 Steam 릴레이)
    private readonly ENetSessionTransport _enetTransport = new();
    private readonly SteamSessionTransport _steamTransport = new();
    private ISessionTransport _activeTransport;
    private IReadOnlyList<PublicLobbyEntry> _lastPublicLobbies = Array.Empty<PublicLobbyEntry>();
    private string? _pendingHostDisplayName;
    private int _pendingHostSkinId = SealSkinCatalog.DefaultSkinId;
    private bool _transportsInitialized;

    // Host(Peer ID 1) 전용 비공개 메모리 — 게임 진행 중 절대 브로드캐스트하지 않는다.
    private readonly Dictionary<long, PlayerRoleState> _hostRoleStates = new();
    private readonly Dictionary<long, NightAction> _hostPendingNightActions = new();
    private readonly Dictionary<long, DayVote> _hostPendingDayVotes = new();
    private readonly HashSet<long> _hostEarlyVoteSkipPeers = new();
    private double _nightToDayTransitionSeconds = -1000.0;

    // 모든 피어에 동기화되는 공개 플레이어 정보 (TrueRole/DisplayRole 미포함)
    private readonly Dictionary<long, LobbyPlayerInfo> _publicPlayers = new();

    public SessionSecurityBridge()
    {
        _activeTransport = _enetTransport;
    }

    /// <summary>현재 선택된 전송 백엔드 (ENet 직접 연결 또는 Steam 릴레이).</summary>
    public NetworkBackendKind SelectedBackendKind => _activeTransport.BackendKind;

    /// <summary>GodotSteam 런타임 및 SteamMultiplayerPeer가 현재 가용한지 여부.</summary>
    public bool IsSteamAvailable => _steamTransport.IsAvailable;

    /// <summary>Steam 런타임 가용 여부 또는 미가용 사유(한국어).</summary>
    public string SteamAvailabilityStatusText => _steamTransport.AvailabilityStatusText;

    /// <summary>Steam 로그인 사용자의 페르소나 닉네임 (미가용 시 빈 문자열).</summary>
    public string SteamLocalPersonaName => _steamTransport.LocalPersonaName;

    /// <summary>현재 선택된 전송 백엔드의 연결 상태 스냅샷.</summary>
    public TransportConnectionSnapshot ConnectionSnapshot => _activeTransport.ConnectionSnapshot;

    /// <summary>가장 최근 조회한 Steam 공개 로비 목록.</summary>
    public IReadOnlyList<PublicLobbyEntry> LastPublicLobbies => _lastPublicLobbies;

    /// <summary>현재 피어에 활성 네트워크 세션(ENet/Steam)의 MultiplayerPeer가 연결되어 있는지 여부.
    /// Godot 4의 기본 OfflineMultiplayerPeer는 미연결 상태로 간주한다.</summary>
    public bool HasActiveMultiplayerPeer =>
        Multiplayer is not null &&
        Multiplayer.HasMultiplayerPeer() &&
        Multiplayer.MultiplayerPeer is not null &&
        Multiplayer.MultiplayerPeer is not OfflineMultiplayerPeer;

    /// <summary>현재 노드가 Host(Server, Peer ID 1) 권한을 보유하는지 여부.</summary>
    public bool IsHostAuthority =>
        HasActiveMultiplayerPeer && Multiplayer.IsServer();

    /// <summary>현재 로컬 피어 ID (미연결 시 0).</summary>
    public long LocalPeerId =>
        HasActiveMultiplayerPeer ? Multiplayer.GetUniqueId() : 0L;

    /// <summary>로컬 클라이언트 본인이 수신한 표시 역할(DisplayRole 전용).</summary>
    public ClientRoleAssignment? LocalRoleAssignment { get; private set; }

    /// <summary>로컬 클라이언트 본인이 수신한 최신 개별 밤 결과.</summary>
    public PrivateNightResult? LastPrivateNightResult { get; private set; }

    /// <summary>가장 최근 수신한 공개 페이즈 및 타이머 상태.</summary>
    public PhaseSnapshot CurrentPhaseSnapshot { get; private set; } = new(GamePhase.Lobby, 0, 0f);

    /// <summary>가장 최근 동기화된 로비 역할 수량 설정(공개 방 설정).</summary>
    public CustomRoleSetup CurrentRoleSetup { get; private set; } = CustomRoleSetup.FromPreset(RolePresetTable.MinPlayers);

    /// <summary>가장 최근 동기화된 경기 페이즈 시간 설정(공개 방 설정, 기본값: 표준 5분/2분).</summary>
    public MatchTimerConfig CurrentTimerConfig { get; private set; } = MatchTimerConfig.Standard;

    /// <summary>가장 최근 동기화된 방 음성 규칙 설정(기본값: 야간 포식자 음성 밀담 ON).</summary>
    public VoiceRoomSettings CurrentVoiceSettings { get; private set; } = VoiceRoomSettings.Default;

    /// <summary>밤→낮 전환 직후 경과 시간(초). 1.0초 미만이면 Hot-Mic 보호 구간이다.</summary>
    public double SecondsSinceNightToDayTransition =>
        (Time.GetTicksMsec() / 1000.0) - _nightToDayTransitionSeconds;

    /// <summary>현재 밤→낮 전환 직후 1초 오발 방지(Hot-Mic Cutoff) 구간인지 여부.</summary>
    public bool IsInHotMicCutoff =>
        CurrentPhaseSnapshot.Phase is GamePhase.DayDiscussion or GamePhase.DayVote &&
        VoiceRoutingPolicy.IsInHotMicCutoffWindow(SecondsSinceNightToDayTransition);

    /// <summary>가장 최근 동기화된 낮 토론 조기 투표 동의 현황.</summary>
    public EarlyVoteSkipSnapshot CurrentEarlyVoteSkip { get; private set; } = EarlyVoteSkipSnapshot.Empty();

    /// <summary>현재 생성 또는 접속한 방의 IP 주소.</summary>
    public string ConnectedAddress { get; private set; } = "127.0.0.1";

    /// <summary>현재 생성 또는 접속한 방의 포트 번호.</summary>
    public int ConnectedPort { get; private set; } = 7777;

    /// <summary>가장 최근 수신한 공개 밤 사망자 리포트.</summary>
    public PublicNightReport? LastPublicNightReport { get; private set; }

    /// <summary>가장 최근 수신한 공개 낮 투표 리포트.</summary>
    public PublicDayVoteReport? LastPublicDayVoteReport { get; private set; }

    /// <summary>가장 최근 수신한 최종 승패 및 실제 직업 공개 리포트.</summary>
    public GameResultReport? LastGameResult { get; private set; }

    public IReadOnlyDictionary<long, LobbyPlayerInfo> PublicPlayers => _publicPlayers;

    // UI(Passive View) 및 하위 구독자용 세션 연결 이벤트
    public event Action<long, bool>? OnSessionStarted;
    public event Action? OnSessionDisconnected;
    public event Action? OnConnectionFailed;
    public event Action<TransportConnectionSnapshot>? OnTransportSnapshotChanged;
    public event Action<IReadOnlyList<PublicLobbyEntry>>? OnPublicLobbiesUpdated;
    public event Action<string>? OnTransportStatusMessage;

    // UI(Passive View) 및 하위 구독자용 공개/개별 게임 이벤트
    public event Action<ClientRoleAssignment>? OnLocalRoleAssigned;
    public event Action<PrivateNightResult>? OnLocalPrivateNightResultReceived;
    public event Action<PhaseSnapshot>? OnPhaseChanged;
    public event Action<float>? OnTimerUpdated;
    public event Action<PublicNightReport>? OnPublicNightReportReceived;
    public event Action<PublicDayVoteReport>? OnPublicDayVoteReportReceived;
    public event Action<IReadOnlyDictionary<long, int>, int>? OnLiveDayVoteTallyUpdated;
    public event Action<GameResultReport>? OnGameResultReceived;
    public event Action? OnMatchReset;
    public event Action<IReadOnlyList<LobbyPlayerInfo>>? OnPlayersUpdated;
    public event Action<CustomRoleSetup>? OnRoleSetupUpdated;
    public event Action<MatchTimerConfig>? OnTimerConfigUpdated;
    public event Action<VoiceRoomSettings>? OnVoiceSettingsUpdated;
    public event Action<VoiceFramePacket>? OnVoiceFrameReceived;
    public event Action? OnHotMicCutoffStarted;
    public event Action<EarlyVoteSkipSnapshot>? OnEarlyVoteSkipUpdated;
    public event Action<string>? OnThemeSyncReceived;
    public event Action<ChatMessagePacket>? OnChatMessageReceived;
    public event Action<QuickPingPacket>? OnQuickPingReceived;

    // Host 전용 내부 이벤트 (GameStateMachine이 제출 완료 및 조기 투표 과반 여부를 감지하는 용도)
    public event Action<long, long>? OnHostNightActionReceived;
    public event Action<long, long?>? OnHostDayVoteReceived;
    public event Action<EarlyVoteSkipSnapshot>? OnHostEarlyVoteSkipUpdated;

    public override void _Ready()
    {
        EnsureTransportsInitialized();

        if (Multiplayer is not null)
        {
            Multiplayer.ConnectedToServer += HandleConnectedToServer;
            Multiplayer.ConnectionFailed += HandleConnectionFailed;
            Multiplayer.ServerDisconnected += HandleServerDisconnected;
        }
    }

    public override void _Process(double delta)
    {
        if (!_transportsInitialized)
        {
            return;
        }

        _steamTransport.Poll();
        _enetTransport.Poll();
    }

    public override void _ExitTree()
    {
        if (Multiplayer is not null)
        {
            Multiplayer.ConnectedToServer -= HandleConnectedToServer;
            Multiplayer.ConnectionFailed -= HandleConnectionFailed;
            Multiplayer.ServerDisconnected -= HandleServerDisconnected;
        }

        DetachTransportEvents(_enetTransport);
        DetachTransportEvents(_steamTransport);
        _enetTransport.Shutdown();
        _steamTransport.DisposeSignals();
    }

    #region Dual Transport Selection & Session Helpers

    private void EnsureTransportsInitialized()
    {
        if (_transportsInitialized)
        {
            return;
        }

        _transportsInitialized = true;
        AttachTransportEvents(_enetTransport);
        AttachTransportEvents(_steamTransport);

        var isAutoPlay = HasAutoPlayCmdlineFlag();
        var steamReady = _steamTransport.InitializeRuntime(isAutoPlay);
        _activeTransport = (!isAutoPlay && steamReady) ? _steamTransport : _enetTransport;

        // Steam 클라이언트에서 친구 초대 수락(+connect_lobby <lobby_id>)으로 게임이 실행된 경우 자동 입장 처리
        if (!isAutoPlay && steamReady && SteamSessionTransport.TryGetLaunchConnectLobbyId(out var launchLobbyId))
        {
            Callable.From(() => JoinSteamByLobbyId(launchLobbyId)).CallDeferred();
        }
    }

    private static bool HasAutoPlayCmdlineFlag()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (string.Equals(arg, "--autoplay", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void AttachTransportEvents(ISessionTransport transport)
    {
        transport.OnPeerReady += HandleTransportPeerReady;
        transport.OnConnectionSnapshotChanged += HandleTransportSnapshotChanged;
        transport.OnPublicLobbiesUpdated += HandleTransportPublicLobbiesUpdated;
        transport.OnTransportError += HandleTransportError;
    }

    private void DetachTransportEvents(ISessionTransport transport)
    {
        transport.OnPeerReady -= HandleTransportPeerReady;
        transport.OnConnectionSnapshotChanged -= HandleTransportSnapshotChanged;
        transport.OnPublicLobbiesUpdated -= HandleTransportPublicLobbiesUpdated;
        transport.OnTransportError -= HandleTransportError;
    }

    /// <summary>
    /// 미연결 상태에서 전송 백엔드(ENet 직접 연결 ↔ Steam 릴레이)를 전환한다.
    /// </summary>
    public bool SelectBackend(NetworkBackendKind backend)
    {
        EnsureTransportsInitialized();
        if (HasActiveMultiplayerPeer)
        {
            return false;
        }

        _activeTransport = backend == NetworkBackendKind.SteamRelay
            ? _steamTransport
            : _enetTransport;

        OnTransportSnapshotChanged?.Invoke(_activeTransport.ConnectionSnapshot);
        return true;
    }

    /// <summary>
    /// 로컬 멀티 테스트(ENetMultiplayerPeer)용 리슨 서버를 연다.
    /// </summary>
    public Error CreateLocalHost(
        int port = 7777,
        int maxClients = RolePresetTable.MaxPlayers,
        string? hostDisplayName = null,
        int hostSkinId = SealSkinCatalog.DefaultSkinId)
    {
        EnsureTransportsInitialized();
        DisconnectSession();

        _activeTransport = _enetTransport;
        _pendingHostDisplayName = hostDisplayName;
        _pendingHostSkinId = SealSkinCatalog.IsValidDefaultSkinId(hostSkinId)
            ? hostSkinId
            : SealSkinCatalog.DefaultSkinId;

        var request = new TransportStartHostRequest(
            Port: port,
            MaxPlayers: maxClients,
            HostDisplayName: hostDisplayName ?? $"Player {HostPeerId}",
            ThemeId: "arctic",
            Visibility: RoomVisibility.CodeOnly);

        var result = _enetTransport.TryStartHost(request);
        return result.Ok ? Error.Ok : result.GodotError;
    }

    /// <summary>
    /// 로컬 멀티 테스트(ENetMultiplayerPeer)용 클라이언트로 서버에 접속한다.
    /// </summary>
    public Error JoinLocalHost(string address = "127.0.0.1", int port = 7777)
    {
        EnsureTransportsInitialized();
        DisconnectSession();

        _activeTransport = _enetTransport;
        var result = _enetTransport.TryJoinByAddress(address, port);
        return result.Ok ? Error.Ok : result.GodotError;
    }

    /// <summary>
    /// Steamworks 릴레이 방을 생성한다. (GodotSteam 미설치/미실행 시 안전하게 실패 결과 반환)
    /// </summary>
    public TransportResult CreateSteamHost(
        RoomVisibility visibility = RoomVisibility.CodeOnly,
        int maxPlayers = RolePresetTable.MaxPlayers,
        string? hostDisplayName = null,
        int hostSkinId = SealSkinCatalog.DefaultSkinId,
        string themeId = "arctic")
    {
        EnsureTransportsInitialized();
        if (!_steamTransport.IsAvailable)
        {
            return TransportResult.Failure(Error.Unavailable, _steamTransport.AvailabilityStatusText);
        }

        DisconnectSession();
        _activeTransport = _steamTransport;
        _pendingHostDisplayName = hostDisplayName;
        _pendingHostSkinId = SealSkinCatalog.IsValidDefaultSkinId(hostSkinId)
            ? hostSkinId
            : SealSkinCatalog.DefaultSkinId;

        var request = new TransportStartHostRequest(
            Port: 0,
            MaxPlayers: maxPlayers,
            HostDisplayName: hostDisplayName ?? $"Player {HostPeerId}",
            ThemeId: themeId,
            Visibility: visibility);

        return _steamTransport.TryStartHost(request);
    }

    /// <summary>
    /// 6자리 방 코드로 Steam 릴레이 방에 참가한다.
    /// </summary>
    public TransportResult JoinSteamByRoomCode(string rawRoomCode)
    {
        EnsureTransportsInitialized();
        if (!_steamTransport.IsAvailable)
        {
            return TransportResult.Failure(Error.Unavailable, _steamTransport.AvailabilityStatusText);
        }

        DisconnectSession();
        _activeTransport = _steamTransport;
        return _steamTransport.TryJoinByRoomCode(rawRoomCode);
    }

    /// <summary>
    /// 공개 로비 목록에서 선택한 Steam Lobby ID로 참가한다.
    /// </summary>
    public TransportResult JoinSteamByLobbyId(ulong lobbyId)
    {
        EnsureTransportsInitialized();
        if (!_steamTransport.IsAvailable)
        {
            return TransportResult.Failure(Error.Unavailable, _steamTransport.AvailabilityStatusText);
        }

        DisconnectSession();
        _activeTransport = _steamTransport;
        return _steamTransport.TryJoinByLobbyId(lobbyId);
    }

    public bool RequestSteamPublicLobbies()
    {
        EnsureTransportsInitialized();
        return _steamTransport.RequestPublicLobbies();
    }

    public bool TryOpenSteamFriendInviteOverlay(out string statusMessage)
    {
        EnsureTransportsInitialized();
        return _steamTransport.TryOpenFriendInviteOverlay(out statusMessage);
    }

    public void HostSyncLobbyThemeMetadata(string themeId)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var hostName = _publicPlayers.TryGetValue(HostPeerId, out var info)
            ? info.DisplayName
            : $"Player {HostPeerId}";
        _activeTransport.UpdateHostLobbyMetadata(hostName, themeId, _publicPlayers.Count);
    }

    public void DisconnectSession()
    {
        var wasConnected = HasActiveMultiplayerPeer || _activeTransport.ConnectionSnapshot.IsConnected;

        if (Multiplayer?.MultiplayerPeer is not null)
        {
            Multiplayer.MultiplayerPeer.Close();
            Multiplayer.MultiplayerPeer = null;
        }

        _enetTransport.Shutdown();
        _steamTransport.Shutdown();

        ClearAllLocalCaches();

        if (wasConnected)
        {
            OnPlayersUpdated?.Invoke(Array.Empty<LobbyPlayerInfo>());
            OnPhaseChanged?.Invoke(CurrentPhaseSnapshot);
            OnTransportSnapshotChanged?.Invoke(_activeTransport.ConnectionSnapshot);
            OnSessionDisconnected?.Invoke();
        }
    }

    private void HandleTransportPeerReady(MultiplayerPeer peer, bool isHost)
    {
        Multiplayer.MultiplayerPeer = peer;

        var snap = _activeTransport.ConnectionSnapshot;
        ConnectedAddress = string.IsNullOrWhiteSpace(snap.Address) ? "127.0.0.1" : snap.Address;
        ConnectedPort = snap.Port;

        if (!isHost)
        {
            OnTransportSnapshotChanged?.Invoke(snap);
            return;
        }

        var hostName = string.IsNullOrWhiteSpace(_pendingHostDisplayName)
            ? $"Player {HostPeerId}"
            : _pendingHostDisplayName.Trim();
        var validSkin = SealSkinCatalog.IsValidDefaultSkinId(_pendingHostSkinId)
            ? _pendingHostSkinId
            : SealSkinCatalog.DefaultSkinId;

        HostRegisterOrUpdatePlayer(HostPeerId, hostName, isAlive: true, skinId: validSkin);
        HostBroadcastPlayers();
        HostBroadcastRoleSetup(CustomRoleSetup.FromPreset(RolePresetTable.MinPlayers));
        HostBroadcastTimerConfig(CurrentTimerConfig);
        HostBroadcastVoiceSettings(CurrentVoiceSettings);
        HostBroadcastPhase(GamePhase.Lobby, 0, 0f);
        OnTransportSnapshotChanged?.Invoke(snap);
        OnSessionStarted?.Invoke(HostPeerId, true);
    }

    private void HandleTransportSnapshotChanged(TransportConnectionSnapshot snapshot)
    {
        if (snapshot.BackendKind == _activeTransport.BackendKind)
        {
            OnTransportSnapshotChanged?.Invoke(snapshot);
        }
    }

    private void HandleTransportPublicLobbiesUpdated(IReadOnlyList<PublicLobbyEntry> lobbies)
    {
        _lastPublicLobbies = lobbies;
        OnPublicLobbiesUpdated?.Invoke(lobbies);
    }

    private void HandleTransportError(string errorMessage)
    {
        OnTransportStatusMessage?.Invoke(errorMessage);
    }

    private void ClearAllLocalCaches()
    {
        _hostRoleStates.Clear();
        _hostPendingNightActions.Clear();
        _hostPendingDayVotes.Clear();
        _hostEarlyVoteSkipPeers.Clear();
        _publicPlayers.Clear();
        LocalRoleAssignment = null;
        LastPrivateNightResult = null;
        LastPublicNightReport = null;
        LastPublicDayVoteReport = null;
        LastGameResult = null;
        CurrentRoleSetup = CustomRoleSetup.FromPreset(RolePresetTable.MinPlayers);
        CurrentTimerConfig = MatchTimerConfig.Standard;
        CurrentVoiceSettings = VoiceRoomSettings.Default;
        CurrentEarlyVoteSkip = EarlyVoteSkipSnapshot.Empty();
        CurrentPhaseSnapshot = new PhaseSnapshot(GamePhase.Lobby, 0, 0f);
        _nightToDayTransitionSeconds = -1000.0;
    }

    private void HandleConnectedToServer()
    {
        OnSessionStarted?.Invoke(LocalPeerId, false);
    }

    private void HandleConnectionFailed()
    {
        if (Multiplayer?.MultiplayerPeer is not null)
        {
            Multiplayer.MultiplayerPeer.Close();
            Multiplayer.MultiplayerPeer = null;
        }

        _enetTransport.Shutdown();
        _steamTransport.Shutdown();
        ClearAllLocalCaches();
        OnTransportSnapshotChanged?.Invoke(_activeTransport.ConnectionSnapshot);
        OnConnectionFailed?.Invoke();
    }

    private void HandleServerDisconnected()
    {
        if (Multiplayer?.MultiplayerPeer is not null)
        {
            Multiplayer.MultiplayerPeer.Close();
            Multiplayer.MultiplayerPeer = null;
        }

        _enetTransport.Shutdown();
        _steamTransport.Shutdown();
        ClearAllLocalCaches();
        OnPlayersUpdated?.Invoke(Array.Empty<LobbyPlayerInfo>());
        OnPhaseChanged?.Invoke(CurrentPhaseSnapshot);
        OnTransportSnapshotChanged?.Invoke(_activeTransport.ConnectionSnapshot);
        OnSessionDisconnected?.Invoke();
    }

    #endregion

    #region Host-Only Memory & Dispatch API

    public void HostResetMatch()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        _hostRoleStates.Clear();
        _hostPendingNightActions.Clear();
        _hostPendingDayVotes.Clear();
        _hostEarlyVoteSkipPeers.Clear();
        _nightToDayTransitionSeconds = -1000.0;

        foreach (var peerId in _publicPlayers.Keys.ToArray())
        {
            var current = _publicPlayers[peerId];
            _publicPlayers[peerId] = current with { IsAlive = true };
        }

        HostBroadcastPlayers();
        Rpc(MethodName.ClientResetLocalMatchCache);
    }

    public void HostRegisterOrUpdatePlayer(long peerId, string displayName, bool isAlive = true, int? skinId = null)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var safeName = string.IsNullOrWhiteSpace(displayName) ? $"Player {peerId}" : displayName.Trim();
        var resolvedSkinId = skinId.HasValue && SealSkinCatalog.IsValidDefaultSkinId(skinId.Value)
            ? skinId.Value
            : _publicPlayers.TryGetValue(peerId, out var existing)
                ? existing.SkinId
                : SealSkinCatalog.DefaultSkinId;

        _publicPlayers[peerId] = new LobbyPlayerInfo(peerId, safeName, isAlive, resolvedSkinId);
    }

    public void HostRemovePlayer(long peerId)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        _publicPlayers.Remove(peerId);
        _hostRoleStates.Remove(peerId);
        _hostPendingNightActions.Remove(peerId);
        _hostPendingDayVotes.Remove(peerId);
        _hostEarlyVoteSkipPeers.Remove(peerId);
    }

    /// <summary>
    /// 경기 중 연결이 끊긴 플레이어를 Host 메모리에서 탈락 처리하고 공개 생존 목록을 갱신한다.
    /// </summary>
    public bool HostMarkPlayerDisconnected(long peerId)
    {
        if (!IsHostAuthority)
        {
            return false;
        }

        _hostPendingNightActions.Remove(peerId);
        _hostPendingDayVotes.Remove(peerId);
        _hostEarlyVoteSkipPeers.Remove(peerId);

        if (_hostRoleStates.TryGetValue(peerId, out var state) && state.IsAlive)
        {
            _hostRoleStates[peerId] = state.MarkDead();
            if (_publicPlayers.TryGetValue(peerId, out var info))
            {
                _publicPlayers[peerId] = info with { IsAlive = false };
            }

            HostBroadcastPlayers();
            return true;
        }

        return false;
    }

    public void HostBroadcastPlayers()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var ordered = _publicPlayers.Values.OrderBy(p => p.PeerId).ToArray();
        var peerIds = ordered.Select(p => p.PeerId).ToArray();
        var names = ordered.Select(p => p.DisplayName).ToArray();
        var aliveFlags = ordered.Select(p => p.IsAlive ? 1 : 0).ToArray();
        var skinIds = ordered.Select(p => p.SkinId).ToArray();

        Rpc(MethodName.ClientReceivePublicPlayers, peerIds, names, aliveFlags, skinIds);
    }

    public void HostBroadcastRoleSetup(CustomRoleSetup setup)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(setup);
        Rpc(MethodName.ClientReceiveRoleSetup, setup.ToCountArray());
    }

    public void HostBroadcastTimerConfig(MatchTimerConfig config)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(config);
        var safe = config.ClampToValidRange();
        Rpc(
            MethodName.ClientReceiveTimerConfig,
            safe.DayDiscussionSeconds,
            safe.NightSeconds,
            safe.DayVoteSeconds,
            safe.RoleAssignSeconds,
            safe.ResultSeconds);
    }

    public void HostBroadcastVoiceSettings(VoiceRoomSettings settings)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(settings);
        Rpc(MethodName.ClientReceiveVoiceSettings, settings.AllowNightPredatorVoice);
    }

    public void HostClearEarlyVoteSkips()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        _hostEarlyVoteSkipPeers.Clear();
        HostReevaluateAndBroadcastEarlyVoteSkip();
    }

    public EarlyVoteSkipSnapshot HostReevaluateAndBroadcastEarlyVoteSkip()
    {
        if (!IsHostAuthority)
        {
            return CurrentEarlyVoteSkip;
        }

        var snapshot = EarlyVoteSkipPolicy.Evaluate(
            CurrentPhaseSnapshot.Phase.ToCommunicationPhase(),
            _hostEarlyVoteSkipPeers,
            _hostRoleStates);

        _hostEarlyVoteSkipPeers.Clear();
        foreach (var id in snapshot.AgreedPlayerIds)
        {
            _hostEarlyVoteSkipPeers.Add(id);
        }

        Rpc(
            MethodName.ClientReceiveEarlyVoteSkip,
            snapshot.AgreedCount,
            snapshot.RequiredCount,
            snapshot.AliveCount,
            snapshot.ThresholdReached,
            snapshot.AgreedPlayerIds.ToArray());

        return snapshot;
    }

    /// <summary>
    /// 배정된 PlayerRoleState(TrueRole 포함)를 Host 메모리에만 저장하고,
    /// 각 클라이언트에는 RpcId로 본인의 DisplayRole(ClientRoleAssignment)만 개별 전송한다.
    /// </summary>
    public void HostStoreAndDispatchRoles(IReadOnlyCollection<PlayerRoleState> assignedRoles)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(assignedRoles);

        _hostRoleStates.Clear();
        _hostPendingNightActions.Clear();
        _hostPendingDayVotes.Clear();
        _hostEarlyVoteSkipPeers.Clear();
        _nightToDayTransitionSeconds = -1000.0;

        foreach (var state in assignedRoles)
        {
            _hostRoleStates[state.PlayerId] = state;

            if (_publicPlayers.TryGetValue(state.PlayerId, out var existing))
            {
                _publicPlayers[state.PlayerId] = existing with { IsAlive = state.IsAlive };
            }
            else
            {
                _publicPlayers[state.PlayerId] = new LobbyPlayerInfo(
                    state.PlayerId,
                    $"Player {state.PlayerId}",
                    state.IsAlive,
                    SealSkinCatalog.DefaultSkinId);
            }
        }

        HostBroadcastPlayers();

        // 보안 불변 조건: 게임 진행 중에는 오직 DisplayRole만 대상 Peer ID로 1:1 전송
        foreach (var state in assignedRoles)
        {
            var clientAssignment = state.ToClientAssignment();
            RpcId(
                clientAssignment.PlayerId,
                MethodName.ClientReceiveRoleAssignment,
                clientAssignment.PlayerId,
                (int)clientAssignment.DisplayRole);
        }
    }

    public IReadOnlyCollection<PlayerRoleState> HostGetRoleStatesSnapshot()
    {
        if (!IsHostAuthority)
        {
            return Array.Empty<PlayerRoleState>();
        }

        return _hostRoleStates.Values.ToArray();
    }

    public void HostClearPendingNightActions()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        _hostPendingNightActions.Clear();
    }

    public void HostClearPendingDayVotes()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        _hostPendingDayVotes.Clear();
        HostBroadcastLiveDayVoteTally();
    }

    public void HostBroadcastLiveDayVoteTally()
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var counts = new Dictionary<long, int>();
        var skipCount = 0;
        foreach (var vote in _hostPendingDayVotes.Values)
        {
            if (vote.TargetPlayerId.HasValue)
            {
                counts[vote.TargetPlayerId.Value] = counts.TryGetValue(vote.TargetPlayerId.Value, out var cur) ? cur + 1 : 1;
            }
            else
            {
                skipCount++;
            }
        }

        var ordered = counts.OrderBy(kvp => kvp.Key).ToArray();
        var targetIds = ordered.Select(kvp => kvp.Key).ToArray();
        var voteCounts = ordered.Select(kvp => kvp.Value).ToArray();
        Rpc(MethodName.ClientReceiveLiveDayVoteTally, targetIds, voteCounts, skipCount);
    }

    public IReadOnlyList<NightAction> HostConsumePendingNightActions()
    {
        if (!IsHostAuthority)
        {
            return Array.Empty<NightAction>();
        }

        var snapshot = _hostPendingNightActions.Values.ToArray();
        _hostPendingNightActions.Clear();
        return snapshot;
    }

    public IReadOnlyList<DayVote> HostConsumePendingDayVotes()
    {
        if (!IsHostAuthority)
        {
            return Array.Empty<DayVote>();
        }

        var snapshot = _hostPendingDayVotes.Values.ToArray();
        _hostPendingDayVotes.Clear();
        return snapshot;
    }

    public bool HostHaveAllNightActorsSubmitted()
    {
        if (!IsHostAuthority)
        {
            return false;
        }

        var eligibleActorCount = _hostRoleStates.Values.Count(p => p.CanActAtNight);
        return eligibleActorCount > 0 && _hostPendingNightActions.Count >= eligibleActorCount;
    }

    public bool HostHaveAllAliveVotersSubmitted()
    {
        if (!IsHostAuthority)
        {
            return false;
        }

        var aliveVoterCount = _hostRoleStates.Values.Count(p => p.IsAlive);
        return aliveVoterCount > 0 && _hostPendingDayVotes.Count >= aliveVoterCount;
    }

    /// <summary>
    /// NightActionResolver의 판정 결과를 보안 경계에 맞춰 전파한다.
    /// - Host 메모리 상태 갱신
    /// - 전체 공개: 사망자 목록(PublicNightReport)만 브로드캐스트
    /// - 개별 비공개: 각 플레이어의 PrivateNightResult만 RpcId로 1:1 전송
    /// </summary>
    public void HostDispatchNightResolution(NightResolutionResult resolution)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(resolution);

        ApplyUpdatedStatesOnHost(resolution.UpdatedPlayers);

        var deadIds = resolution.PublicReport.DeadPlayerIds.ToArray();
        Rpc(MethodName.ClientReceivePublicNightReport, deadIds);

        foreach (var (peerId, privateResult) in resolution.PrivateResults)
        {
            RpcId(
                peerId,
                MethodName.ClientReceivePrivateNightResult,
                privateResult.PlayerId,
                (int)privateResult.DisplayRole,
                privateResult.TargetPlayerId ?? NoTargetSentinel,
                (int)privateResult.Outcome,
                privateResult.InvestigatedFaction.HasValue ? (int)privateResult.InvestigatedFaction.Value : NoEnumSentinel,
                privateResult.TrackedVisitedPlayerId ?? NoTargetSentinel,
                privateResult.SavedFromAttack);
        }
    }

    public void HostBroadcastDayVoteReport(DayVoteResult voteResult)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(voteResult);

        ApplyUpdatedStatesOnHost(voteResult.UpdatedPlayers);

        var orderedCounts = voteResult.VoteCounts.OrderBy(kvp => kvp.Key).ToArray();
        var voteTargetIds = orderedCounts.Select(kvp => kvp.Key).ToArray();
        var voteValues = orderedCounts.Select(kvp => kvp.Value).ToArray();
        var tiedIds = voteResult.TiedPlayerIds.ToArray();

        Rpc(
            MethodName.ClientReceivePublicDayVoteReport,
            voteResult.EliminatedPlayerId ?? NoTargetSentinel,
            voteResult.IsTie,
            voteResult.IsSkipped,
            tiedIds,
            voteTargetIds,
            voteValues,
            voteResult.SkipVoteCount);
    }

    public void HostBroadcastPhase(GamePhase phase, int roundNumber, float remainingSeconds)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        Rpc(MethodName.ClientReceivePhaseState, (int)phase, roundNumber, remainingSeconds);
    }

    public void HostBroadcastTimer(float remainingSeconds)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        Rpc(MethodName.ClientReceiveTimerUpdate, remainingSeconds);
    }

    /// <summary>
    /// 게임 종료가 확정된 경우(IsGameOver == true)에 한해 최종 승패와 함께 전체 플레이어의 실제 직업(TrueRole)을 공개한다.
    /// </summary>
    public void HostBroadcastGameResult(WinConditionResult winResult)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(winResult);

        // 진행 중에는 TrueRole을 절대 노출하지 않는다.
        if (!winResult.IsGameOver)
        {
            return;
        }

        var orderedRoles = _hostRoleStates.Values.OrderBy(p => p.PlayerId).ToArray();
        var revealedPlayerIds = orderedRoles.Select(p => p.PlayerId).ToArray();
        var revealedTrueRoles = orderedRoles.Select(p => (int)p.TrueRole).ToArray();
        var revealedDisplayRoles = orderedRoles.Select(p => (int)p.DisplayRole).ToArray();
        var revealedAliveFlags = orderedRoles.Select(p => p.IsAlive ? 1 : 0).ToArray();

        Rpc(
            MethodName.ClientReceiveGameResult,
            (int)winResult.Outcome,
            winResult.WinningFaction.HasValue ? (int)winResult.WinningFaction.Value : NoEnumSentinel,
            winResult.AliveCitizenCount,
            winResult.AlivePredatorCount,
            revealedPlayerIds,
            revealedTrueRoles,
            revealedDisplayRoles,
            revealedAliveFlags);
    }

    public void HostBroadcastThemeId(string themeId)
    {
        if (!IsHostAuthority || string.IsNullOrWhiteSpace(themeId))
        {
            return;
        }

        Rpc(MethodName.ClientReceiveThemeSync, themeId);
    }

    private void ApplyUpdatedStatesOnHost(IReadOnlyDictionary<long, PlayerRoleState> updatedPlayers)
    {
        foreach (var (playerId, state) in updatedPlayers)
        {
            _hostRoleStates[playerId] = state;
            if (_publicPlayers.TryGetValue(playerId, out var info))
            {
                _publicPlayers[playerId] = info with { IsAlive = state.IsAlive };
            }
        }

        HostBroadcastPlayers();
    }

    #endregion

    #region Client Submission API (Called by Passive UI)

    /// <summary>
    /// 클라이언트가 밤 행동 대상을 Host(Peer ID 1)에 제출한다.
    /// </summary>
    public void RequestSubmitNightAction(long targetPlayerId)
    {
        if (!HasActiveMultiplayerPeer)
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveNightAction, targetPlayerId);
    }

    /// <summary>
    /// 클라이언트가 낮 투표 대상(기권 시 null)을 Host(Peer ID 1)에 제출한다.
    /// </summary>
    public void RequestSubmitDayVote(long? targetPlayerId)
    {
        if (!HasActiveMultiplayerPeer)
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveDayVote, targetPlayerId ?? NoTargetSentinel);
    }

    /// <summary>
    /// 클라이언트가 로비 표시 이름을 Host(Peer ID 1)에 요청한다.
    /// </summary>
    public void RequestSetDisplayName(string displayName)
    {
        if (!HasActiveMultiplayerPeer || string.IsNullOrWhiteSpace(displayName))
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveDisplayName, displayName.Trim());
    }

    /// <summary>
    /// 클라이언트가 로비에서 물범 스킨(SkinId 0~7)을 선택해 Host(Peer ID 1)에 요청한다.
    /// </summary>
    public void RequestSetSkin(int skinId)
    {
        if (!HasActiveMultiplayerPeer || !SealSkinCatalog.IsValidDefaultSkinId(skinId))
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveSkinSelection, skinId);
    }

    /// <summary>
    /// 클라이언트가 텍스트 채팅 메시지를 Host(Peer ID 1)에 전송한다.
    /// 채널 분류([전체] / [관전] / [포식자 밀담]) 및 수신자 격리는 Host가 권한 검증 후 수행한다.
    /// </summary>
    public void RequestSendChatMessage(string message)
    {
        if (!HasActiveMultiplayerPeer || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveChatMessage, message);
    }

    /// <summary>
    /// 클라이언트가 프리셋 퀵 핑 또는 리액션 이모티콘을 Host(Peer ID 1)에 전송한다.
    /// </summary>
    public void RequestSendQuickPing(QuickPingType pingType, long? targetPlayerId = null)
    {
        if (!HasActiveMultiplayerPeer)
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveQuickPing, (int)pingType, targetPlayerId ?? NoTargetSentinel);
    }

    /// <summary>
    /// 클라이언트가 낮 토론 중 '투표 바로 시작' 동의 또는 취소를 Host(Peer ID 1)에 요청한다.
    /// </summary>
    public void RequestSetEarlyVoteSkip(bool agree)
    {
        if (!HasActiveMultiplayerPeer)
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveEarlyVoteSkip, agree);
    }

    /// <summary>
    /// 클라이언트가 IMA-ADPCM으로 압축한 음성 프레임(20~40ms)을 Host(Peer ID 1)로 Unreliable 전송한다.
    /// Host는 발신자의 TrueRole·생존 여부·페이즈·Hot-Mic 1초 차단을 VoiceRoutingPolicy로 검증한 뒤
    /// 수신이 허용된 피어에게만 1:1 RpcId로 릴레이한다.
    /// </summary>
    public void RequestSendVoiceFrame(uint sequenceNumber, byte[] adpcmPayload)
    {
        if (!HasActiveMultiplayerPeer ||
            adpcmPayload is null ||
            adpcmPayload.Length < ImaAdpcmCodec.HeaderBytes ||
            adpcmPayload.Length > MaxVoicePayloadBytes)
        {
            return;
        }

        if (IsInHotMicCutoff)
        {
            return;
        }

        RpcId(HostPeerId, MethodName.ServerReceiveVoiceFrame, (long)sequenceNumber, adpcmPayload);
    }

    #endregion

    #region Server RPC Receivers (Host Authority Only)

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveNightAction(long targetPlayerId)
    {
        if (!IsHostAuthority || CurrentPhaseSnapshot.Phase != GamePhase.Night)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        if (!_hostRoleStates.TryGetValue(senderPeerId, out var actor) || !actor.CanActAtNight)
        {
            return;
        }

        if (!_hostRoleStates.TryGetValue(targetPlayerId, out var target) || !target.IsAlive)
        {
            return;
        }

        if (senderPeerId == targetPlayerId && !actor.DisplayRole.CanTargetSelf())
        {
            return;
        }

        _hostPendingNightActions[senderPeerId] = new NightAction(senderPeerId, targetPlayerId);
        OnHostNightActionReceived?.Invoke(senderPeerId, targetPlayerId);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveDayVote(long targetPlayerIdOrSentinel)
    {
        if (!IsHostAuthority || CurrentPhaseSnapshot.Phase != GamePhase.DayVote)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        if (!_hostRoleStates.TryGetValue(senderPeerId, out var voter) || !voter.IsAlive)
        {
            return;
        }

        long? targetId = targetPlayerIdOrSentinel == NoTargetSentinel ? null : targetPlayerIdOrSentinel;
        if (targetId.HasValue)
        {
            if (targetId.Value == senderPeerId)
            {
                return;
            }

            if (!_hostRoleStates.TryGetValue(targetId.Value, out var target) || !target.IsAlive)
            {
                return;
            }
        }

        _hostPendingDayVotes[senderPeerId] = new DayVote(senderPeerId, targetId);
        HostBroadcastLiveDayVoteTally();
        OnHostDayVoteReceived?.Invoke(senderPeerId, targetId);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveDisplayName(string displayName)
    {
        if (!IsHostAuthority || CurrentPhaseSnapshot.Phase != GamePhase.Lobby)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        var isAlive = !_publicPlayers.TryGetValue(senderPeerId, out var existing) || existing.IsAlive;
        HostRegisterOrUpdatePlayer(senderPeerId, displayName, isAlive);
        if (senderPeerId == HostPeerId)
        {
            _activeTransport.UpdateHostLobbyMetadata(displayName.Trim(), string.Empty, _publicPlayers.Count);
        }

        HostBroadcastPlayers();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveSkinSelection(int skinId)
    {
        if (!IsHostAuthority || CurrentPhaseSnapshot.Phase != GamePhase.Lobby)
        {
            return;
        }

        if (!SealSkinCatalog.IsValidDefaultSkinId(skinId))
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        var displayName = _publicPlayers.TryGetValue(senderPeerId, out var existing)
            ? existing.DisplayName
            : $"Player {senderPeerId}";
        var isAlive = existing is null || existing.IsAlive;

        HostRegisterOrUpdatePlayer(senderPeerId, displayName, isAlive, skinId);
        HostBroadcastPlayers();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveChatMessage(string rawMessage)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        var routing = ChatRoutingPolicy.Resolve(
            CurrentPhaseSnapshot.Phase.ToCommunicationPhase(),
            senderPeerId,
            rawMessage,
            _publicPlayers.Keys,
            _hostRoleStates);

        if (!routing.IsAllowed || routing.RecipientPlayerIds.Count == 0)
        {
            return;
        }

        var senderName = _publicPlayers.TryGetValue(senderPeerId, out var info)
            ? info.DisplayName
            : $"Player {senderPeerId}";

        if (routing.Channel == ChatChannel.Public)
        {
            Rpc(
                MethodName.ClientReceiveChatMessage,
                (int)routing.Channel,
                senderPeerId,
                senderName,
                routing.SanitizedMessage);
            return;
        }

        // 보안 격리: [관전] 및 [포식자 밀담]은 승인된 수신 피어들에게만 1:1 RpcId로 개별 전송
        foreach (var recipientPeerId in routing.RecipientPlayerIds)
        {
            RpcId(
                recipientPeerId,
                MethodName.ClientReceiveChatMessage,
                (int)routing.Channel,
                senderPeerId,
                senderName,
                routing.SanitizedMessage);
        }
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveQuickPing(int pingTypeRaw, long targetPlayerIdOrSentinel)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        long? requestedTarget = targetPlayerIdOrSentinel == NoTargetSentinel ? null : targetPlayerIdOrSentinel;

        var validation = QuickPingPolicy.Validate(
            CurrentPhaseSnapshot.Phase.ToCommunicationPhase(),
            senderPeerId,
            (QuickPingType)pingTypeRaw,
            requestedTarget,
            _publicPlayers.Keys,
            _hostRoleStates);

        if (!validation.IsAllowed)
        {
            return;
        }

        var senderName = _publicPlayers.TryGetValue(senderPeerId, out var info)
            ? info.DisplayName
            : $"Player {senderPeerId}";

        Rpc(
            MethodName.ClientReceiveQuickPing,
            senderPeerId,
            senderName,
            (int)validation.PingType,
            validation.ResolvedTargetPlayerId ?? NoTargetSentinel,
            validation.IsFromSpectator);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ServerReceiveEarlyVoteSkip(bool agree)
    {
        if (!IsHostAuthority)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        var actionResult = EarlyVoteSkipPolicy.TrySetAgreement(
            CurrentPhaseSnapshot.Phase.ToCommunicationPhase(),
            senderPeerId,
            agree,
            _hostEarlyVoteSkipPeers,
            _hostRoleStates);

        if (!actionResult.IsAllowed)
        {
            return;
        }

        _hostEarlyVoteSkipPeers.Clear();
        foreach (var id in actionResult.Snapshot.AgreedPlayerIds)
        {
            _hostEarlyVoteSkipPeers.Add(id);
        }

        Rpc(
            MethodName.ClientReceiveEarlyVoteSkip,
            actionResult.Snapshot.AgreedCount,
            actionResult.Snapshot.RequiredCount,
            actionResult.Snapshot.AliveCount,
            actionResult.Snapshot.ThresholdReached,
            actionResult.Snapshot.AgreedPlayerIds.ToArray());

        OnHostEarlyVoteSkipUpdated?.Invoke(actionResult.Snapshot);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    private void ServerReceiveVoiceFrame(long sequenceNumber, byte[] adpcmPayload)
    {
        if (!IsHostAuthority ||
            adpcmPayload is null ||
            adpcmPayload.Length < ImaAdpcmCodec.HeaderBytes ||
            adpcmPayload.Length > MaxVoicePayloadBytes)
        {
            return;
        }

        var senderPeerId = GetReliableSenderPeerId();
        var plan = VoiceRoutingPolicy.ResolveRelay(
            CurrentPhaseSnapshot.Phase.ToCommunicationPhase(),
            senderPeerId,
            _publicPlayers.Keys,
            _hostRoleStates,
            CurrentVoiceSettings.AllowNightPredatorVoice,
            SecondsSinceNightToDayTransition);

        if (!plan.CanSend || plan.Channel == VoiceChannelKind.Muted || plan.RecipientPlayerIds.Count == 0)
        {
            return;
        }

        // 보안 최우선 릴레이: VoiceRoutingPolicy가 승인한 수신 피어에게만 1:1 RpcId 전송
        foreach (var recipientPeerId in plan.RecipientPlayerIds)
        {
            RpcId(
                recipientPeerId,
                MethodName.ClientReceiveVoiceFrame,
                senderPeerId,
                (int)plan.Channel,
                sequenceNumber,
                adpcmPayload);
        }
    }

    #endregion

    #region Client RPC Receivers (Authority -> Targeted or Broadcast)

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientResetLocalMatchCache()
    {
        LocalRoleAssignment = null;
        LastPrivateNightResult = null;
        LastPublicNightReport = null;
        LastPublicDayVoteReport = null;
        LastGameResult = null;
        _nightToDayTransitionSeconds = -1000.0;
        CurrentEarlyVoteSkip = EarlyVoteSkipSnapshot.Empty();
        OnEarlyVoteSkipUpdated?.Invoke(CurrentEarlyVoteSkip);
        OnMatchReset?.Invoke();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveRoleAssignment(long targetPlayerId, int displayRoleRaw)
    {
        if (targetPlayerId != GetLocalPeerId())
        {
            return;
        }

        var assignment = new ClientRoleAssignment(targetPlayerId, (RoleId)displayRoleRaw);
        LocalRoleAssignment = assignment;
        OnLocalRoleAssigned?.Invoke(assignment);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceivePrivateNightResult(
        long targetPlayerId,
        int displayRoleRaw,
        long actionTargetIdOrSentinel,
        int outcomeRaw,
        int investigatedFactionRaw,
        long trackedVisitedIdOrSentinel,
        bool savedFromAttack)
    {
        if (targetPlayerId != GetLocalPeerId())
        {
            return;
        }

        var result = new PrivateNightResult(
            PlayerId: targetPlayerId,
            DisplayRole: (RoleId)displayRoleRaw,
            TargetPlayerId: actionTargetIdOrSentinel == NoTargetSentinel ? null : actionTargetIdOrSentinel,
            Outcome: (NightActionOutcome)outcomeRaw,
            InvestigatedFaction: investigatedFactionRaw == NoEnumSentinel ? null : (Faction)investigatedFactionRaw,
            TrackedVisitedPlayerId: trackedVisitedIdOrSentinel == NoTargetSentinel ? null : trackedVisitedIdOrSentinel,
            SavedFromAttack: savedFromAttack);

        LastPrivateNightResult = result;
        OnLocalPrivateNightResultReceived?.Invoke(result);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceivePublicNightReport(long[] deadPlayerIds)
    {
        var report = new PublicNightReport(deadPlayerIds ?? Array.Empty<long>());
        LastPublicNightReport = report;
        OnPublicNightReportReceived?.Invoke(report);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceivePublicDayVoteReport(
        long eliminatedPlayerIdOrSentinel,
        bool isTie,
        bool isSkipped,
        long[] tiedPlayerIds,
        long[] voteTargetIds,
        int[] voteValues,
        int skipVoteCount)
    {
        var voteCounts = new Dictionary<long, int>();
        var count = Math.Min(voteTargetIds?.Length ?? 0, voteValues?.Length ?? 0);
        for (var i = 0; i < count; i++)
        {
            voteCounts[voteTargetIds![i]] = voteValues![i];
        }

        var report = new PublicDayVoteReport(
            EliminatedPlayerId: eliminatedPlayerIdOrSentinel == NoTargetSentinel ? null : eliminatedPlayerIdOrSentinel,
            IsTie: isTie,
            IsSkipped: isSkipped,
            TiedPlayerIds: tiedPlayerIds ?? Array.Empty<long>(),
            VoteCounts: voteCounts,
            SkipVoteCount: skipVoteCount);

        LastPublicDayVoteReport = report;
        OnPublicDayVoteReportReceived?.Invoke(report);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveLiveDayVoteTally(long[] voteTargetIds, int[] voteValues, int skipVoteCount)
    {
        var tally = new Dictionary<long, int>();
        var count = Math.Min(voteTargetIds?.Length ?? 0, voteValues?.Length ?? 0);
        for (var i = 0; i < count; i++)
        {
            tally[voteTargetIds![i]] = voteValues![i];
        }

        OnLiveDayVoteTallyUpdated?.Invoke(tally, skipVoteCount);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceivePhaseState(int phaseRaw, int roundNumber, float remainingSeconds)
    {
        var previousPhase = CurrentPhaseSnapshot.Phase;
        var nextPhase = (GamePhase)phaseRaw;
        var triggerHotMicCutoff = VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(
            previousPhase.ToCommunicationPhase(),
            nextPhase.ToCommunicationPhase());

        if (triggerHotMicCutoff)
        {
            _nightToDayTransitionSeconds = Time.GetTicksMsec() / 1000.0;
        }
        else if (nextPhase is GamePhase.Lobby or GamePhase.RoleAssign or GamePhase.Night or GamePhase.Result)
        {
            _nightToDayTransitionSeconds = -1000.0;
        }

        var snapshot = new PhaseSnapshot(nextPhase, roundNumber, remainingSeconds);
        CurrentPhaseSnapshot = snapshot;
        OnPhaseChanged?.Invoke(snapshot);

        if (triggerHotMicCutoff)
        {
            OnHotMicCutoffStarted?.Invoke();
        }
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered)]
    private void ClientReceiveTimerUpdate(float remainingSeconds)
    {
        CurrentPhaseSnapshot = CurrentPhaseSnapshot with { RemainingSeconds = remainingSeconds };
        OnTimerUpdated?.Invoke(remainingSeconds);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveGameResult(
        int outcomeRaw,
        int winningFactionRaw,
        int aliveCitizenCount,
        int alivePredatorCount,
        long[] revealedPlayerIds,
        int[] revealedTrueRoles,
        int[] revealedDisplayRoles,
        int[] revealedAliveFlags)
    {
        var count = Math.Min(
            Math.Min(revealedPlayerIds?.Length ?? 0, revealedTrueRoles?.Length ?? 0),
            Math.Min(revealedDisplayRoles?.Length ?? 0, revealedAliveFlags?.Length ?? 0));

        var revealed = new List<RevealedPlayerRole>(count);
        for (var i = 0; i < count; i++)
        {
            revealed.Add(new RevealedPlayerRole(
                PlayerId: revealedPlayerIds![i],
                TrueRole: (RoleId)revealedTrueRoles![i],
                DisplayRole: (RoleId)revealedDisplayRoles![i],
                IsAlive: revealedAliveFlags![i] != 0));
        }

        var report = new GameResultReport(
            Outcome: (GameOutcome)outcomeRaw,
            WinningFaction: winningFactionRaw == NoEnumSentinel ? null : (Faction)winningFactionRaw,
            AliveCitizenCount: aliveCitizenCount,
            AlivePredatorCount: alivePredatorCount,
            RevealedRoles: revealed);

        LastGameResult = report;
        OnGameResultReceived?.Invoke(report);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceivePublicPlayers(long[] peerIds, string[] displayNames, int[] aliveFlags, int[] skinIds)
    {
        _publicPlayers.Clear();

        var count = Math.Min(peerIds?.Length ?? 0, Math.Min(displayNames?.Length ?? 0, aliveFlags?.Length ?? 0));
        var list = new List<LobbyPlayerInfo>(count);

        for (var i = 0; i < count; i++)
        {
            var skinId = skinIds is not null && i < skinIds.Length && SealSkinCatalog.IsValidDefaultSkinId(skinIds[i])
                ? skinIds[i]
                : SealSkinCatalog.DefaultSkinId;
            var info = new LobbyPlayerInfo(peerIds![i], displayNames![i], aliveFlags![i] != 0, skinId);
            _publicPlayers[info.PeerId] = info;
            list.Add(info);
        }

        OnPlayersUpdated?.Invoke(list);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveRoleSetup(int[] roleCounts)
    {
        CurrentRoleSetup = CustomRoleSetup.FromCountArray(roleCounts ?? Array.Empty<int>());
        OnRoleSetupUpdated?.Invoke(CurrentRoleSetup);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveTimerConfig(
        int dayDiscussionSeconds,
        int nightSeconds,
        int dayVoteSeconds,
        float roleAssignSeconds,
        int resultSeconds)
    {
        CurrentTimerConfig = new MatchTimerConfig(
            dayDiscussionSeconds,
            nightSeconds,
            dayVoteSeconds,
            roleAssignSeconds,
            resultSeconds).ClampToValidRange();
        OnTimerConfigUpdated?.Invoke(CurrentTimerConfig);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveEarlyVoteSkip(
        int agreedCount,
        int requiredCount,
        int aliveCount,
        bool thresholdReached,
        long[] agreedPlayerIds)
    {
        CurrentEarlyVoteSkip = new EarlyVoteSkipSnapshot(
            AgreedCount: agreedCount,
            RequiredCount: requiredCount,
            AliveCount: aliveCount,
            ThresholdReached: thresholdReached,
            AgreedPlayerIds: agreedPlayerIds ?? Array.Empty<long>());
        OnEarlyVoteSkipUpdated?.Invoke(CurrentEarlyVoteSkip);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveVoiceSettings(bool allowNightPredatorVoice)
    {
        CurrentVoiceSettings = new VoiceRoomSettings(allowNightPredatorVoice);
        OnVoiceSettingsUpdated?.Invoke(CurrentVoiceSettings);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    private void ClientReceiveVoiceFrame(long senderPeerId, int channelRaw, long sequenceNumber, byte[] adpcmPayload)
    {
        if (senderPeerId == GetLocalPeerId() ||
            adpcmPayload is null ||
            adpcmPayload.Length < ImaAdpcmCodec.HeaderBytes ||
            adpcmPayload.Length > MaxVoicePayloadBytes)
        {
            return;
        }

        var packet = new VoiceFramePacket(
            SenderPeerId: senderPeerId,
            Channel: (VoiceChannelKind)channelRaw,
            SequenceNumber: (uint)Math.Max(0L, sequenceNumber),
            AdpcmPayload: adpcmPayload);
        OnVoiceFrameReceived?.Invoke(packet);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveThemeSync(string themeId)
    {
        OnThemeSyncReceived?.Invoke(themeId);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveChatMessage(int channelRaw, long senderPeerId, string senderDisplayName, string message)
    {
        var packet = new ChatMessagePacket((ChatChannel)channelRaw, senderPeerId, senderDisplayName, message);
        OnChatMessageReceived?.Invoke(packet);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ClientReceiveQuickPing(
        long senderPeerId,
        string senderDisplayName,
        int pingTypeRaw,
        long targetPlayerIdOrSentinel,
        bool isFromSpectator)
    {
        var packet = new QuickPingPacket(
            SenderPeerId: senderPeerId,
            SenderDisplayName: senderDisplayName,
            PingType: (QuickPingType)pingTypeRaw,
            TargetPlayerId: targetPlayerIdOrSentinel == NoTargetSentinel ? null : targetPlayerIdOrSentinel,
            IsFromSpectator: isFromSpectator);

        OnQuickPingReceived?.Invoke(packet);
    }

    #endregion

    private long GetLocalPeerId() =>
        HasActiveMultiplayerPeer ? Multiplayer.GetUniqueId() : HostPeerId;

    private long GetReliableSenderPeerId()
    {
        var senderId = Multiplayer.GetRemoteSenderId();
        return senderId == 0 ? GetLocalPeerId() : senderId;
    }
}
