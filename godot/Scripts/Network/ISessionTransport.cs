using System;
using System.Collections.Generic;
using Game.Domain;
using Godot;

namespace Game.Network;

/// <summary>
/// 공개 로비 브라우저에 표시되는 Steam/온라인 방 항목.
/// </summary>
public sealed record PublicLobbyEntry(
    ulong LobbyId,
    string RoomCode,
    string HostDisplayName,
    string ThemeId,
    string ProtocolVersion,
    RoomVisibility Visibility,
    int CurrentPlayers,
    int MaxPlayers,
    bool IsProtocolCompatible);

/// <summary>
/// 현재 전송 백엔드의 연결 상태 스냅샷 (ENet IP:포트 또는 Steam 6자리 방 코드/Lobby ID).
/// </summary>
public sealed record TransportConnectionSnapshot(
    NetworkBackendKind BackendKind,
    bool IsConnected,
    bool IsHost,
    string Address,
    int Port,
    string RoomCode,
    ulong SteamLobbyId,
    RoomVisibility Visibility,
    string StatusSummary)
{
    public static TransportConnectionSnapshot Disconnected(NetworkBackendKind backendKind, string statusSummary = "미연결") =>
        new(
            BackendKind: backendKind,
            IsConnected: false,
            IsHost: false,
            Address: backendKind == NetworkBackendKind.ENetDirect ? "127.0.0.1" : string.Empty,
            Port: backendKind == NetworkBackendKind.ENetDirect ? 7777 : 0,
            RoomCode: string.Empty,
            SteamLobbyId: 0,
            Visibility: RoomVisibility.CodeOnly,
            StatusSummary: statusSummary);

    /// <summary>
    /// 클립보드 공유용 방 식별 문자열을 반환한다. (Steam: 6자리 코드, ENet: IP:포트)
    /// </summary>
    public string FormatShareableEndpoint()
    {
        if (BackendKind == NetworkBackendKind.SteamRelay)
        {
            return RoomCodePolicy.IsValid(RoomCode)
                ? RoomCodePolicy.Normalize(RoomCode)
                : (SteamLobbyId > 0 ? SteamLobbyId.ToString() : string.Empty);
        }

        var addr = string.IsNullOrWhiteSpace(Address) ? "127.0.0.1" : Address.Trim();
        var port = Port > 0 ? Port : 7777;
        return $"{addr}:{port}";
    }
}

/// <summary>
/// 방 생성 요청 파라미터.
/// </summary>
public sealed record TransportStartHostRequest(
    int Port,
    int MaxPlayers,
    string HostDisplayName,
    string ThemeId,
    RoomVisibility Visibility = RoomVisibility.CodeOnly,
    string? RequestedRoomCode = null);

/// <summary>
/// 전송 계층 시작/참가 호출 결과.
/// </summary>
public sealed record TransportResult(
    bool Ok,
    Error GodotError,
    string Message,
    MultiplayerPeer? Peer = null)
{
    public static TransportResult Success(MultiplayerPeer? peer, string message = "OK") =>
        new(true, Error.Ok, message, peer);

    public static TransportResult Failure(Error error, string message) =>
        new(false, error, message, null);
}

/// <summary>
/// ENet 직접 연결과 Steamworks 릴레이를 동일한 인터페이스로 다루기 위한 전송 추상화.
/// </summary>
public interface ISessionTransport
{
    NetworkBackendKind BackendKind { get; }
    bool IsAvailable { get; }
    string AvailabilityStatusText { get; }
    TransportConnectionSnapshot ConnectionSnapshot { get; }

    event Action<MultiplayerPeer, bool>? OnPeerReady;
    event Action<TransportConnectionSnapshot>? OnConnectionSnapshotChanged;
    event Action<IReadOnlyList<PublicLobbyEntry>>? OnPublicLobbiesUpdated;
    event Action<string>? OnTransportError;

    TransportResult TryStartHost(TransportStartHostRequest request);
    TransportResult TryJoinByAddress(string address, int port);
    TransportResult TryJoinByRoomCode(string rawRoomCode);
    TransportResult TryJoinByLobbyId(ulong lobbyId);
    bool RequestPublicLobbies();
    bool TryOpenFriendInviteOverlay(out string statusMessage);
    void UpdateHostLobbyMetadata(string hostDisplayName, string themeId, int currentPlayers);
    void Poll();
    void Shutdown();
}
