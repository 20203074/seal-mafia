namespace Game.Domain;

/// <summary>
/// 밤 페이즈 동안 플레이어가 제출한 행동 요청.
/// 실제 역할 권한 판별은 Host가 보관한 PlayerRoleState 기준으로 수행한다.
/// </summary>
public sealed record NightAction(long ActorPlayerId, long TargetPlayerId);
