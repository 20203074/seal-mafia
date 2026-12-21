using System;
using System.Collections.Generic;
using Game.Domain;
using Godot;

namespace Game.Network;

/// <summary>
/// 기존 로컬 멀티 테스트·LAN·IP 직접 연결을 담당하는 ENetMultiplayerPeer 기반 전송 구현체.
/// </summary>
public sealed class ENetSessionTransport : ISessionTransport
{
    private ENetMultiplayerPeer? _activePeer;

    public NetworkBackendKind BackendKind => NetworkBackendKind.ENetDirect;
    public bool IsAvailable => true;
    public string AvailabilityStatusText => "직접 연결 (LAN · IP) 사용 가능";

    public TransportConnectionSnapshot ConnectionSnapshot { get; private set; } =
        TransportConnectionSnapshot.Disconnected(NetworkBackendKind.ENetDirect, "미연결");

    public event Action<MultiplayerPeer, bool>? OnPeerReady;
    public event Action<TransportConnectionSnapshot>? OnConnectionSnapshotChanged;
    public event Action<IReadOnlyList<PublicLobbyEntry>>? OnPublicLobbiesUpdated;
    public event Action<string>? OnTransportError;

    public TransportResult TryStartHost(TransportStartHostRequest request)
    {
        Shutdown();

        if (request.Port is < 1 or > 65535)
        {
            const string msg = "포트 번호는 1~65535 사이여야 합니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.InvalidParameter, msg);
        }

        var maxClients = Math.Clamp(request.MaxPlayers, RolePresetTable.MinPlayers, RolePresetTable.MaxPlayers);
        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateServer(request.Port, maxClients);
        if (error != Error.Ok)
        {
            var msg = $"ENet 호스트 생성 실패 (Port {request.Port}): {error}";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(error, msg);
        }

        _activePeer = peer;
        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.ENetDirect,
            IsConnected: true,
            IsHost: true,
            Address: "127.0.0.1",
            Port: request.Port,
            RoomCode: string.Empty,
            SteamLobbyId: 0,
            Visibility: RoomVisibility.CodeOnly,
            StatusSummary: $"HOST 방 운영 중 (127.0.0.1:{request.Port})"));

        OnPeerReady?.Invoke(peer, true);
        return TransportResult.Success(peer, $"ENet 호스트 시작 (Port {request.Port})");
    }

    public TransportResult TryJoinByAddress(string address, int port)
    {
        Shutdown();

        var safeAddress = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
        if (port is < 1 or > 65535)
        {
            const string msg = "포트 번호는 1~65535 사이여야 합니다.";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(Error.InvalidParameter, msg);
        }

        var peer = new ENetMultiplayerPeer();
        var error = peer.CreateClient(safeAddress, port);
        if (error != Error.Ok)
        {
            var msg = $"ENet 서버 접속 실패 ({safeAddress}:{port}): {error}";
            OnTransportError?.Invoke(msg);
            return TransportResult.Failure(error, msg);
        }

        _activePeer = peer;
        UpdateSnapshot(new TransportConnectionSnapshot(
            BackendKind: NetworkBackendKind.ENetDirect,
            IsConnected: true,
            IsHost: false,
            Address: safeAddress,
            Port: port,
            RoomCode: string.Empty,
            SteamLobbyId: 0,
            Visibility: RoomVisibility.CodeOnly,
            StatusSummary: $"CLIENT 접속 중 ({safeAddress}:{port})"));

        OnPeerReady?.Invoke(peer, false);
        return TransportResult.Success(peer, $"ENet 클라이언트 접속 시도 ({safeAddress}:{port})");
    }

    public TransportResult TryJoinByRoomCode(string rawRoomCode)
    {
        const string msg = "직접 연결(LAN · IP) 모드에서는 6자리 방 코드 대신 IP와 포트를 입력해 주세요.";
        OnTransportError?.Invoke(msg);
        return TransportResult.Failure(Error.Unavailable, msg);
    }

    public TransportResult TryJoinByLobbyId(ulong lobbyId)
    {
        const string msg = "직접 연결(LAN · IP) 모드에서는 Steam 로비 ID 참가를 지원하지 않습니다.";
        OnTransportError?.Invoke(msg);
        return TransportResult.Failure(Error.Unavailable, msg);
    }

    public bool RequestPublicLobbies()
    {
        OnPublicLobbiesUpdated?.Invoke(Array.Empty<PublicLobbyEntry>());
        return false;
    }

    public bool TryOpenFriendInviteOverlay(out string statusMessage)
    {
        statusMessage = "Steam 친구 초대 오버레이는 Steam 릴레이 모드에서만 사용할 수 있습니다.";
        return false;
    }

    public void UpdateHostLobbyMetadata(string hostDisplayName, string themeId, int currentPlayers)
    {
        // ENet 직접 연결은 별도 외부 로비 메타데이터 서버를 사용하지 않는다.
    }

    public void Poll()
    {
        // ENet은 Godot SceneMultiplayer 내부 폴링으로 처리된다.
    }

    public void Shutdown()
    {
        if (_activePeer is not null)
        {
            try
            {
                _activePeer.Close();
            }
            catch
            {
                // 이미 닫힌 피어 정리 시 무시
            }

            _activePeer = null;
        }

        if (ConnectionSnapshot.IsConnected)
        {
            UpdateSnapshot(TransportConnectionSnapshot.Disconnected(NetworkBackendKind.ENetDirect, "미연결"));
        }
    }

    private void UpdateSnapshot(TransportConnectionSnapshot next)
    {
        ConnectionSnapshot = next;
        OnConnectionSnapshotChanged?.Invoke(next);
    }
}
