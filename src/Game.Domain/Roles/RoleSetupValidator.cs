namespace Game.Domain;

/// <summary>
/// 방장 커스텀 역할 설정 검증 실패 사유 코드.
/// </summary>
public enum RoleSetupValidationError
{
    UnsupportedPlayerCount,
    NegativeRoleCount,
    TotalCountMismatch,
    MissingPredatorFaction,
    MissingMafia,
    PredatorMajorityAtStart
}

/// <summary>
/// 커스텀 역할 설정 검증 결과.
/// </summary>
public sealed record RoleSetupValidationResult(
    bool IsValid,
    IReadOnlyList<RoleSetupValidationError> Errors,
    IReadOnlyList<string> Messages);

/// <summary>
/// 로비 커스텀 역할 설정의 규칙 불변 조건을 검증한다.
/// - 접속 인원: 5~12인
/// - 모든 역할 수량 >= 0
/// - 역할 총합 == 접속 인원수
/// - 포식자 진영(Mafia + Blocker) >= 1명 및 Mafia >= 1명
/// - 시작 즉시 포식자 승리가 되지 않도록 포식자 수 &lt; 시민 진영 수 (Insane은 시민 진영 포함)
/// </summary>
public static class RoleSetupValidator
{
    public static RoleSetupValidationResult Validate(CustomRoleSetup setup, int playerCount)
    {
        ArgumentNullException.ThrowIfNull(setup);

        var errors = new List<RoleSetupValidationError>();
        var messages = new List<string>();

        if (!RolePresetTable.IsSupportedPlayerCount(playerCount))
        {
            errors.Add(RoleSetupValidationError.UnsupportedPlayerCount);
            messages.Add(
                $"게임 인원은 {RolePresetTable.MinPlayers}명~{RolePresetTable.MaxPlayers}명이어야 합니다. (현재 {playerCount}명)");
        }

        if (setup.HasNegativeCount)
        {
            errors.Add(RoleSetupValidationError.NegativeRoleCount);
            messages.Add("역할 수량은 0 미만일 수 없습니다.");
        }

        if (setup.TotalCount != playerCount)
        {
            errors.Add(RoleSetupValidationError.TotalCountMismatch);
            messages.Add($"역할 총합({setup.TotalCount}명)이 접속 인원수({playerCount}명)와 일치해야 합니다.");
        }

        if (setup.PredatorFactionCount < 1)
        {
            errors.Add(RoleSetupValidationError.MissingPredatorFaction);
            messages.Add("포식자 진영(범고래+레오파드 물범)은 최소 1명 이상이어야 합니다.");
        }

        if (setup.MafiaCount < 1)
        {
            errors.Add(RoleSetupValidationError.MissingMafia);
            messages.Add("범고래(Mafia)는 최소 1명 이상이어야 합니다.");
        }

        if (setup.PredatorFactionCount >= setup.CitizenFactionCount)
        {
            errors.Add(RoleSetupValidationError.PredatorMajorityAtStart);
            messages.Add(
                $"시작 즉시 포식자 승리를 방지하려면 포식자 진영({setup.PredatorFactionCount}명)이 시민 진영({setup.CitizenFactionCount}명)보다 적어야 합니다.");
        }

        return new RoleSetupValidationResult(errors.Count == 0, errors, messages);
    }
}
