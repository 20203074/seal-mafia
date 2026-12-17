namespace Game.Domain;

/// <summary>
/// 낮 투표 페이즈에서 생존 플레이어가 제출한 투표.
/// TargetPlayerId가 null이면 기권(Skip) 투표를 의미한다.
/// </summary>
public sealed record DayVote(long VoterPlayerId, long? TargetPlayerId);

/// <summary>
/// 낮 투표 집계 및 동률 처리 결과.
/// </summary>
public sealed record DayVoteResult(
    long? EliminatedPlayerId,
    bool IsTie,
    bool IsSkipped,
    IReadOnlyList<long> TiedPlayerIds,
    IReadOnlyDictionary<long, int> VoteCounts,
    int SkipVoteCount,
    IReadOnlyDictionary<long, PlayerRoleState> UpdatedPlayers);

/// <summary>
/// 낮 투표 집계 및 동률·기권 판정기.
/// - 최다 득표자가 단독 1명이고 기권표보다 많을 때만 해당 플레이어를 탈락 처리한다.
/// - 최다 득표자가 2명 이상이거나 기권표와 동률이면 부결(IsTie = true, 탈락자 없음) 처리한다.
/// - 기권표가 최다 득표보다 많거나 유효 표가 기권뿐이면 기권 부결(IsSkipped = true, 탈락자 없음) 처리한다.
/// </summary>
public sealed class DayVoteResolver
{
    public DayVoteResult Resolve(
        IReadOnlyCollection<PlayerRoleState> players,
        IReadOnlyCollection<DayVote> submittedVotes)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(submittedVotes);

        var playerMap = new Dictionary<long, PlayerRoleState>(players.Count);
        foreach (var player in players)
        {
            ArgumentNullException.ThrowIfNull(player);
            if (!playerMap.TryAdd(player.PlayerId, player))
            {
                throw new ArgumentException($"중복된 PlayerId({player.PlayerId})가 존재합니다.", nameof(players));
            }
        }

        // 1. 유효 투표 수집 (생존자만 투표 가능, 생존 대상자만 지목 가능, 자기 지목 불가, 최신 투표 우선)
        var validVotesByVoter = new Dictionary<long, long?>();
        foreach (var vote in submittedVotes)
        {
            ArgumentNullException.ThrowIfNull(vote);

            if (!playerMap.TryGetValue(vote.VoterPlayerId, out var voter) || !voter.IsAlive)
            {
                continue;
            }

            if (vote.TargetPlayerId.HasValue)
            {
                var targetId = vote.TargetPlayerId.Value;
                if (targetId == vote.VoterPlayerId)
                {
                    continue;
                }

                if (!playerMap.TryGetValue(targetId, out var target) || !target.IsAlive)
                {
                    continue;
                }
            }

            validVotesByVoter[vote.VoterPlayerId] = vote.TargetPlayerId;
        }

        // 2. 득표수 및 기권표 집계
        var voteCounts = new Dictionary<long, int>();
        var skipVoteCount = 0;

        foreach (var targetId in validVotesByVoter.Values)
        {
            if (!targetId.HasValue)
            {
                skipVoteCount++;
                continue;
            }

            voteCounts[targetId.Value] = voteCounts.TryGetValue(targetId.Value, out var current)
                ? current + 1
                : 1;
        }

        // 3. 최다 득표 및 동률/기권 판정
        long? eliminatedPlayerId = null;
        var isTie = false;
        var isSkipped = false;
        long[] tiedPlayerIds = [];

        if (voteCounts.Count == 0)
        {
            isSkipped = skipVoteCount > 0;
        }
        else
        {
            var maxPlayerVotes = voteCounts.Values.Max();
            var topCandidates = voteCounts
                .Where(kvp => kvp.Value == maxPlayerVotes)
                .Select(kvp => kvp.Key)
                .OrderBy(id => id)
                .ToArray();

            if (skipVoteCount > maxPlayerVotes)
            {
                isSkipped = true;
            }
            else if (skipVoteCount == maxPlayerVotes || topCandidates.Length > 1)
            {
                isTie = true;
                tiedPlayerIds = topCandidates;
            }
            else
            {
                eliminatedPlayerId = topCandidates[0];
            }
        }

        // 4. 탈락자 상태 반영 (Host 메모리 갱신용)
        var updatedPlayers = new Dictionary<long, PlayerRoleState>(playerMap.Count);
        foreach (var (playerId, state) in playerMap)
        {
            updatedPlayers[playerId] = eliminatedPlayerId.HasValue && playerId == eliminatedPlayerId.Value
                ? state.MarkDead()
                : state;
        }

        return new DayVoteResult(
            eliminatedPlayerId,
            isTie,
            isSkipped,
            tiedPlayerIds,
            voteCounts,
            skipVoteCount,
            updatedPlayers);
    }
}
