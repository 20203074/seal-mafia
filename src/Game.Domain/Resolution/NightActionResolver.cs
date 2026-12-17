namespace Game.Domain;

/// <summary>
/// Host 전용 밤 행동 판정기.
/// 판정 순서:
/// 1. Collect (행동 수집)
/// 2. Block (Blocker 방해 적용)
/// 3. Protect (IsBlocked == false인 진짜 Doctor 보호 적용)
/// 4. Kill (Mafia 단일 처치 대상 확정 및 보호 여부 체크 후 탈락 판정)
/// 5. Investigate &amp; Distort (진짜 Investigator/Police 실제 결과, Insane 왜곡 결과; IsBlocked == true이면 모두 방해 결과 반환)
/// 6. Dispatch (탈락자 목록 전체 공개용 리포트와 RpcId 개별 전송용 결과 분리 패키징)
/// </summary>
public sealed class NightActionResolver
{
    private readonly DistortionRule _distortionRule;
    private readonly IRandom _random;

    public NightActionResolver()
        : this(new SystemRandom())
    {
    }

    public NightActionResolver(int seed)
        : this(new SystemRandom(seed))
    {
    }

    public NightActionResolver(IRandom random)
        : this(new DistortionRule(random), random)
    {
    }

    public NightActionResolver(DistortionRule distortionRule, IRandom? random = null)
    {
        _distortionRule = distortionRule ?? throw new ArgumentNullException(nameof(distortionRule));
        _random = random ?? new SystemRandom();
    }

    public NightResolutionResult Resolve(
        IReadOnlyCollection<PlayerRoleState> players,
        IReadOnlyCollection<NightAction> submittedActions)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(submittedActions);

        var playerMap = BuildPlayerMap(players);

        // 1. Collect (행동 수집)
        var collectedActions = CollectValidActions(playerMap, submittedActions);

        // 2. Block (Blocker 방해 적용)
        var blockedPlayerIds = ResolveBlocks(playerMap, collectedActions);

        // 3. Protect (IsBlocked == false인 진짜 Doctor 보호 적용)
        var protectedPlayerIds = ResolveProtections(playerMap, collectedActions, blockedPlayerIds);

        // 4. Kill (Mafia 단일 처치 대상 확정 및 보호 여부 체크 후 탈락 판정)
        var (selectedMafiaTargetId, deadPlayerIds, savedPlayerIds) = ResolveKills(
            playerMap,
            collectedActions,
            blockedPlayerIds,
            protectedPlayerIds);

        // 5. Investigate & Distort (진짜 Investigator/Police 실제 결과, Insane 왜곡 결과, 방해/방어/처치 개별 결과)
        var privateResults = ResolveInvestigationsAndDistortions(
            playerMap,
            collectedActions,
            blockedPlayerIds,
            protectedPlayerIds,
            savedPlayerIds,
            selectedMafiaTargetId);

        // 6. Dispatch (공개 탈락자 목록 / 개별 RpcId 결과 / Host 상태 갱신 분리)
        return BuildDispatchResult(
            playerMap,
            deadPlayerIds,
            privateResults,
            blockedPlayerIds,
            protectedPlayerIds,
            savedPlayerIds,
            selectedMafiaTargetId);
    }

    private static Dictionary<long, PlayerRoleState> BuildPlayerMap(IReadOnlyCollection<PlayerRoleState> players)
    {
        var map = new Dictionary<long, PlayerRoleState>(players.Count);
        foreach (var player in players)
        {
            ArgumentNullException.ThrowIfNull(player);
            if (!map.TryAdd(player.PlayerId, player))
            {
                throw new ArgumentException($"중복된 PlayerId({player.PlayerId})가 존재합니다.", nameof(players));
            }
        }

        return map;
    }

    private static Dictionary<long, NightAction> CollectValidActions(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        IReadOnlyCollection<NightAction> submittedActions)
    {
        var collected = new Dictionary<long, NightAction>();

        foreach (var action in submittedActions)
        {
            ArgumentNullException.ThrowIfNull(action);

            if (!playerMap.TryGetValue(action.ActorPlayerId, out var actor) || !actor.CanActAtNight)
            {
                continue;
            }

            if (!playerMap.TryGetValue(action.TargetPlayerId, out var target) || !target.IsAlive)
            {
                continue;
            }

            if (action.ActorPlayerId == action.TargetPlayerId && !actor.DisplayRole.CanTargetSelf())
            {
                continue;
            }

            // 동일 플레이어가 밤 중 대상을 변경한 경우 최신 제출을 채택한다.
            collected[action.ActorPlayerId] = action;
        }

        return collected;
    }

    private static HashSet<long> ResolveBlocks(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        IReadOnlyDictionary<long, NightAction> collectedActions)
    {
        var blocked = new HashSet<long>();

        foreach (var action in collectedActions.Values)
        {
            var actor = playerMap[action.ActorPlayerId];
            if (actor.TrueRole == RoleId.Blocker)
            {
                blocked.Add(action.TargetPlayerId);
            }
        }

        return blocked;
    }

    private static HashSet<long> ResolveProtections(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        IReadOnlyDictionary<long, NightAction> collectedActions,
        IReadOnlySet<long> blockedPlayerIds)
    {
        var protectedPlayers = new HashSet<long>();

        foreach (var action in collectedActions.Values)
        {
            var actor = playerMap[action.ActorPlayerId];
            if (actor.TrueRole == RoleId.Doctor && !blockedPlayerIds.Contains(actor.PlayerId))
            {
                protectedPlayers.Add(action.TargetPlayerId);
            }
        }

        return protectedPlayers;
    }

    private (long? SelectedMafiaTargetId, HashSet<long> DeadPlayerIds, HashSet<long> SavedPlayerIds) ResolveKills(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        IReadOnlyDictionary<long, NightAction> collectedActions,
        IReadOnlySet<long> blockedPlayerIds,
        IReadOnlySet<long> protectedPlayerIds)
    {
        var deadPlayers = new HashSet<long>();
        var savedPlayers = new HashSet<long>();

        // 방해받지 않은 Mafia들의 처치 대상 투표 집계 (밤당 진영 전체 단일 처치 규칙)
        var targetVoteCounts = new Dictionary<long, int>();
        foreach (var action in collectedActions.Values)
        {
            var actor = playerMap[action.ActorPlayerId];
            if (actor.TrueRole != RoleId.Mafia || blockedPlayerIds.Contains(actor.PlayerId))
            {
                continue;
            }

            targetVoteCounts[action.TargetPlayerId] =
                targetVoteCounts.TryGetValue(action.TargetPlayerId, out var count) ? count + 1 : 1;
        }

        if (targetVoteCounts.Count == 0)
        {
            return (null, deadPlayers, savedPlayers);
        }

        var maxVotes = targetVoteCounts.Values.Max();
        var topTargets = targetVoteCounts
            .Where(kvp => kvp.Value == maxVotes)
            .Select(kvp => kvp.Key)
            .OrderBy(id => id)
            .ToList();

        // 최다 득표 대상이 1명이면 확정, 동률이면 시드/IRandom 기반 무작위로 단일 대상을 확정한다.
        var selectedTargetId = topTargets.Count == 1
            ? topTargets[0]
            : topTargets[_random.Next(topTargets.Count)];

        if (protectedPlayerIds.Contains(selectedTargetId))
        {
            savedPlayers.Add(selectedTargetId);
        }
        else
        {
            deadPlayers.Add(selectedTargetId);
        }

        return (selectedTargetId, deadPlayers, savedPlayers);
    }

    private Dictionary<long, PrivateNightResult> ResolveInvestigationsAndDistortions(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        IReadOnlyDictionary<long, NightAction> collectedActions,
        IReadOnlySet<long> blockedPlayerIds,
        IReadOnlySet<long> protectedPlayerIds,
        IReadOnlySet<long> savedPlayerIds,
        long? selectedMafiaTargetId)
    {
        // 방해받지 않고 밤 행동을 수행한 플레이어들의 실제 방문 대상 기록
        var effectiveVisits = new Dictionary<long, long>();
        foreach (var action in collectedActions.Values)
        {
            if (!blockedPlayerIds.Contains(action.ActorPlayerId))
            {
                effectiveVisits[action.ActorPlayerId] = action.TargetPlayerId;
            }
        }

        var alivePlayerIds = playerMap.Values
            .Where(p => p.IsAlive)
            .Select(p => p.PlayerId)
            .OrderBy(id => id)
            .ToList();

        var privateResults = new Dictionary<long, PrivateNightResult>();

        // 1) 행동을 제출한 플레이어별 개별 결과 생성
        foreach (var action in collectedActions.Values)
        {
            var actor = playerMap[action.ActorPlayerId];
            var target = playerMap[action.TargetPlayerId];

            if (blockedPlayerIds.Contains(actor.PlayerId))
            {
                // Blocker 피격 시 Insane 위장 여부와 무관하게 방해 결과 반환
                privateResults[actor.PlayerId] = PrivateNightResult.Blocked(
                    actor.PlayerId,
                    actor.DisplayRole,
                    action.TargetPlayerId);
                continue;
            }

            privateResults[actor.PlayerId] = actor.TrueRole switch
            {
                RoleId.Police => PrivateNightResult.PoliceInvestigation(
                    actor.PlayerId,
                    target.PlayerId,
                    target.Faction),

                RoleId.Investigator => PrivateNightResult.InvestigatorTrack(
                    actor.PlayerId,
                    target.PlayerId,
                    effectiveVisits.TryGetValue(target.PlayerId, out var visitedId) ? visitedId : null),

                RoleId.Doctor => PrivateNightResult.DoctorProtection(
                    actor.PlayerId,
                    target.PlayerId,
                    savedPlayerIds.Contains(target.PlayerId)),

                RoleId.Mafia => PrivateNightResult.MafiaAttack(
                    actor.PlayerId,
                    target.PlayerId,
                    ResolveMafiaOutcome(action.TargetPlayerId, selectedMafiaTargetId, protectedPlayerIds)),

                RoleId.Blocker => PrivateNightResult.BlockerAction(
                    actor.PlayerId,
                    target.PlayerId),

                RoleId.Insane => _distortionRule.Apply(actor, target, alivePlayerIds),

                _ => throw new InvalidOperationException($"밤 행동을 처리할 수 없는 역할입니다: {actor.TrueRole}")
            };
        }

        // 2) 밤 행동 가능 역할(위장 Insane 포함)이 행동을 미제출했더라도 Blocker에게 방해받았다면 Blocked 통지
        foreach (var blockedPlayerId in blockedPlayerIds)
        {
            if (privateResults.ContainsKey(blockedPlayerId))
            {
                continue;
            }

            var blockedPlayer = playerMap[blockedPlayerId];
            if (blockedPlayer.CanActAtNight)
            {
                privateResults[blockedPlayerId] = PrivateNightResult.Blocked(
                    blockedPlayer.PlayerId,
                    blockedPlayer.DisplayRole,
                    targetPlayerId: null);
            }
        }

        return privateResults;
    }

    private static NightActionOutcome ResolveMafiaOutcome(
        long actionTargetId,
        long? selectedMafiaTargetId,
        IReadOnlySet<long> protectedPlayerIds)
    {
        if (selectedMafiaTargetId != actionTargetId)
        {
            return NightActionOutcome.NotSelected;
        }

        return protectedPlayerIds.Contains(actionTargetId)
            ? NightActionOutcome.Prevented
            : NightActionOutcome.Succeeded;
    }

    private static NightResolutionResult BuildDispatchResult(
        IReadOnlyDictionary<long, PlayerRoleState> playerMap,
        HashSet<long> deadPlayerIds,
        Dictionary<long, PrivateNightResult> privateResults,
        HashSet<long> blockedPlayerIds,
        HashSet<long> protectedPlayerIds,
        HashSet<long> savedPlayerIds,
        long? selectedMafiaTargetId)
    {
        var sortedDeadIds = deadPlayerIds.OrderBy(id => id).ToArray();
        var publicReport = new PublicNightReport(sortedDeadIds);

        var updatedPlayers = new Dictionary<long, PlayerRoleState>(playerMap.Count);
        foreach (var (playerId, state) in playerMap)
        {
            updatedPlayers[playerId] = deadPlayerIds.Contains(playerId)
                ? state.MarkDead()
                : state;
        }

        return new NightResolutionResult(
            publicReport,
            privateResults,
            updatedPlayers,
            blockedPlayerIds,
            protectedPlayerIds,
            savedPlayerIds,
            selectedMafiaTargetId);
    }
}
