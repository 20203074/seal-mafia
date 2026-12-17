namespace Game.Domain;

/// <summary>
/// 게임 내 소속 진영 구분.
/// - Citizen: 시민 진영 (물범, 바이칼 물범, 하프 물범, 코끼리 물범, 점박이 물범)
/// - Predator: 포식자 진영 (범고래, 레오파드 물범)
/// </summary>
public enum Faction
{
    Citizen,
    Predator
}

public static class FactionExtensions
{
    /// <summary>
    /// 주어진 진영의 반대 진영을 반환한다. (Insane의 Police 위장 왜곡 판정에 사용)
    /// </summary>
    public static Faction GetOpposite(this Faction faction) => faction switch
    {
        Faction.Citizen => Faction.Predator,
        Faction.Predator => Faction.Citizen,
        _ => throw new ArgumentOutOfRangeException(nameof(faction), faction, "지원하지 않는 진영입니다.")
    };
}
