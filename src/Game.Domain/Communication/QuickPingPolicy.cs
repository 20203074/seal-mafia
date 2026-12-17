namespace Game.Domain;

/// <summary>
/// 인게임 프리셋 퀵 핑 / 리액션 이모티콘 종류.
/// </summary>
public enum QuickPingType
{
    /// <summary>의심! (추리 핑 — 대상 지목 가능, 생존자 전용)</summary>
    Suspect,

    /// <summary>결백 (추리 핑 — 대상 지목 가능, 생존자 전용)</summary>
    Innocent,

    /// <summary>동의 (추리 핑 — 대상 지목 가능, 생존자 전용)</summary>
    Agree,

    /// <summary>물음표 (추리 핑 — 대상 지목 가능, 생존자 전용)</summary>
    Question,

    /// <summary>웃음 (리액션 이모티콘 — 탈락자도 송신 가능, 대상 지목 불가)</summary>
    Laugh,

    /// <summary>박수 (리액션 이모티콘 — 탈락자도 송신 가능, 대상 지목 불가)</summary>
    Clap
}

public static class QuickPingTypeExtensions
{
    /// <summary>
    /// 게임 추리/판정에 영향을 주지 않는 순수 리액션 이모티콘인지 여부.
    /// 탈락자(관전자)는 IsReactionOnly == true인 이모티콘만 송신할 수 있다.
    /// </summary>
    public static bool IsReactionOnly(this QuickPingType pingType) => pingType switch
    {
        QuickPingType.Laugh => true,
        QuickPingType.Clap => true,
        _ => false
    };

    public static string GetDefaultLabel(this QuickPingType pingType) => pingType switch
    {
        QuickPingType.Suspect => "의심!",
        QuickPingType.Innocent => "결백",
        QuickPingType.Agree => "동의",
        QuickPingType.Question => "물음표(?)",
        QuickPingType.Laugh => "웃음",
        QuickPingType.Clap => "박수",
        _ => pingType.ToString()
    };
}

/// <summary>
/// 퀵 핑 / 이모티콘 송신 권한 검증 결과.
/// </summary>
public sealed record QuickPingValidationResult(
    bool IsAllowed,
    QuickPingType PingType,
    long? ResolvedTargetPlayerId,
    bool IsFromSpectator,
    string? DenialReason = null);

/// <summary>
/// 퀵 핑 / 이모티콘 권한 및 지목 대상 검증 정책.
/// - 탈락자(관전자)는 경기 진행 중 게임 판정에 영향 없는 리액션 이모티콘(Laugh, Clap)만 송신 가능하며
///   타깃 지목(ResolvedTargetPlayerId)은 항상 null로 제거된다.
/// - 밤 페이즈에는 생존자도 추리 핑(Suspect/Innocent/Agree/Question)을 공개 송신할 수 없으며
///   리액션 이모티콘만 허용된다.
/// </summary>
public static class QuickPingPolicy
{
    public static QuickPingValidationResult Validate(
        CommunicationPhase phase,
        long senderPlayerId,
        QuickPingType pingType,
        long? requestedTargetPlayerId,
        IReadOnlyCollection<long> connectedPlayerIds,
        IReadOnlyDictionary<long, PlayerRoleState> hostRoleStates)
    {
        ArgumentNullException.ThrowIfNull(connectedPlayerIds);
        ArgumentNullException.ThrowIfNull(hostRoleStates);

        if (!Enum.IsDefined(pingType))
        {
            return Deny(pingType, "지원하지 않는 퀵 핑 종류입니다.");
        }

        var connectedSet = connectedPlayerIds.ToHashSet();
        if (!connectedSet.Contains(senderPlayerId))
        {
            return Deny(pingType, "세션에 접속하지 않은 플레이어입니다.");
        }

        // 로비 및 결과 화면: 모든 핑/이모티콘 허용 (리액션은 대상 없음)
        if (phase is CommunicationPhase.Lobby or CommunicationPhase.Result)
        {
            var resolvedTarget = ResolveOptionalTarget(pingType, requestedTargetPlayerId, connectedSet);
            return new QuickPingValidationResult(true, pingType, resolvedTarget, IsFromSpectator: false);
        }

        if (!hostRoleStates.TryGetValue(senderPlayerId, out var senderState))
        {
            return Deny(pingType, "현재 경기에 참여 중인 플레이어가 아닙니다.");
        }

        // 경기 진행 중 탈락자(관전자): 순수 리액션 이모티콘만 허용, 타깃 지목 강제 제거
        if (!senderState.IsAlive)
        {
            if (!pingType.IsReactionOnly())
            {
                return Deny(pingType, "탈락자는 게임에 영향 없는 리액션 이모티콘만 보낼 수 있습니다.");
            }

            return new QuickPingValidationResult(
                IsAllowed: true,
                PingType: pingType,
                ResolvedTargetPlayerId: null,
                IsFromSpectator: true);
        }

        // 밤 페이즈: 추리 핑 공개 송신 차단, 리액션 이모티콘만 허용
        if (phase == CommunicationPhase.Night && !pingType.IsReactionOnly())
        {
            return Deny(pingType, "밤 페이즈에는 추리 핑을 보낼 수 없습니다.");
        }

        var validTarget = ResolveOptionalTarget(pingType, requestedTargetPlayerId, connectedSet);
        return new QuickPingValidationResult(
            IsAllowed: true,
            PingType: pingType,
            ResolvedTargetPlayerId: validTarget,
            IsFromSpectator: false);
    }

    private static long? ResolveOptionalTarget(
        QuickPingType pingType,
        long? requestedTargetPlayerId,
        IReadOnlySet<long> connectedSet)
    {
        if (pingType.IsReactionOnly() || !requestedTargetPlayerId.HasValue)
        {
            return null;
        }

        return connectedSet.Contains(requestedTargetPlayerId.Value)
            ? requestedTargetPlayerId.Value
            : null;
    }

    private static QuickPingValidationResult Deny(QuickPingType pingType, string reason) =>
        new(false, pingType, null, false, reason);
}
