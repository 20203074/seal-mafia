namespace Game.Domain;

/// <summary>
/// Insane(점박이 물범) 플레이어의 위장 직업별 정보 왜곡 규칙.
/// - Police 위장: 대상 실제 진영의 반대 진영 반환 (Predator → Citizen, Citizen → Predator)
/// - Investigator 위장: 실제 방문 여부와 무관하게 대상 본인을 제외한 무작위 생존자 1명 방문으로 가짜 결과 반환
/// - Doctor 위장: 정상 완료("보호 완료") 형태로 알림을 생성하되 실제 보호 판정(IsProtected)에는 미반영
/// </summary>
public sealed class DistortionRule
{
    private readonly IRandom _random;

    public DistortionRule()
        : this(new SystemRandom())
    {
    }

    public DistortionRule(int seed)
        : this(new SystemRandom(seed))
    {
    }

    public DistortionRule(IRandom random)
    {
        _random = random ?? throw new ArgumentNullException(nameof(random));
    }

    /// <summary>
    /// Police 위장 시 대상의 실제 진영과 반대되는 진영을 반환한다.
    /// </summary>
    public Faction DistortPoliceResult(Faction actualTargetFaction) => actualTargetFaction.GetOpposite();

    /// <summary>
    /// Investigator 위장 시 생존자 중 대상 본인을 제외한 무작위 1명의 ID를 반환한다.
    /// 결정론적 테스트를 위해 후보 ID를 오름차순 정렬한 뒤 주입된 IRandom으로 선택한다.
    /// </summary>
    public long? DistortInvestigatorResult(long targetPlayerId, IEnumerable<long> alivePlayerIds)
    {
        ArgumentNullException.ThrowIfNull(alivePlayerIds);

        var candidates = alivePlayerIds
            .Where(id => id != targetPlayerId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var selectedIndex = _random.Next(candidates.Count);
        return candidates[selectedIndex];
    }

    /// <summary>
    /// 방해받지 않은 Insane 플레이어의 밤 행동에 대한 가짜/위장 개별 결과를 생성한다.
    /// </summary>
    public PrivateNightResult Apply(
        PlayerRoleState insaneActor,
        PlayerRoleState target,
        IReadOnlyCollection<long> alivePlayerIds)
    {
        ArgumentNullException.ThrowIfNull(insaneActor);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(alivePlayerIds);

        if (insaneActor.TrueRole != RoleId.Insane)
        {
            throw new ArgumentException("DistortionRule은 Insane 역할에만 적용할 수 있습니다.", nameof(insaneActor));
        }

        return insaneActor.DisplayRole switch
        {
            RoleId.Police => PrivateNightResult.PoliceInvestigation(
                insaneActor.PlayerId,
                target.PlayerId,
                DistortPoliceResult(target.Faction)),

            RoleId.Investigator => PrivateNightResult.InvestigatorTrack(
                insaneActor.PlayerId,
                target.PlayerId,
                DistortInvestigatorResult(target.PlayerId, alivePlayerIds)),

            RoleId.Doctor => PrivateNightResult.DoctorProtection(
                insaneActor.PlayerId,
                target.PlayerId,
                savedFromAttack: false),

            _ => throw new InvalidOperationException(
                $"Insane의 DisplayRole({insaneActor.DisplayRole})은 지원되지 않는 위장 역할입니다.")
        };
    }
}
