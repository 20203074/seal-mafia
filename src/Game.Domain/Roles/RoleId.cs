namespace Game.Domain;

/// <summary>
/// 확정된 물범 세계관 7종 역할 식별자 (테마 비의존 도메인 ID).
/// </summary>
public enum RoleId
{
    /// <summary>일반 시민 (물범 / Faction.Citizen): 밤 행동 없음.</summary>
    Citizen,

    /// <summary>조사관 (바이칼 물범 / Faction.Citizen): 생존자 1명이 밤에 방문한 대상을 추적.</summary>
    Investigator,

    /// <summary>의사 (하프 물범 / Faction.Citizen): 생존자 1명을 포식자 습격으로부터 보호.</summary>
    Doctor,

    /// <summary>경찰 (코끼리 물범 / Faction.Citizen): 생존자 1명의 소속 진영(Citizen vs Predator) 판별.</summary>
    Police,

    /// <summary>마피아 (범고래 / Faction.Predator): 밤마다 생존자 1명을 습격해 탈락시킴.</summary>
    Mafia,

    /// <summary>방해꾼 (레오파드 물범 / Faction.Predator): 생존자 1명의 밤 행동을 무효화.</summary>
    Blocker,

    /// <summary>정신병자 (점박이 물범 / Faction.Citizen 판정): 실제 능력 없음, 시민 특수 직업 3종 중 하나로 위장.</summary>
    Insane
}

public static class RoleIdExtensions
{
    /// <summary>
    /// Insane(점박이 물범)이 DisplayRole로 위장 배정받을 수 있는 시민 특수 직업 3종 풀.
    /// 메타 추리 방지를 위해 로비 프리셋에 해당 직업이 0명이어도 3종 전체 풀에서 배정 가능하다.
    /// </summary>
    public static IReadOnlyList<RoleId> InsaneDisguisePool { get; } =
    [
        RoleId.Investigator,
        RoleId.Doctor,
        RoleId.Police
    ];

    /// <summary>
    /// 역할의 소속 진영을 반환한다. Insane은 시민 진영(Faction.Citizen)으로 판정된다.
    /// </summary>
    public static Faction GetFaction(this RoleId role) => role switch
    {
        RoleId.Citizen => Faction.Citizen,
        RoleId.Investigator => Faction.Citizen,
        RoleId.Doctor => Faction.Citizen,
        RoleId.Police => Faction.Citizen,
        RoleId.Insane => Faction.Citizen,
        RoleId.Mafia => Faction.Predator,
        RoleId.Blocker => Faction.Predator,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "지원하지 않는 역할입니다.")
    };

    /// <summary>
    /// 표시 역할 기준으로 밤 행동을 제출할 수 있는지 여부를 반환한다.
    /// Insane 자체는 실제 능력이 없으므로 false이며, 플레이어의 밤 행동 가능 여부는 DisplayRole 기준으로 판단한다.
    /// </summary>
    public static bool HasNightAction(this RoleId role) => role switch
    {
        RoleId.Investigator => true,
        RoleId.Doctor => true,
        RoleId.Police => true,
        RoleId.Mafia => true,
        RoleId.Blocker => true,
        RoleId.Citizen => false,
        RoleId.Insane => false,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "지원하지 않는 역할입니다.")
    };

    /// <summary>
    /// Insane(점박이 물범)의 DisplayRole로 허용되는 위장 직업인지 검증한다.
    /// </summary>
    public static bool IsValidInsaneDisguise(this RoleId role) => role switch
    {
        RoleId.Investigator => true,
        RoleId.Doctor => true,
        RoleId.Police => true,
        _ => false
    };

    /// <summary>
    /// 자기 자신을 밤 행동 대상으로 지정할 수 있는지 여부 (Doctor 보호만 허용).
    /// </summary>
    public static bool CanTargetSelf(this RoleId displayRole) => displayRole == RoleId.Doctor;
}
