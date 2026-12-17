namespace Game.Domain;

/// <summary>
/// 5~12인 권장 인원별 물범 7종 역할군 프리셋 테이블 및 역할 배정 유틸리티.
/// </summary>
public static class RolePresetTable
{
    public const int MinPlayers = 5;
    public const int MaxPlayers = 12;

    private static readonly IReadOnlyDictionary<int, RoleId[]> Presets = new Dictionary<int, RoleId[]>
    {
        // 5인 (포식자 1 : 시민 4) — 빠른 파티전, 점박이 물범은 3종 전체 풀에서 위장 가능
        [5] =
        [
            RoleId.Mafia,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen
        ],

        // 6인 (포식자 2 : 시민 4) — 레오파드 물범(Blocker) 합류
        [6] =
        [
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen
        ],

        // 7인 (포식자 2 : 시민 5) — 7종 전체 역할 1명씩 등장
        [7] =
        [
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen
        ],

        // 8인 (포식자 2 : 시민 6)
        [8] =
        [
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen,
            RoleId.Citizen
        ],

        // 9인 (포식자 3 : 시민 6) — 다수 범고래(2 Mafia) 진입, 밤당 단일 처치 규칙 적용
        [9] =
        [
            RoleId.Mafia,
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen,
            RoleId.Citizen
        ],

        // 10인 (포식자 3 : 시민 7)
        [10] =
        [
            RoleId.Mafia,
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Citizen,
            RoleId.Citizen,
            RoleId.Citizen
        ],

        // 11인 (포식자 3 : 시민 8)
        [11] =
        [
            RoleId.Mafia,
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Insane,
            RoleId.Citizen,
            RoleId.Citizen,
            RoleId.Citizen
        ],

        // 12인 (포식자 4 : 시민 8)
        [12] =
        [
            RoleId.Mafia,
            RoleId.Mafia,
            RoleId.Mafia,
            RoleId.Blocker,
            RoleId.Investigator,
            RoleId.Doctor,
            RoleId.Police,
            RoleId.Insane,
            RoleId.Insane,
            RoleId.Citizen,
            RoleId.Citizen,
            RoleId.Citizen
        ]
    };

    public static bool IsSupportedPlayerCount(int playerCount) =>
        playerCount >= MinPlayers && playerCount <= MaxPlayers;

    /// <summary>
    /// 5~12인 인원 수에 맞는 권장 역할 목록을 반환한다.
    /// </summary>
    public static IReadOnlyList<RoleId> GetPreset(int playerCount)
    {
        if (!Presets.TryGetValue(playerCount, out var roles))
        {
            throw new ArgumentOutOfRangeException(
                nameof(playerCount),
                playerCount,
                $"권장 인원은 {MinPlayers}명 이상 {MaxPlayers}명 이하입니다.");
        }

        return Array.AsReadOnly(roles);
    }

    public static bool TryGetPreset(int playerCount, out IReadOnlyList<RoleId> roles)
    {
        if (Presets.TryGetValue(playerCount, out var preset))
        {
            roles = Array.AsReadOnly(preset);
            return true;
        }

        roles = [];
        return false;
    }

    /// <summary>
    /// 지정 인원 프리셋의 역할별 인원 수 요약을 반환한다.
    /// </summary>
    public static IReadOnlyDictionary<RoleId, int> GetRoleCounts(int playerCount)
    {
        var preset = GetPreset(playerCount);
        var counts = new Dictionary<RoleId, int>();
        foreach (var role in preset)
        {
            counts[role] = counts.TryGetValue(role, out var current) ? current + 1 : 1;
        }

        return counts;
    }

    /// <summary>
    /// 권장 프리셋을 기반으로 플레이어 목록에 역할을 무작위 배정한다.
    /// Insane은 현재 프리셋에 해당 직업이 0명이어도 3종(Investigator, Doctor, Police) 전체 풀에서 위장 역할을 배정받는다.
    /// </summary>
    public static IReadOnlyList<PlayerRoleState> AssignRoles(IReadOnlyList<long> playerIds, int seed) =>
        AssignRoles(playerIds, new SystemRandom(seed));

    public static IReadOnlyList<PlayerRoleState> AssignRoles(
        IReadOnlyList<long> playerIds,
        IRandom? random = null)
    {
        ArgumentNullException.ThrowIfNull(playerIds);

        var rng = random ?? new SystemRandom();
        var preset = GetPreset(playerIds.Count);

        var seenIds = new HashSet<long>(playerIds.Count);
        foreach (var playerId in playerIds)
        {
            if (!seenIds.Add(playerId))
            {
                throw new ArgumentException($"중복된 PlayerId({playerId})가 존재합니다.", nameof(playerIds));
            }
        }

        var shuffledRoles = preset.ToArray();
        return ShuffleAndAssign(playerIds, shuffledRoles, rng);
    }

    /// <summary>
    /// 방장이 커스텀 구성한 역할 수량(CustomRoleSetup)을 검증한 뒤 플레이어에게 배정한다.
    /// 커스텀 구성에 Investigator/Doctor/Police가 0명이어도 Insane은 항상 3종 전체 풀에서 위장 배정된다.
    /// </summary>
    public static IReadOnlyList<PlayerRoleState> AssignRoles(
        IReadOnlyList<long> playerIds,
        CustomRoleSetup customSetup,
        int seed) =>
        AssignRoles(playerIds, customSetup, new SystemRandom(seed));

    public static IReadOnlyList<PlayerRoleState> AssignRoles(
        IReadOnlyList<long> playerIds,
        CustomRoleSetup customSetup,
        IRandom? random = null)
    {
        ArgumentNullException.ThrowIfNull(playerIds);
        ArgumentNullException.ThrowIfNull(customSetup);

        var validation = RoleSetupValidator.Validate(customSetup, playerIds.Count);
        if (!validation.IsValid)
        {
            throw new ArgumentException(string.Join(" ", validation.Messages), nameof(customSetup));
        }

        ValidateUniquePlayerIds(playerIds);

        var rng = random ?? new SystemRandom();
        var expandedRoles = customSetup.ExpandToRoleList().ToArray();
        return ShuffleAndAssign(playerIds, expandedRoles, rng);
    }

    private static void ValidateUniquePlayerIds(IReadOnlyList<long> playerIds)
    {
        var seenIds = new HashSet<long>(playerIds.Count);
        foreach (var playerId in playerIds)
        {
            if (!seenIds.Add(playerId))
            {
                throw new ArgumentException($"중복된 PlayerId({playerId})가 존재합니다.", nameof(playerIds));
            }
        }
    }

    private static IReadOnlyList<PlayerRoleState> ShuffleAndAssign(
        IReadOnlyList<long> playerIds,
        RoleId[] shuffledRoles,
        IRandom rng)
    {
        for (var i = shuffledRoles.Length - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (shuffledRoles[i], shuffledRoles[j]) = (shuffledRoles[j], shuffledRoles[i]);
        }

        var assigned = new List<PlayerRoleState>(playerIds.Count);
        for (var i = 0; i < playerIds.Count; i++)
        {
            var playerId = playerIds[i];
            var trueRole = shuffledRoles[i];

            assigned.Add(trueRole == RoleId.Insane
                ? PlayerRoleState.CreateInsane(playerId, rng)
                : PlayerRoleState.Create(playerId, trueRole));
        }

        return assigned;
    }
}
