namespace Game.Domain;

/// <summary>
/// 경기 페이즈 시간 프리셋 종류.
/// </summary>
public enum MatchTimerPreset
{
    /// <summary>표준 실전 (낮 5분 / 밤 2분 / 투표 45초).</summary>
    Standard,

    /// <summary>빠른 진행 (낮 90초 / 밤 45초 / 투표 30초).</summary>
    Fast,

    /// <summary>테스트용 짧은 진행 (낮 30초 / 밤 20초 / 투표 20초).</summary>
    Test,

    /// <summary>프리셋과 다른 방장 사용자 지정 시간.</summary>
    Custom
}

/// <summary>
/// 경기 시간 설정 유효성 검증 실패 사유 코드.
/// </summary>
public enum MatchTimerValidationError
{
    DayDiscussionOutOfRange,
    NightOutOfRange,
    DayVoteOutOfRange,
    RoleAssignOutOfRange,
    ResultOutOfRange
}

/// <summary>
/// 경기 시간 설정 검증 결과.
/// </summary>
public sealed record MatchTimerValidationResult(
    bool IsValid,
    IReadOnlyList<MatchTimerValidationError> Errors,
    IReadOnlyList<string> Messages);

/// <summary>
/// 실전 경기 페이즈 시간 설정 및 프리셋·범위 검증·포맷터(순수 도메인 모델).
/// - 실전 기본값: 낮 토론 300초(5분), 밤 행동 120초(2분), 처형 투표 45초, 역할 배정 2.8초.
/// - 허용 범위: 낮 30~600초, 밤 20~300초, 투표 15~120초.
/// </summary>
public sealed record MatchTimerConfig(
    int DayDiscussionSeconds,
    int NightSeconds,
    int DayVoteSeconds,
    float RoleAssignSeconds = MatchTimerConfig.DefaultRoleAssignSeconds,
    int ResultSeconds = MatchTimerConfig.DefaultResultSeconds)
{
    public const int DefaultDayDiscussionSeconds = 300;
    public const int DefaultNightSeconds = 120;
    public const int DefaultDayVoteSeconds = 45;
    public const float DefaultRoleAssignSeconds = 2.8f;
    public const int DefaultResultSeconds = 15;

    public const int MinDayDiscussionSeconds = 30;
    public const int MaxDayDiscussionSeconds = 600;

    public const int MinNightSeconds = 20;
    public const int MaxNightSeconds = 300;

    public const int MinDayVoteSeconds = 15;
    public const int MaxDayVoteSeconds = 120;

    public const float MinRoleAssignSeconds = 1.0f;
    public const float MaxRoleAssignSeconds = 15.0f;

    public const int MinResultSeconds = 5;
    public const int MaxResultSeconds = 60;

    /// <summary>표준 실전 기본값: 낮 5분(300초) / 밤 2분(120초) / 투표 45초.</summary>
    public static MatchTimerConfig Standard { get; } = new(
        DayDiscussionSeconds: DefaultDayDiscussionSeconds,
        NightSeconds: DefaultNightSeconds,
        DayVoteSeconds: DefaultDayVoteSeconds,
        RoleAssignSeconds: DefaultRoleAssignSeconds,
        ResultSeconds: DefaultResultSeconds);

    /// <summary>빠름 프리셋: 낮 90초 / 밤 45초 / 투표 30초.</summary>
    public static MatchTimerConfig Fast { get; } = new(
        DayDiscussionSeconds: 90,
        NightSeconds: 45,
        DayVoteSeconds: 30,
        RoleAssignSeconds: DefaultRoleAssignSeconds,
        ResultSeconds: DefaultResultSeconds);

    /// <summary>테스트 프리셋: 낮 30초 / 밤 20초 / 투표 20초.</summary>
    public static MatchTimerConfig Test { get; } = new(
        DayDiscussionSeconds: 30,
        NightSeconds: 20,
        DayVoteSeconds: 20,
        RoleAssignSeconds: DefaultRoleAssignSeconds,
        ResultSeconds: DefaultResultSeconds);

    public static MatchTimerConfig FromPreset(MatchTimerPreset preset) => preset switch
    {
        MatchTimerPreset.Fast => Fast,
        MatchTimerPreset.Test => Test,
        _ => Standard
    };

    public MatchTimerPreset DetectPreset()
    {
        if (MatchesCoreDurations(Standard))
        {
            return MatchTimerPreset.Standard;
        }

        if (MatchesCoreDurations(Fast))
        {
            return MatchTimerPreset.Fast;
        }

        if (MatchesCoreDurations(Test))
        {
            return MatchTimerPreset.Test;
        }

        return MatchTimerPreset.Custom;
    }

    public MatchTimerValidationResult Validate()
    {
        var errors = new List<MatchTimerValidationError>();
        var messages = new List<string>();

        if (DayDiscussionSeconds < MinDayDiscussionSeconds || DayDiscussionSeconds > MaxDayDiscussionSeconds)
        {
            errors.Add(MatchTimerValidationError.DayDiscussionOutOfRange);
            messages.Add($"낮 토론 시간은 {MinDayDiscussionSeconds}~{MaxDayDiscussionSeconds}초 범위여야 합니다.");
        }

        if (NightSeconds < MinNightSeconds || NightSeconds > MaxNightSeconds)
        {
            errors.Add(MatchTimerValidationError.NightOutOfRange);
            messages.Add($"밤 행동 시간은 {MinNightSeconds}~{MaxNightSeconds}초 범위여야 합니다.");
        }

        if (DayVoteSeconds < MinDayVoteSeconds || DayVoteSeconds > MaxDayVoteSeconds)
        {
            errors.Add(MatchTimerValidationError.DayVoteOutOfRange);
            messages.Add($"처형 투표 시간은 {MinDayVoteSeconds}~{MaxDayVoteSeconds}초 범위여야 합니다.");
        }

        if (float.IsNaN(RoleAssignSeconds) || float.IsInfinity(RoleAssignSeconds) ||
            RoleAssignSeconds < MinRoleAssignSeconds || RoleAssignSeconds > MaxRoleAssignSeconds)
        {
            errors.Add(MatchTimerValidationError.RoleAssignOutOfRange);
            messages.Add($"역할 배정 시간은 {MinRoleAssignSeconds:0.#}~{MaxRoleAssignSeconds:0.#}초 범위여야 합니다.");
        }

        if (ResultSeconds < MinResultSeconds || ResultSeconds > MaxResultSeconds)
        {
            errors.Add(MatchTimerValidationError.ResultOutOfRange);
            messages.Add($"결과 표시 시간은 {MinResultSeconds}~{MaxResultSeconds}초 범위여야 합니다.");
        }

        return new MatchTimerValidationResult(errors.Count == 0, errors, messages);
    }

    public MatchTimerConfig ClampToValidRange()
    {
        var safeRoleAssign = float.IsNaN(RoleAssignSeconds) || float.IsInfinity(RoleAssignSeconds)
            ? DefaultRoleAssignSeconds
            : Math.Clamp(RoleAssignSeconds, MinRoleAssignSeconds, MaxRoleAssignSeconds);

        return new MatchTimerConfig(
            DayDiscussionSeconds: Math.Clamp(DayDiscussionSeconds, MinDayDiscussionSeconds, MaxDayDiscussionSeconds),
            NightSeconds: Math.Clamp(NightSeconds, MinNightSeconds, MaxNightSeconds),
            DayVoteSeconds: Math.Clamp(DayVoteSeconds, MinDayVoteSeconds, MaxDayVoteSeconds),
            RoleAssignSeconds: safeRoleAssign,
            ResultSeconds: Math.Clamp(ResultSeconds, MinResultSeconds, MaxResultSeconds));
    }

    public MatchTimerConfig AdjustDayDiscussion(int deltaSeconds) =>
        (this with { DayDiscussionSeconds = DayDiscussionSeconds + deltaSeconds }).ClampToValidRange();

    public MatchTimerConfig AdjustNight(int deltaSeconds) =>
        (this with { NightSeconds = NightSeconds + deltaSeconds }).ClampToValidRange();

    public MatchTimerConfig AdjustDayVote(int deltaSeconds) =>
        (this with { DayVoteSeconds = DayVoteSeconds + deltaSeconds }).ClampToValidRange();

    /// <summary>
    /// 남은 초를 MM:SS 형식(예: 300 -> "05:00", 120 -> "02:00", 45 -> "00:45")으로 포맷한다.
    /// </summary>
    public static string FormatClock(float remainingSeconds)
    {
        var totalSeconds = remainingSeconds <= 0f || float.IsNaN(remainingSeconds) || float.IsInfinity(remainingSeconds)
            ? 0
            : (int)MathF.Ceiling(remainingSeconds);

        return FormatClockSeconds(totalSeconds);
    }

    public static string FormatClockSeconds(int totalSeconds)
    {
        var clamped = Math.Max(0, totalSeconds);
        var minutes = clamped / 60;
        var seconds = clamped % 60;
        return $"{minutes:00}:{seconds:00}";
    }

    public static string FormatShortClockSeconds(int totalSeconds)
    {
        var clamped = Math.Max(0, totalSeconds);
        var minutes = clamped / 60;
        var seconds = clamped % 60;
        return $"{minutes}:{seconds:00}";
    }

    public string FormatPresetSummary()
    {
        var presetLabel = DetectPreset() switch
        {
            MatchTimerPreset.Standard => "표준",
            MatchTimerPreset.Fast => "빠름",
            MatchTimerPreset.Test => "테스트",
            _ => "커스텀"
        };

        return $"{presetLabel} (낮 {FormatShortClockSeconds(DayDiscussionSeconds)} / 밤 {FormatShortClockSeconds(NightSeconds)})";
    }

    private bool MatchesCoreDurations(MatchTimerConfig other) =>
        DayDiscussionSeconds == other.DayDiscussionSeconds &&
        NightSeconds == other.NightSeconds &&
        DayVoteSeconds == other.DayVoteSeconds;
}
