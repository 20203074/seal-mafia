namespace Game.Domain;

/// <summary>
/// 클라이언트에 RpcId로 개별 전송할 수 있는 안전한 역할 정보.
/// 보안 불변 조건에 따라 TrueRole을 절대 포함하지 않는다.
/// </summary>
public sealed record ClientRoleAssignment(long PlayerId, RoleId DisplayRole);

/// <summary>
/// Host(Server, Peer ID 1) 메모리에만 보관되는 플레이어 역할 및 생존 상태.
/// TrueRole과 DisplayRole의 분리 규칙을 생성 시점에 강제한다.
/// </summary>
public sealed class PlayerRoleState
{
    public long PlayerId { get; }

    /// <summary>Host만 알고 있는 실제 역할.</summary>
    public RoleId TrueRole { get; }

    /// <summary>클라이언트에 공개되는 표시 역할. Insane은 위장된 시민 특수 직업이 된다.</summary>
    public RoleId DisplayRole { get; }

    public bool IsAlive { get; }

    /// <summary>실제 역할 기준 소속 진영. Insane은 Faction.Citizen으로 판정된다.</summary>
    public Faction Faction => TrueRole.GetFaction();

    public bool IsInsane => TrueRole == RoleId.Insane;

    /// <summary>생존 상태이며 표시 역할 기준으로 밤 행동을 제출할 수 있는지 여부.</summary>
    public bool CanActAtNight => IsAlive && DisplayRole.HasNightAction();

    public PlayerRoleState(long playerId, RoleId trueRole, RoleId? displayRole = null, bool isAlive = true)
    {
        if (!Enum.IsDefined(trueRole))
        {
            throw new ArgumentOutOfRangeException(nameof(trueRole), trueRole, "유효하지 않은 역할입니다.");
        }

        RoleId resolvedDisplayRole;
        if (trueRole == RoleId.Insane)
        {
            if (!displayRole.HasValue || !displayRole.Value.IsValidInsaneDisguise())
            {
                throw new ArgumentException(
                    "Insane 역할은 Citizen 및 포식자 진영을 제외한 시민 특수 직업(Investigator, Doctor, Police) 중 하나를 DisplayRole로 지정해야 합니다.",
                    nameof(displayRole));
            }

            resolvedDisplayRole = displayRole.Value;
        }
        else
        {
            resolvedDisplayRole = displayRole ?? trueRole;
            if (resolvedDisplayRole != trueRole)
            {
                throw new ArgumentException(
                    "Insane을 제외한 역할은 DisplayRole이 TrueRole과 동일해야 합니다.",
                    nameof(displayRole));
            }
        }

        PlayerId = playerId;
        TrueRole = trueRole;
        DisplayRole = resolvedDisplayRole;
        IsAlive = isAlive;
    }

    public static PlayerRoleState Create(long playerId, RoleId role, bool isAlive = true)
    {
        if (role == RoleId.Insane)
        {
            throw new ArgumentException(
                "Insane 역할은 위장 DisplayRole 지정이 필요하므로 CreateInsane을 사용하세요.",
                nameof(role));
        }

        return new PlayerRoleState(playerId, role, role, isAlive);
    }

    public static PlayerRoleState CreateInsane(long playerId, RoleId disguisedRole, bool isAlive = true)
    {
        return new PlayerRoleState(playerId, RoleId.Insane, disguisedRole, isAlive);
    }

    public static PlayerRoleState CreateInsane(long playerId, IRandom random, bool isAlive = true)
    {
        ArgumentNullException.ThrowIfNull(random);

        var pool = RoleIdExtensions.InsaneDisguisePool;
        var index = random.Next(pool.Count);
        return new PlayerRoleState(playerId, RoleId.Insane, pool[index], isAlive);
    }

    public PlayerRoleState WithAlive(bool isAlive)
    {
        if (IsAlive == isAlive)
        {
            return this;
        }

        return new PlayerRoleState(PlayerId, TrueRole, DisplayRole, isAlive);
    }

    public PlayerRoleState MarkDead() => WithAlive(false);

    /// <summary>
    /// 해당 플레이어 클라이언트에게만 전송할 수 있는 DisplayRole 전용 페이로드를 생성한다.
    /// </summary>
    public ClientRoleAssignment ToClientAssignment() => new(PlayerId, DisplayRole);
}
