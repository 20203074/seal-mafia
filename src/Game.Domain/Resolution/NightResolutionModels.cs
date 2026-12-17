namespace Game.Domain;

/// <summary>
/// 개별 밤 행동의 처리 결과 상태.
/// </summary>
public enum NightActionOutcome
{
    /// <summary>행동이 정상 수행되었다. (Doctor 보호 완료 및 Insane 위장 완료 알림 포함)</summary>
    Succeeded,

    /// <summary>Blocker(레오파드 물범)에 의해 밤 행동이 무효화되었다. ("행동이 방해받았습니다")</summary>
    Blocked,

    /// <summary>대상이 Doctor(하프 물범)의 보호를 받아 습격이 저지되었다.</summary>
    Prevented,

    /// <summary>다수 Mafia(범고래) 간 대상 불일치로 최종 단일 처치 대상에서 제외되었다.</summary>
    NotSelected
}

/// <summary>
/// RpcId(targetPeerId, ...)로 개별 플레이어에게만 전송되는 밤 결과.
/// 보안 불변 조건에 따라 TrueRole이나 Insane 왜곡 여부는 절대 포함하지 않는다.
/// </summary>
public sealed record PrivateNightResult(
    long PlayerId,
    RoleId DisplayRole,
    long? TargetPlayerId,
    NightActionOutcome Outcome,
    Faction? InvestigatedFaction = null,
    long? TrackedVisitedPlayerId = null,
    bool SavedFromAttack = false)
{
    public static PrivateNightResult Blocked(long playerId, RoleId displayRole, long? targetPlayerId) =>
        new(playerId, displayRole, targetPlayerId, NightActionOutcome.Blocked);

    public static PrivateNightResult PoliceInvestigation(long playerId, long targetPlayerId, Faction investigatedFaction) =>
        new(playerId, RoleId.Police, targetPlayerId, NightActionOutcome.Succeeded, InvestigatedFaction: investigatedFaction);

    public static PrivateNightResult InvestigatorTrack(long playerId, long targetPlayerId, long? trackedVisitedPlayerId) =>
        new(playerId, RoleId.Investigator, targetPlayerId, NightActionOutcome.Succeeded, TrackedVisitedPlayerId: trackedVisitedPlayerId);

    public static PrivateNightResult DoctorProtection(long playerId, long targetPlayerId, bool savedFromAttack) =>
        new(playerId, RoleId.Doctor, targetPlayerId, NightActionOutcome.Succeeded, SavedFromAttack: savedFromAttack);

    public static PrivateNightResult MafiaAttack(long playerId, long targetPlayerId, NightActionOutcome outcome) =>
        new(playerId, RoleId.Mafia, targetPlayerId, outcome);

    public static PrivateNightResult BlockerAction(long playerId, long targetPlayerId) =>
        new(playerId, RoleId.Blocker, targetPlayerId, NightActionOutcome.Succeeded);
}

/// <summary>
/// 모든 클라이언트에게 브로드캐스트 가능한 공개 밤 결과 (탈락자 목록만 포함).
/// </summary>
public sealed record PublicNightReport(IReadOnlyList<long> DeadPlayerIds);

/// <summary>
/// NightActionResolver의 최종 판정 결과.
/// PublicReport는 전체 공개, PrivateResults는 RpcId 개별 전송, UpdatedPlayers 및 내부 판정 메타데이터는 Host 전용으로 분리된다.
/// </summary>
public sealed record NightResolutionResult(
    PublicNightReport PublicReport,
    IReadOnlyDictionary<long, PrivateNightResult> PrivateResults,
    IReadOnlyDictionary<long, PlayerRoleState> UpdatedPlayers,
    IReadOnlySet<long> BlockedPlayerIds,
    IReadOnlySet<long> ProtectedPlayerIds,
    IReadOnlySet<long> SavedPlayerIds,
    long? SelectedMafiaTargetId)
{
    public IReadOnlyList<long> DeadPlayerIds => PublicReport.DeadPlayerIds;
}
