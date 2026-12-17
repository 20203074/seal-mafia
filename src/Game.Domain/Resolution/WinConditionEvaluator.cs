namespace Game.Domain;

/// <summary>
/// 게임 진행 및 승리 판정 결과.
/// </summary>
public enum GameOutcome
{
    InProgress,
    CitizenWin,
    PredatorWin,
    Draw
}

/// <summary>
/// 승리 조건 판정 스냅샷.
/// </summary>
public sealed record WinConditionResult(
    GameOutcome Outcome,
    Faction? WinningFaction,
    int AliveCitizenCount,
    int AlivePredatorCount)
{
    public bool IsGameOver => Outcome != GameOutcome.InProgress;
}

/// <summary>
/// 생존자 진영 구성을 기반으로 게임 종료 및 승리 진영을 판정한다.
/// - 시민 승리: 생존한 Faction.Predator 인원이 0명일 때 (단, 생존 시민 1명 이상).
/// - 포식자 승리: 생존한 Faction.Predator 인원 &gt;= 생존한 Faction.Citizen 인원일 때 (Insane은 Faction.Citizen으로 카운트).
/// </summary>
public sealed class WinConditionEvaluator
{
    public WinConditionResult Evaluate(IEnumerable<PlayerRoleState> players)
    {
        ArgumentNullException.ThrowIfNull(players);

        var seenIds = new HashSet<long>();
        var aliveCitizens = 0;
        var alivePredators = 0;

        foreach (var player in players)
        {
            ArgumentNullException.ThrowIfNull(player);

            if (!seenIds.Add(player.PlayerId))
            {
                throw new ArgumentException($"중복된 PlayerId({player.PlayerId})가 존재합니다.", nameof(players));
            }

            if (!player.IsAlive)
            {
                continue;
            }

            if (player.Faction == Faction.Predator)
            {
                alivePredators++;
            }
            else
            {
                aliveCitizens++;
            }
        }

        if (aliveCitizens == 0 && alivePredators == 0)
        {
            return new WinConditionResult(GameOutcome.Draw, null, aliveCitizens, alivePredators);
        }

        if (alivePredators == 0)
        {
            return new WinConditionResult(GameOutcome.CitizenWin, Faction.Citizen, aliveCitizens, alivePredators);
        }

        if (alivePredators >= aliveCitizens)
        {
            return new WinConditionResult(GameOutcome.PredatorWin, Faction.Predator, aliveCitizens, alivePredators);
        }

        return new WinConditionResult(GameOutcome.InProgress, null, aliveCitizens, alivePredators);
    }
}
