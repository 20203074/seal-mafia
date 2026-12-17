namespace Game.Domain;

/// <summary>
/// 도메인 계층에서 채팅/핑 권한 판별에 사용하는 페이즈 구분.
/// </summary>
public enum CommunicationPhase
{
    Lobby,
    RoleAssign,
    Night,
    DayDiscussion,
    DayVote,
    Result
}

/// <summary>
/// 인게임 텍스트 채팅 채널 구분.
/// </summary>
public enum ChatChannel
{
    /// <summary>로비·낮 토론·낮 투표·결과에서 사용하는 전체 공개 채팅.</summary>
    Public,

    /// <summary>경기 진행 중 탈락한 플레이어(관전자)끼리만 볼 수 있는 격리 채널.</summary>
    Spectator,

    /// <summary>밤 페이즈에 생존한 포식자 진영(Mafia, Blocker)끼리만 볼 수 있는 비공개 밀담 채널.</summary>
    PredatorNight
}

/// <summary>
/// Host가 텍스트 채팅 메시지를 어느 채널·수신자에게 전달할지 결정한 라우팅 결과.
/// </summary>
public sealed record ChatRoutingResult(
    bool IsAllowed,
    ChatChannel Channel,
    string SanitizedMessage,
    IReadOnlyList<long> RecipientPlayerIds,
    string? DenialReason = null);

/// <summary>
/// 인게임 텍스트 채팅의 페이즈별·생존 여부별·진영별 보안 라우팅 정책.
/// - Lobby / Result: 모든 접속 플레이어 전체 채팅 허용.
/// - 경기 진행 중 탈락자: 생존자 채팅 차단, 탈락자끼리만 보이는 Spectator 채널로 격리.
/// - DayDiscussion / DayVote: 생존자는 Public 채널(전체 수신)로 발신 가능.
/// - Night: 전체 채팅 차단. 생존한 Faction.Predator(Mafia, Blocker)만 PredatorNight 채널로
///   생존 포식자 피어들에게만 발신 가능 (Citizen 및 Insane에게 절대 유출 금지).
/// </summary>
public static class ChatRoutingPolicy
{
    public const int MaxMessageLength = 200;

    public static ChatRoutingResult Resolve(
        CommunicationPhase phase,
        long senderPlayerId,
        string rawMessage,
        IReadOnlyCollection<long> connectedPlayerIds,
        IReadOnlyDictionary<long, PlayerRoleState> hostRoleStates)
    {
        ArgumentNullException.ThrowIfNull(connectedPlayerIds);
        ArgumentNullException.ThrowIfNull(hostRoleStates);

        var sanitized = SanitizeMessage(rawMessage);
        if (string.IsNullOrEmpty(sanitized))
        {
            return Deny("빈 메시지는 전송할 수 없습니다.");
        }

        var sortedConnected = connectedPlayerIds.Distinct().OrderBy(id => id).ToArray();
        if (!sortedConnected.Contains(senderPlayerId))
        {
            return Deny("세션에 접속하지 않은 플레이어입니다.");
        }

        // 1. 로비 및 경기 종료 결과 화면에서는 전원 자유 전체 채팅
        if (phase is CommunicationPhase.Lobby or CommunicationPhase.Result)
        {
            return new ChatRoutingResult(
                IsAllowed: true,
                Channel: ChatChannel.Public,
                SanitizedMessage: sanitized,
                RecipientPlayerIds: sortedConnected);
        }

        // 2. 경기 진행 중(RoleAssign ~ DayVote)에는 Host 메모리 역할 상태 기준으로 엄격 검증
        if (!hostRoleStates.TryGetValue(senderPlayerId, out var senderState))
        {
            return Deny("현재 경기에 참여 중인 플레이어가 아닙니다.");
        }

        // 2-A. 탈락자(관전자) 격리 규칙: 생존자에게 절대 전달 금지, 탈락자끼리만 수신
        if (!senderState.IsAlive)
        {
            var deadRecipients = hostRoleStates.Values
                .Where(p => !p.IsAlive)
                .Select(p => p.PlayerId)
                .OrderBy(id => id)
                .ToArray();

            return new ChatRoutingResult(
                IsAllowed: true,
                Channel: ChatChannel.Spectator,
                SanitizedMessage: sanitized,
                RecipientPlayerIds: deadRecipients);
        }

        // 2-B. 밤 페이즈: 전체 채팅 금지, 생존 포식자 진영(Mafia, Blocker)끼리만 [포식자 밀담] 허용
        if (phase == CommunicationPhase.Night)
        {
            if (senderState.Faction != Faction.Predator)
            {
                return Deny("밤에는 전체 채팅을 사용할 수 없습니다.");
            }

            var alivePredatorRecipients = hostRoleStates.Values
                .Where(p => p.IsAlive && p.Faction == Faction.Predator)
                .Select(p => p.PlayerId)
                .OrderBy(id => id)
                .ToArray();

            return new ChatRoutingResult(
                IsAllowed: true,
                Channel: ChatChannel.PredatorNight,
                SanitizedMessage: sanitized,
                RecipientPlayerIds: alivePredatorRecipients);
        }

        // 2-C. 낮 토론 / 낮 투표: 생존자 전체 채팅 허용 (생존자 + 관전자 모두 열람)
        if (phase is CommunicationPhase.DayDiscussion or CommunicationPhase.DayVote)
        {
            return new ChatRoutingResult(
                IsAllowed: true,
                Channel: ChatChannel.Public,
                SanitizedMessage: sanitized,
                RecipientPlayerIds: sortedConnected);
        }

        // 2-D. RoleAssign(역할 확인 대기) 구간은 채팅 제한
        return Deny("역할 배정 중에는 채팅을 보낼 수 없습니다.");
    }

    public static string SanitizeMessage(string? rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return string.Empty;
        }

        var singleLine = rawMessage
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        if (singleLine.Length > MaxMessageLength)
        {
            return singleLine[..MaxMessageLength];
        }

        return singleLine;
    }

    private static ChatRoutingResult Deny(string reason) =>
        new(false, ChatChannel.Public, string.Empty, Array.Empty<long>(), reason);
}
