namespace Game.Domain;

/// <summary>
/// 낮 토론 중 조기 투표('투표 바로 시작') 동의 현황 스냅샷.
/// </summary>
public sealed record EarlyVoteSkipSnapshot(
    int AgreedCount,
    int RequiredCount,
    int AliveCount,
    bool ThresholdReached,
    IReadOnlyList<long> AgreedPlayerIds)
{
    public static EarlyVoteSkipSnapshot Empty(int aliveCount = 0)
    {
        var safeAlive = Math.Max(0, aliveCount);
        return new EarlyVoteSkipSnapshot(
            AgreedCount: 0,
            RequiredCount: EarlyVoteSkipPolicy.GetRequiredMajorityCount(safeAlive),
            AliveCount: safeAlive,
            ThresholdReached: false,
            AgreedPlayerIds: Array.Empty<long>());
    }
}

/// <summary>
/// 조기 투표 동의/취소 요청 판정 결과.
/// </summary>
public sealed record EarlyVoteSkipActionResult(
    bool IsAllowed,
    bool IsAgreedNow,
    EarlyVoteSkipSnapshot Snapshot,
    string? DenialReason = null);

/// <summary>
/// 낮 토론(DayDiscussion) 조기 투표 전환 규칙(순수 도메인 정책).
/// - 오직 DayDiscussion 페이즈에서 생존 플레이어만 동의/취소 가능.
/// - 탈락자 및 타 페이즈 요청은 차단.
/// - 생존자 과반(동의 수 >= (생존자 수 / 2) + 1) 달성 시 즉시 DayVote 전환 조건 충족.
/// </summary>
public static class EarlyVoteSkipPolicy
{
    public static int GetRequiredMajorityCount(int aliveCount) =>
        aliveCount <= 0 ? 1 : (aliveCount / 2) + 1;

    public static EarlyVoteSkipSnapshot Evaluate(
        CommunicationPhase phase,
        IReadOnlyCollection<long> currentAgreedPlayerIds,
        IReadOnlyDictionary<long, PlayerRoleState> hostRoleStates)
    {
        ArgumentNullException.ThrowIfNull(currentAgreedPlayerIds);
        ArgumentNullException.ThrowIfNull(hostRoleStates);

        var aliveIds = hostRoleStates.Values
            .Where(p => p.IsAlive)
            .Select(p => p.PlayerId)
            .ToHashSet();

        var aliveCount = aliveIds.Count;
        var required = GetRequiredMajorityCount(aliveCount);

        if (phase != CommunicationPhase.DayDiscussion || aliveCount == 0)
        {
            return new EarlyVoteSkipSnapshot(
                AgreedCount: 0,
                RequiredCount: required,
                AliveCount: aliveCount,
                ThresholdReached: false,
                AgreedPlayerIds: Array.Empty<long>());
        }

        var validAgreed = currentAgreedPlayerIds
            .Where(aliveIds.Contains)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        return new EarlyVoteSkipSnapshot(
            AgreedCount: validAgreed.Length,
            RequiredCount: required,
            AliveCount: aliveCount,
            ThresholdReached: validAgreed.Length >= required,
            AgreedPlayerIds: validAgreed);
    }

    public static EarlyVoteSkipActionResult TrySetAgreement(
        CommunicationPhase phase,
        long playerId,
        bool agree,
        IReadOnlyCollection<long> currentAgreedPlayerIds,
        IReadOnlyDictionary<long, PlayerRoleState> hostRoleStates)
    {
        ArgumentNullException.ThrowIfNull(currentAgreedPlayerIds);
        ArgumentNullException.ThrowIfNull(hostRoleStates);

        var currentSnapshot = Evaluate(phase, currentAgreedPlayerIds, hostRoleStates);

        if (phase != CommunicationPhase.DayDiscussion)
        {
            return new EarlyVoteSkipActionResult(
                IsAllowed: false,
                IsAgreedNow: false,
                Snapshot: currentSnapshot,
                DenialReason: "낮 토론 페이즈에서만 조기 투표에 동의할 수 있습니다.");
        }

        if (!hostRoleStates.TryGetValue(playerId, out var playerState))
        {
            return new EarlyVoteSkipActionResult(
                IsAllowed: false,
                IsAgreedNow: false,
                Snapshot: currentSnapshot,
                DenialReason: "현재 경기에 참여 중인 플레이어가 아닙니다.");
        }

        if (!playerState.IsAlive)
        {
            return new EarlyVoteSkipActionResult(
                IsAllowed: false,
                IsAgreedNow: false,
                Snapshot: currentSnapshot,
                DenialReason: "탈락한 플레이어는 조기 투표에 동의할 수 없습니다.");
        }

        var nextAgreed = new HashSet<long>(currentSnapshot.AgreedPlayerIds);
        if (agree)
        {
            nextAgreed.Add(playerId);
        }
        else
        {
            nextAgreed.Remove(playerId);
        }

        var updatedSnapshot = Evaluate(phase, nextAgreed, hostRoleStates);
        return new EarlyVoteSkipActionResult(
            IsAllowed: true,
            IsAgreedNow: nextAgreed.Contains(playerId),
            Snapshot: updatedSnapshot);
    }
}
