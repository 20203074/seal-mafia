namespace Game.Domain;

/// <summary>
/// 방장이 로비에서 7종 역할군의 인원 수를 직접 구성할 때 사용하는 불변 설정 모델.
/// </summary>
public sealed class CustomRoleSetup
{
    public static IReadOnlyList<RoleId> AllRoles { get; } =
    [
        RoleId.Citizen,
        RoleId.Investigator,
        RoleId.Doctor,
        RoleId.Police,
        RoleId.Mafia,
        RoleId.Blocker,
        RoleId.Insane
    ];

    private readonly Dictionary<RoleId, int> _counts;

    public IReadOnlyDictionary<RoleId, int> Counts => _counts;

    public CustomRoleSetup(IReadOnlyDictionary<RoleId, int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        _counts = new Dictionary<RoleId, int>(AllRoles.Count);
        foreach (var role in AllRoles)
        {
            _counts[role] = counts.TryGetValue(role, out var value) ? value : 0;
        }
    }

    public int GetCount(RoleId role) => _counts.TryGetValue(role, out var value) ? value : 0;

    public int TotalCount => _counts.Values.Sum();

    public int MafiaCount => GetCount(RoleId.Mafia);

    public int BlockerCount => GetCount(RoleId.Blocker);

    public int PredatorFactionCount => MafiaCount + BlockerCount;

    public int CitizenFactionCount =>
        GetCount(RoleId.Citizen) +
        GetCount(RoleId.Investigator) +
        GetCount(RoleId.Doctor) +
        GetCount(RoleId.Police) +
        GetCount(RoleId.Insane);

    public bool HasNegativeCount => _counts.Values.Any(v => v < 0);

    /// <summary>
    /// 5~12인 권장 기본 프리셋으로부터 CustomRoleSetup을 자동 생성한다.
    /// </summary>
    public static CustomRoleSetup FromPreset(int playerCount)
    {
        var presetCounts = RolePresetTable.GetRoleCounts(playerCount);
        return new CustomRoleSetup(presetCounts);
    }

    public CustomRoleSetup WithCount(RoleId role, int count)
    {
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "유효하지 않은 역할입니다.");
        }

        var next = new Dictionary<RoleId, int>(_counts)
        {
            [role] = count
        };
        return new CustomRoleSetup(next);
    }

    /// <summary>
    /// 지정 역할 수량을 delta만큼 가감한다 (최소 0으로 보정).
    /// </summary>
    public CustomRoleSetup AdjustCount(RoleId role, int delta)
    {
        var updated = Math.Max(0, GetCount(role) + delta);
        return WithCount(role, updated);
    }

    /// <summary>
    /// 설정된 역할별 수량을 개별 RoleId 리스트로 전개한다.
    /// </summary>
    public IReadOnlyList<RoleId> ExpandToRoleList()
    {
        if (HasNegativeCount)
        {
            throw new InvalidOperationException("음수 역할 수량은 목록으로 전개할 수 없습니다.");
        }

        var list = new List<RoleId>(TotalCount);
        foreach (var role in AllRoles)
        {
            var count = GetCount(role);
            for (var i = 0; i < count; i++)
            {
                list.Add(role);
            }
        }

        return list;
    }

    /// <summary>
    /// 네트워크 직렬화를 위해 AllRoles 순서대로 길이 7의 int 배열로 변환한다.
    /// </summary>
    public int[] ToCountArray()
    {
        var result = new int[AllRoles.Count];
        for (var i = 0; i < AllRoles.Count; i++)
        {
            result[i] = GetCount(AllRoles[i]);
        }

        return result;
    }

    public static CustomRoleSetup FromCountArray(IReadOnlyList<int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        var dict = new Dictionary<RoleId, int>(AllRoles.Count);
        for (var i = 0; i < AllRoles.Count; i++)
        {
            dict[AllRoles[i]] = i < counts.Count ? counts[i] : 0;
        }

        return new CustomRoleSetup(dict);
    }
}
