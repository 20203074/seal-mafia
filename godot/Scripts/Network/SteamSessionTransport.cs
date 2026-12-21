using System;
using System.Collections.Generic;
using Game.Domain;
using Godot;

namespace Game.Network;

/// <summary>
/// SteamRuntimeBridge 기반 Steam Lobby + SteamMultiplayerPeer(SDR) 전송 어댑터.
/// - GodotSteam이 설치되지 않은 환경에서는 IsAvailable = false로 안전하게 비활성화된다.
/// - 실제 GodotSteam 로드 시 lobby_created / lobby_joined / lobby_match_list / join_requested 시그널을
///   HasSignal 검증 기반으로 바인딩하고 6자리 방 코드·프로토콜 버전 호환성을 도메인 정책으로 검증한다.
/// </summary>
public sealed class SteamSessionTransport : ISessionTransport
{
    public const string MetaKeyGame = "game";
    public const string MetaKeyVersion = "version";
    public const string MetaKeyRoomCode = "room_code";
    public const string MetaKeyTheme = "theme";
    public const string MetaKeyHostName = "host_name";
    public const string MetaKeyVisibility = "visibility";

    private readonly SteamRuntimeBridge _bridge = new();
    private MultiplayerPeer? _activePeer;

    private ulong _currentLobbyId;
    private string _pendingHostRoomCode = string.Empty;
    private string _pendingHostDisplayName = string.Empty;
    private string _pendingHostThemeId = "arctic";
    private RoomVisibility _pendingHostVisibility = RoomVisibility.CodeOnly;
    private string? _pendingSearchRoomCode;
    private bool _signalsBound;

    private readonly Callable _onLobbyCreatedCallable;
    private readonly Callable _onLobbyJoinedCallable;
    private readonly Callable _onLobbyMatchListCallable;
    private readonly Callable _onJoinRequestedCallable;

    public NetworkBackendKind BackendKind => NetworkBackendKind.SteamRelay;
    public bool IsAvailable => _bridge.IsAvailable;
    public string AvailabilityStatusText => _bridge.AvailabilityStatusText;
    public uint ConfiguredAppId => _bridge.AppId;
    public string LocalPersonaName => _bridge.LocalPersonaName;
    public ulong LocalSteamId => _bridge.LocalSteamId;

    public static bool TryGetLaunchConnectLobbyId(out ulong lobbyId) =>
        SteamRuntimeBridge.TryParseLaunchConnectLobbyId(out lobbyId);

    public TransportConnectionSnapshot ConnectionSnapshot { get; private set; } =
        TransportConnectionSnapshot.Disconnected(NetworkBackendKind.SteamRelay, "Steam 미연결");

    public event Action<MultiplayerPeer, bool>? OnPeerReady;
    public event Action<TransportConnectionSnapshot>? OnConnectionSnapshotChanged;
    public event Action<IReadOnlyList<PublicLobbyEntry>>? OnPublicLobbiesUpdated;
    public event Action<string>? OnTransportError;

    public SteamSessionTransport()
    {
        _onLobbyCreatedCallable = Callable.From<int, long>(HandleSteamLobbyCreated);
        _onLobbyJoinedCallable = Callable.From<long, int, bool, int>(HandleSteamLobbyJoined);
        _onLobbyMatchListCallable = Callable.From<Godot.Collections.Array>(HandleSteamLobbyMatchList);
        _onJoinRequestedCallable = Callable.From<long, long>(HandleSteamJoinRequested);
    }

    public bool InitializeRuntime(bool isAutoPlayMode)
    {
        UnbindSteamSignals();
        var ok = _bridge.ProbeAndInitialize(isAutoPlayMode);
        if (ok)
        {
            BindSteamSignals();
        }

        UpdateSnapshot(TransportConnectionSnapshot.Disconnected(
            NetworkBackendKind.SteamRelay,
            _bridge.AvailabilityStatusText));
        return ok;
    }

    public TransportResult TryStartHost(TransportStartHostRequest request)
    {
        if (!IsAvailable)
        {
            OnTransportError?.Invoke(AvailabilityStatusText);
            return TransportResult.Failure(Error.Unavailable, AvailabilityStatusText);
        }

        if (!RoomCodePolicy.IsValidMaxPlayers(request.MaxPlayers))
        {
            var msg = $"최대 인원은 {RolePresetTable.MinPlayers}~{RolePresetTable.MaxPlayers}명이어야 합니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.InvalidParameter, msg);
        }

        var safeHostName = string.IsNullOrWhiteSpace(request.HostDisplayName)
            ? (string.IsNullOrWhiteSpace(_bridge.LocalPersonaName) ? "Host_물범" : _bridge.LocalPersonaName)
            : request.HostDisplayName.Trim();
        if (!RoomCodePolicy.IsValidHostDisplayName(safeHostName))
        {
            safeHostName = safeHostName[..Math.Min(safeHostName.Length, RoomCodePolicy.MaxHostNameLength)];
        }

        var roomCode = !string.IsNullOrWhiteSpace(request.RequestedRoomCode) &&
                       RoomCodePolicy.TryNormalize(request.RequestedRoomCode, out var customNormalized)
            ? customNormalized
            : RoomCodePolicy.GenerateCode();

        Shutdown();

        _pendingHostRoomCode = roomCode;
        _pendingHostDisplayName = safeHostName;
        _pendingHostThemeId = string.IsNullOrWhiteSpace(request.ThemeId) ? "arctic" : request.ThemeId.Trim();
        _pendingHostVisibility = request.Visibility;

        if (!_bridge.CreateLobby(request.Visibility, request.MaxPlayers))
        {
            const string msg = "Steam 로비 생성 요청(createLobby)에 실패했습니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.Failed, msg);
        }

        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.SteamRelay,
            IsConnected: false,
            IsHost: true,
            Address: "steam-relay",
            Port: 0,
            RoomCode: roomCode,
            SteamLobbyId: 0,
            Visibility: request.Visibility,
            StatusSummary: $"Steam 로비 생성 중... (코드 {RoomCodePolicy.FormatForDisplay(roomCode)})"));

        return TransportResult.Success(null, "Steam 로비 생성 요청 전송 완료");
    }

    public TransportResult TryJoinByAddress(string address, int port)
    {
        const string msg = "Steam 릴레이 모드에서는 IP 대신 6자리 방 코드 또는 공개 로비 목록으로 참가해 주세요.";
        OnTransportError?.Invoke(msg);
        return TransportResult.Failure(Error.Unavailable, msg);
    }

    public TransportResult TryJoinByRoomCode(string rawRoomCode)
    {
        if (!IsAvailable)
        {
            OnTransportError?.Invoke(AvailabilityStatusText);
            return TransportResult.Failure(Error.Unavailable, AvailabilityStatusText);
        }

        if (!RoomCodePolicy.TryNormalize(rawRoomCode, out var normalized))
        {
            const string msg = "방 코드는 혼동 문자(0,O,1,I,L)를 제외한 6자리 영숫자여야 합니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.InvalidParameter, msg);
        }

        _pendingSearchRoomCode = normalized;
        _bridge.AddRequestLobbyListWorldwideFilter();
        _bridge.AddRequestLobbyListStringFilter(MetaKeyGame, RoomCodePolicy.DefaultGameIdentifier);
        _bridge.AddRequestLobbyListStringFilter(MetaKeyRoomCode, normalized);

        if (!_bridge.RequestLobbyList())
        {
            _pendingSearchRoomCode = null;
            const string msg = "Steam 방 코드 검색(requestLobbyList)에 실패했습니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.Failed, msg);
        }

        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.SteamRelay,
            IsConnected: false,
            IsHost: false,
            Address: "steam-relay",
            Port: 0,
            RoomCode: normalized,
            SteamLobbyId: 0,
            Visibility: RoomVisibility.CodeOnly,
            StatusSummary: $"방 코드 {RoomCodePolicy.FormatForDisplay(normalized)} 검색 중..."));

        return TransportResult.Success(null, $"방 코드 {normalized} 검색 시작");
    }

    public TransportResult TryJoinByLobbyId(ulong lobbyId)
    {
        if (!IsAvailable)
        {
            OnTransportError?.Invoke(AvailabilityStatusText);
            return TransportResult.Failure(Error.Unavailable, AvailabilityStatusText);
        }

        if (lobbyId == 0)
        {
            const string msg = "올바르지 않은 Steam 로비 ID입니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.InvalidParameter, msg);
        }

        Shutdown();
        if (!_bridge.JoinLobby(lobbyId))
        {
            const string msg = "Steam 로비 참가 요청(joinLobby)에 실패했습니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.Failed, msg);
        }

        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.SteamRelay,
            IsConnected: false,
            IsHost: false,
            Address: "steam-relay",
            Port: 0,
            RoomCode: string.Empty,
            SteamLobbyId: lobbyId,
            Visibility: RoomVisibility.Public,
            StatusSummary: $"Steam 로비({lobbyId}) 입장 중..."));

        return TransportResult.Success(null, $"Steam 로비({lobbyId}) 참가 요청");
    }

    public bool RequestPublicLobbies()
    {
        if (!IsAvailable)
        {
            OnPublicLobbiesUpdated?.Invoke(Array.Empty<PublicLobbyEntry>());
            return false;
        }

        _pendingSearchRoomCode = null;
        _bridge.AddRequestLobbyListWorldwideFilter();
        _bridge.AddRequestLobbyListStringFilter(MetaKeyGame, RoomCodePolicy.DefaultGameIdentifier);
        _bridge.AddRequestLobbyListStringFilter(MetaKeyVisibility, FormatVisibilityTag(RoomVisibility.Public));
        return _bridge.RequestLobbyList();
    }

    public bool TryOpenFriendInviteOverlay(out string statusMessage)
    {
        if (!IsAvailable)
        {
            statusMessage = AvailabilityStatusText;
            return false;
        }

        if (_currentLobbyId == 0)
        {
            statusMessage = "Steam 방을 먼저 생성하거나 참가한 뒤 친구를 초대할 수 있습니다.";
            return false;
        }

        if (!_bridge.ActivateGameOverlayInviteDialog(_currentLobbyId))
        {
            statusMessage = "Steam 친구 초대 오버레이를 열지 못했습니다. (Steam 오버레이 활성화 확인)";
            return false;
        }

        statusMessage = "Steam 친구 초대 오버레이를 열었습니다.";
        return true;
    }

    public void UpdateHostLobbyMetadata(string hostDisplayName, string themeId, int currentPlayers)
    {
        if (!IsAvailable || _currentLobbyId == 0 || !ConnectionSnapshot.IsHost)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(hostDisplayName))
        {
            _bridge.SetLobbyData(_currentLobbyId, MetaKeyHostName, hostDisplayName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(themeId))
        {
            _bridge.SetLobbyData(_currentLobbyId, MetaKeyTheme, themeId.Trim());
        }
    }

    public void Poll()
    {
        if (IsAvailable)
        {
            _bridge.RunCallbacks();
        }
    }

    public void Shutdown()
    {
        _pendingSearchRoomCode = null;
        _pendingHostRoomCode = string.Empty;
        _pendingHostDisplayName = string.Empty;
        _pendingHostVisibility = RoomVisibility.CodeOnly;

        if (_activePeer is not null)
        {
            try
            {
                _activePeer.Close();
            }
            catch
            {
                // 이미 해제된 피어 정리 시 무시
            }

            _activePeer = null;
        }

        if (_currentLobbyId != 0)
        {
            _bridge.LeaveLobby(_currentLobbyId);
            _currentLobbyId = 0;
        }

        UpdateSnapshot(TransportConnectionSnapshot.Disconnected(
            NetworkBackendKind.SteamRelay,
            IsAvailable ? "Steam 미연결" : AvailabilityStatusText));
    }

    public void DisposeSignals()
    {
        Shutdown();
        UnbindSteamSignals();
    }

    #region Dynamic Steamworks Signal Handlers

    private void BindSteamSignals()
    {
        if (_signalsBound)
        {
            return;
        }

        _bridge.ConnectSignalIfPresent("lobby_created", _onLobbyCreatedCallable);
        _bridge.ConnectSignalIfPresent("lobby_joined", _onLobbyJoinedCallable);
        _bridge.ConnectSignalIfPresent("lobby_match_list", _onLobbyMatchListCallable);
        // GodotSteam v4.24 실측 시그널명은 join_requested(lobby_id, steam_id)이며, 구/래퍼 명칭도 방어 연결
        _bridge.ConnectSignalIfPresent("join_requested", _onJoinRequestedCallable);
        _bridge.ConnectSignalIfPresent("game_lobby_join_requested", _onJoinRequestedCallable);
        _signalsBound = true;
    }

    private void UnbindSteamSignals()
    {
        if (!_signalsBound)
        {
            return;
        }

        _bridge.DisconnectSignalIfPresent("lobby_created", _onLobbyCreatedCallable);
        _bridge.DisconnectSignalIfPresent("lobby_joined", _onLobbyJoinedCallable);
        _bridge.DisconnectSignalIfPresent("lobby_match_list", _onLobbyMatchListCallable);
        _bridge.DisconnectSignalIfPresent("join_requested", _onJoinRequestedCallable);
        _bridge.DisconnectSignalIfPresent("game_lobby_join_requested", _onJoinRequestedCallable);
        _signalsBound = false;
    }

    private void HandleSteamLobbyCreated(int resultCode, long lobbyIdRaw)
    {
        // Steamworks EResult.k_EResultOK == 1
        if (resultCode != 1 || lobbyIdRaw <= 0)
        {
            var msg = $"Steam 로비 생성에 실패했습니다. (EResult={resultCode})";
            OnTransportError?.Invoke(msg);
            Shutdown();
            return;
        }

        var lobbyId = (ulong)lobbyIdRaw;
        _currentLobbyId = lobbyId;

        _bridge.SetLobbyJoinable(lobbyId, true);
        _bridge.SetLobbyData(lobbyId, MetaKeyGame, RoomCodePolicy.DefaultGameIdentifier);
        _bridge.SetLobbyData(lobbyId, MetaKeyVersion, RoomCodePolicy.CurrentProtocolVersion);
        _bridge.SetLobbyData(lobbyId, MetaKeyRoomCode, _pendingHostRoomCode);
        _bridge.SetLobbyData(lobbyId, MetaKeyTheme, _pendingHostThemeId);
        _bridge.SetLobbyData(lobbyId, MetaKeyHostName, _pendingHostDisplayName);
        _bridge.SetLobbyData(lobbyId, MetaKeyVisibility, FormatVisibilityTag(_pendingHostVisibility));

        if (!_bridge.TryCreateSteamHostPeer(out var peer, out var errMsg) || peer is null)
        {
            OnTransportError?.Invoke(errMsg);
            Shutdown();
            return;
        }

        _activePeer = peer;
        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.SteamRelay,
            IsConnected: true,
            IsHost: true,
            Address: "steam-relay",
            Port: 0,
            RoomCode: _pendingHostRoomCode,
            SteamLobbyId: lobbyId,
            Visibility: _pendingHostVisibility,
            StatusSummary: $"Steam HOST 방 운영 중 · 코드 {RoomCodePolicy.FormatForDisplay(_pendingHostRoomCode)}"));

        OnPeerReady?.Invoke(peer, true);
    }

    private void HandleSteamLobbyJoined(long lobbyIdRaw, int permissions, bool locked, int response)
    {
        if (lobbyIdRaw <= 0)
        {
            return;
        }

        var lobbyId = (ulong)lobbyIdRaw;

        // 방장이 직접 생성한 로비의 중복 joined 콜백은 건너뜀
        if (_currentLobbyId == lobbyId && ConnectionSnapshot.IsHost && _activePeer is not null)
        {
            return;
        }

        // Steamworks EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess == 1
        if (response != 1)
        {
            var msg = $"Steam 로비 입장에 실패했습니다. (Response={response})";
            OnTransportError?.Invoke(msg);
            Shutdown();
            return;
        }

        var remoteVersion = _bridge.GetLobbyData(lobbyId, MetaKeyVersion);
        if (!RoomCodePolicy.IsProtocolCompatible(remoteVersion))
        {
            var msg = $"프로토콜 버전이 호환되지 않는 방입니다. (방 버전: {remoteVersion}, 로컬: {RoomCodePolicy.CurrentProtocolVersion})";
            _bridge.LeaveLobby(lobbyId);
            OnTransportError?.Invoke(msg);
            Shutdown();
            return;
        }

        var ownerSteamId = _bridge.GetLobbyOwner(lobbyId);
        if (ownerSteamId == 0 || (ownerSteamId == _bridge.LocalSteamId && _bridge.LocalSteamId != 0))
        {
            // 자신이 방장인 로비의 지연/중복 joined 이벤트에서 자기 자신에게 client 접속을 시도하지 않도록 방어
            return;
        }

        if (!_bridge.TryCreateSteamClientPeer(ownerSteamId, out var peer, out var errMsg) || peer is null)
        {
            _bridge.LeaveLobby(lobbyId);
            OnTransportError?.Invoke(errMsg);
            Shutdown();
            return;
        }

        _currentLobbyId = lobbyId;
        _activePeer = peer;
        var roomCode = RoomCodePolicy.Normalize(_bridge.GetLobbyData(lobbyId, MetaKeyRoomCode));
        var visibility = ParseVisibilityTag(_bridge.GetLobbyData(lobbyId, MetaKeyVisibility));

        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.SteamRelay,
            IsConnected: true,
            IsHost: false,
            Address: "steam-relay",
            Port: 0,
            RoomCode: roomCode,
            SteamLobbyId: lobbyId,
            Visibility: visibility,
            StatusSummary: $"Steam CLIENT 접속 중 · 코드 {RoomCodePolicy.FormatForDisplay(roomCode)}"));

        OnPeerReady?.Invoke(peer, false);
    }

    private void HandleSteamLobbyMatchList(Godot.Collections.Array lobbies)
    {
        var entries = new List<PublicLobbyEntry>();
        foreach (var item in lobbies)
        {
            var rawId = item.AsInt64();
            if (rawId <= 0)
            {
                continue;
            }

            var lobbyId = (ulong)rawId;
            var gameTag = _bridge.GetLobbyData(lobbyId, MetaKeyGame);
            var version = _bridge.GetLobbyData(lobbyId, MetaKeyVersion);
            var roomCode = RoomCodePolicy.Normalize(_bridge.GetLobbyData(lobbyId, MetaKeyRoomCode));
            var themeId = _bridge.GetLobbyData(lobbyId, MetaKeyTheme);
            var hostName = _bridge.GetLobbyData(lobbyId, MetaKeyHostName);
            var visibility = ParseVisibilityTag(_bridge.GetLobbyData(lobbyId, MetaKeyVisibility));
            var maxPlayers = _bridge.GetLobbyMemberLimit(lobbyId);
            var curPlayers = _bridge.GetNumLobbyMembers(lobbyId);

            if (!string.Equals(gameTag, RoomCodePolicy.DefaultGameIdentifier, StringComparison.Ordinal))
            {
                continue;
            }

            entries.Add(new PublicLobbyEntry(
                LobbyId: lobbyId,
                RoomCode: roomCode,
                HostDisplayName: string.IsNullOrWhiteSpace(hostName) ? $"Lobby {lobbyId}" : hostName,
                ThemeId: string.IsNullOrWhiteSpace(themeId) ? "arctic" : themeId,
                ProtocolVersion: version,
                Visibility: visibility,
                CurrentPlayers: curPlayers,
                MaxPlayers: maxPlayers,
                IsProtocolCompatible: RoomCodePolicy.IsProtocolCompatible(version)));
        }

        // 6자리 방 코드 직접 검색 결과인 경우 자동 참가 진행
        if (!string.IsNullOrEmpty(_pendingSearchRoomCode))
        {
            var searched = _pendingSearchRoomCode;
            _pendingSearchRoomCode = null;

            foreach (var entry in entries)
            {
                if (string.Equals(entry.RoomCode, searched, StringComparison.Ordinal))
                {
                    if (!entry.IsProtocolCompatible)
                    {
                        var verMsg = $"방 코드 {RoomCodePolicy.FormatForDisplay(searched)}의 버전({entry.ProtocolVersion})이 현재 클라이언트({RoomCodePolicy.CurrentProtocolVersion})와 호환되지 않습니다.";
                        OnTransportError?.Invoke(verMsg);
                        return;
                    }

                    TryJoinByLobbyId(entry.LobbyId);
                    return;
                }
            }

            OnTransportError?.Invoke($"방 코드 '{RoomCodePolicy.FormatForDisplay(searched)}'에 해당하는 Steam 방을 찾지 못했습니다.");
            UpdateSnapshot(TransportConnectionSnapshot.Disconnected(NetworkBackendKind.SteamRelay, "방 검색 결과 없음"));
            return;
        }

        OnPublicLobbiesUpdated?.Invoke(entries);
    }

    private void HandleSteamJoinRequested(long lobbyIdRaw, long friendSteamIdRaw)
    {
        if (lobbyIdRaw > 0)
        {
            TryJoinByLobbyId((ulong)lobbyIdRaw);
        }
    }

    #endregion

    private static string FormatVisibilityTag(RoomVisibility visibility) => visibility switch
    {
        RoomVisibility.Public => "public",
        RoomVisibility.FriendsOnly => "friends_only",
        _ => "code_only"
    };

    private static RoomVisibility ParseVisibilityTag(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "public" => RoomVisibility.Public,
        "friends_only" => RoomVisibility.FriendsOnly,
        _ => RoomVisibility.CodeOnly
    };

    private void UpdateSnapshot(TransportConnectionSnapshot next)
    {
        ConnectionSnapshot = next;
        OnConnectionSnapshotChanged?.Invoke(next);
    }
}
