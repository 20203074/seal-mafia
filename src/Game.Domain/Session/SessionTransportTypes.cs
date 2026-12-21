namespace Game.Domain;

/// <summary>
/// 멀티플레이 세션 전송 백엔드 종류.
/// </summary>
public enum NetworkBackendKind
{
    /// <summary>로컬 테스트·LAN·IP 직접 연결용 ENet 전송.</summary>
    ENetDirect = 0,

    /// <summary>Steamworks Lobby + Steam Relay(SDR) 기반 전송.</summary>
    SteamRelay = 1
}

/// <summary>
/// 온라인 방 공개 범위 정책.
/// </summary>
public enum RoomVisibility
{
    /// <summary>6자리 방 코드를 아는 플레이어만 입장 가능한 비공개 방.</summary>
    CodeOnly = 0,

    /// <summary>Steam 친구 목록에 있는 플레이어에게만 노출되는 방.</summary>
    FriendsOnly = 1,

    /// <summary>공개 로비 목록에서 누구나 검색·입장할 수 있는 방.</summary>
    Public = 2
}

/// <summary>
/// Steam 로비 또는 공개 방 목록에 저장·조회되는 메타데이터 스냅샷.
/// </summary>
public sealed record LobbyMetadata(
    string GameTag,
    string ProtocolVersion,
    string RoomCode,
    string HostDisplayName,
    string ThemeId,
    RoomVisibility Visibility,
    int MaxPlayers,
    int CurrentPlayers,
    string? RoomTitle = null);

/// <summary>
/// 로비 메타데이터 유효성 검증 결과.
/// </summary>
public sealed record LobbyMetadataValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors)
{
    public static LobbyMetadataValidationResult Success() =>
        new(true, Array.Empty<string>());

    public static LobbyMetadataValidationResult Failure(IReadOnlyList<string> errors) =>
        new(false, errors);
}
