using Game.Domain;
using Xunit;

namespace Game.Domain.Tests;

public sealed class MatchTimingAndSkipPolicyTests
{
    #region MatchTimerConfig Tests

    [Fact]
    public void StandardPreset_MatchesRealMatchDefaults()
    {
        var standard = MatchTimerConfig.Standard;

        Assert.Equal(300, standard.DayDiscussionSeconds);
        Assert.Equal(120, standard.NightSeconds);
        Assert.Equal(45, standard.DayVoteSeconds);
        Assert.Equal(2.8f, standard.RoleAssignSeconds);
        Assert.Equal(MatchTimerPreset.Standard, standard.DetectPreset());
        Assert.True(standard.Validate().IsValid);
        Assert.Equal("표준 (낮 5:00 / 밤 2:00)", standard.FormatPresetSummary());
    }

    [Fact]
    public void FastAndTestPresets_AreValidAndDetectedCorrectly()
    {
        var fast = MatchTimerConfig.FromPreset(MatchTimerPreset.Fast);
        Assert.Equal(90, fast.DayDiscussionSeconds);
        Assert.Equal(45, fast.NightSeconds);
        Assert.Equal(30, fast.DayVoteSeconds);
        Assert.Equal(MatchTimerPreset.Fast, fast.DetectPreset());
        Assert.True(fast.Validate().IsValid);
        Assert.Equal("빠름 (낮 1:30 / 밤 0:45)", fast.FormatPresetSummary());

        var test = MatchTimerConfig.FromPreset(MatchTimerPreset.Test);
        Assert.Equal(30, test.DayDiscussionSeconds);
        Assert.Equal(20, test.NightSeconds);
        Assert.Equal(20, test.DayVoteSeconds);
        Assert.Equal(MatchTimerPreset.Test, test.DetectPreset());
        Assert.True(test.Validate().IsValid);
        Assert.Equal("테스트 (낮 0:30 / 밤 0:20)", test.FormatPresetSummary());
    }

    [Theory]
    [InlineData(29, 120, 45, MatchTimerValidationError.DayDiscussionOutOfRange)]
    [InlineData(601, 120, 45, MatchTimerValidationError.DayDiscussionOutOfRange)]
    [InlineData(300, 19, 45, MatchTimerValidationError.NightOutOfRange)]
    [InlineData(300, 301, 45, MatchTimerValidationError.NightOutOfRange)]
    [InlineData(300, 120, 14, MatchTimerValidationError.DayVoteOutOfRange)]
    [InlineData(300, 120, 121, MatchTimerValidationError.DayVoteOutOfRange)]
    public void Validate_OutOfRangeValues_ReturnsExpectedError(
        int daySeconds,
        int nightSeconds,
        int voteSeconds,
        MatchTimerValidationError expectedError)
    {
        var config = new MatchTimerConfig(daySeconds, nightSeconds, voteSeconds);

        var result = config.Validate();

        Assert.False(result.IsValid);
        Assert.Contains(expectedError, result.Errors);
    }

    [Fact]
    public void Validate_BoundaryMinAndMaxValues_Pass()
    {
        var minConfig = new MatchTimerConfig(30, 20, 15, 1.0f, 5);
        var maxConfig = new MatchTimerConfig(600, 300, 120, 15.0f, 60);

        Assert.True(minConfig.Validate().IsValid);
        Assert.True(maxConfig.Validate().IsValid);
    }

    [Fact]
    public void AdjustAndClamp_KeepsValuesWithinValidRangeAndDetectsCustom()
    {
        var lowered = MatchTimerConfig.Standard.AdjustDayDiscussion(-1000).AdjustNight(-1000).AdjustDayVote(-1000);
        Assert.Equal(MatchTimerConfig.MinDayDiscussionSeconds, lowered.DayDiscussionSeconds);
        Assert.Equal(MatchTimerConfig.MinNightSeconds, lowered.NightSeconds);
        Assert.Equal(MatchTimerConfig.MinDayVoteSeconds, lowered.DayVoteSeconds);

        var raised = MatchTimerConfig.Standard.AdjustDayDiscussion(+1000).AdjustNight(+1000).AdjustDayVote(+1000);
        Assert.Equal(MatchTimerConfig.MaxDayDiscussionSeconds, raised.DayDiscussionSeconds);
        Assert.Equal(MatchTimerConfig.MaxNightSeconds, raised.NightSeconds);
        Assert.Equal(MatchTimerConfig.MaxDayVoteSeconds, raised.DayVoteSeconds);
        Assert.Equal(MatchTimerPreset.Custom, raised.DetectPreset());
    }

    [Theory]
    [InlineData(300f, "05:00")]
    [InlineData(120f, "02:00")]
    [InlineData(45f, "00:45")]
    [InlineData(59.1f, "01:00")]
    [InlineData(0.2f, "00:01")]
    [InlineData(0f, "00:00")]
    [InlineData(-5f, "00:00")]
    public void FormatClock_FormatsMmSsAccurately(float seconds, string expected)
    {
        Assert.Equal(expected, MatchTimerConfig.FormatClock(seconds));
    }

    #endregion

    #region EarlyVoteSkipPolicy Tests

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 3)]
    [InlineData(6, 4)]
    [InlineData(7, 4)]
    [InlineData(8, 5)]
    [InlineData(12, 7)]
    public void GetRequiredMajorityCount_MatchesStrictMajorityFormula(int aliveCount, int expectedMajority)
    {
        Assert.Equal(expectedMajority, EarlyVoteSkipPolicy.GetRequiredMajorityCount(aliveCount));
    }

    [Fact]
    public void TrySetAgreement_FiveAlivePlayers_ReachesThresholdAtThreeAndSupportsCancel()
    {
        var states = CreateStates(
            (1, RoleId.Citizen, true),
            (2, RoleId.Doctor, true),
            (3, RoleId.Police, true),
            (4, RoleId.Insane, true),
            (5, RoleId.Mafia, true));

        var agreed = new List<long>();

        var r1 = EarlyVoteSkipPolicy.TrySetAgreement(CommunicationPhase.DayDiscussion, 1, true, agreed, states);
        Assert.True(r1.IsAllowed);
        Assert.True(r1.IsAgreedNow);
        Assert.Equal(1, r1.Snapshot.AgreedCount);
        Assert.Equal(3, r1.Snapshot.RequiredCount);
        Assert.False(r1.Snapshot.ThresholdReached);

        // 중복 동의는 1명으로만 집계되어야 함
        var r1Dup = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 1, true, r1.Snapshot.AgreedPlayerIds, states);
        Assert.True(r1Dup.IsAllowed);
        Assert.Equal(1, r1Dup.Snapshot.AgreedCount);
        Assert.False(r1Dup.Snapshot.ThresholdReached);

        var r2 = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 2, true, r1Dup.Snapshot.AgreedPlayerIds, states);
        Assert.Equal(2, r2.Snapshot.AgreedCount);
        Assert.False(r2.Snapshot.ThresholdReached);

        // 동의 취소 시 1명으로 감소
        var r2Cancel = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 2, false, r2.Snapshot.AgreedPlayerIds, states);
        Assert.True(r2Cancel.IsAllowed);
        Assert.False(r2Cancel.IsAgreedNow);
        Assert.Equal(1, r2Cancel.Snapshot.AgreedCount);
        Assert.False(r2Cancel.Snapshot.ThresholdReached);

        // 2명 추가 동의 -> 총 3/3 도달 -> 즉시 조기 투표 전환 조건 충족
        var r3 = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 3, true, r2Cancel.Snapshot.AgreedPlayerIds, states);
        var r4 = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 4, true, r3.Snapshot.AgreedPlayerIds, states);
        Assert.True(r4.IsAllowed);
        Assert.Equal(3, r4.Snapshot.AgreedCount);
        Assert.Equal(3, r4.Snapshot.RequiredCount);
        Assert.True(r4.Snapshot.ThresholdReached);
    }

    [Fact]
    public void TrySetAgreement_DeadPlayer_IsBlockedAndExcludedFromMajority()
    {
        var states = CreateStates(
            (1, RoleId.Citizen, true),
            (2, RoleId.Doctor, true),
            (3, RoleId.Police, true),
            (4, RoleId.Insane, true),
            (5, RoleId.Mafia, false)); // 탈락자

        // 4명 생존 -> 과반은 3명
        var deadAttempt = EarlyVoteSkipPolicy.TrySetAgreement(
            CommunicationPhase.DayDiscussion, 5, true, new long[] { 1, 2 }, states);

        Assert.False(deadAttempt.IsAllowed);
        Assert.False(deadAttempt.IsAgreedNow);
        Assert.Equal(2, deadAttempt.Snapshot.AgreedCount);
        Assert.Equal(3, deadAttempt.Snapshot.RequiredCount);
        Assert.Equal(4, deadAttempt.Snapshot.AliveCount);
        Assert.False(deadAttempt.Snapshot.ThresholdReached);
        Assert.DoesNotContain(5L, deadAttempt.Snapshot.AgreedPlayerIds);
    }

    [Theory]
    [InlineData(CommunicationPhase.Lobby)]
    [InlineData(CommunicationPhase.RoleAssign)]
    [InlineData(CommunicationPhase.Night)]
    [InlineData(CommunicationPhase.DayVote)]
    [InlineData(CommunicationPhase.Result)]
    public void TrySetAgreement_NonDiscussionPhase_IsBlocked(CommunicationPhase phase)
    {
        var states = CreateStates(
            (1, RoleId.Citizen, true),
            (2, RoleId.Doctor, true),
            (3, RoleId.Police, true),
            (4, RoleId.Insane, true),
            (5, RoleId.Mafia, true));

        var result = EarlyVoteSkipPolicy.TrySetAgreement(phase, 1, true, Array.Empty<long>(), states);

        Assert.False(result.IsAllowed);
        Assert.False(result.Snapshot.ThresholdReached);
    }

    [Fact]
    public void Evaluate_FiltersOutPreviouslyAgreedPlayerWhoDiedOrDisconnected()
    {
        var states = CreateStates(
            (1, RoleId.Citizen, true),
            (2, RoleId.Doctor, true),
            (3, RoleId.Police, true),
            (4, RoleId.Insane, false),
            (5, RoleId.Mafia, true));

        // 4명 생존(1,2,3,5) -> 과반 3명. 탈락자 4가 목록에 남아있어도 집계에서 제외
        var snapshot = EarlyVoteSkipPolicy.Evaluate(
            CommunicationPhase.DayDiscussion,
            new long[] { 1, 2, 4 },
            states);

        Assert.Equal(4, snapshot.AliveCount);
        Assert.Equal(3, snapshot.RequiredCount);
        Assert.Equal(2, snapshot.AgreedCount);
        Assert.False(snapshot.ThresholdReached);
        Assert.Equal(new long[] { 1, 2 }, snapshot.AgreedPlayerIds);
    }

    private static Dictionary<long, PlayerRoleState> CreateStates(
        params (long Id, RoleId Role, bool Alive)[] entries)
    {
        var map = new Dictionary<long, PlayerRoleState>();
        foreach (var (id, role, alive) in entries)
        {
            var display = role == RoleId.Insane ? RoleId.Police : role;
            map[id] = new PlayerRoleState(id, role, display, alive);
        }

        return map;
    }

    #endregion
}
