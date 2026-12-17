using Game.Domain;

namespace Game.Domain.Tests;

public sealed class DayVoteResolverTests
{
    [Fact]
    public void Resolve_SingleHighestVote_EliminatesTargetAndUpdatesState()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.CreateInsane(5, RoleId.Investigator)
        };

        var votes = new[]
        {
            new DayVote(VoterPlayerId: 1, TargetPlayerId: 4),
            new DayVote(VoterPlayerId: 2, TargetPlayerId: 4),
            new DayVote(VoterPlayerId: 3, TargetPlayerId: 5),
            new DayVote(VoterPlayerId: 4, TargetPlayerId: 1)
        };

        var result = new DayVoteResolver().Resolve(players, votes);

        Assert.Equal(4L, result.EliminatedPlayerId);
        Assert.False(result.IsTie);
        Assert.False(result.IsSkipped);
        Assert.Empty(result.TiedPlayerIds);
        Assert.Equal(2, result.VoteCounts[4]);
        Assert.False(result.UpdatedPlayers[4].IsAlive);

        var winResult = new WinConditionEvaluator().Evaluate(result.UpdatedPlayers.Values);
        Assert.True(winResult.IsGameOver);
        Assert.Equal(GameOutcome.CitizenWin, winResult.Outcome);
        Assert.Equal(Faction.Citizen, winResult.WinningFaction);
    }

    [Fact]
    public void Resolve_TieBetweenCandidates_EliminatesNobody()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Police)
        };

        var votes = new[]
        {
            new DayVote(VoterPlayerId: 1, TargetPlayerId: 3),
            new DayVote(VoterPlayerId: 2, TargetPlayerId: 3),
            new DayVote(VoterPlayerId: 3, TargetPlayerId: 1),
            new DayVote(VoterPlayerId: 4, TargetPlayerId: 1)
        };

        var result = new DayVoteResolver().Resolve(players, votes);

        Assert.Null(result.EliminatedPlayerId);
        Assert.True(result.IsTie);
        Assert.False(result.IsSkipped);
        Assert.Equal([1L, 3L], result.TiedPlayerIds);
        Assert.All(result.UpdatedPlayers.Values, p => Assert.True(p.IsAlive));
    }

    [Fact]
    public void Resolve_SkipMajority_EliminatesNobodyAndMarksSkipped()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Citizen)
        };

        var votes = new[]
        {
            new DayVote(VoterPlayerId: 1, TargetPlayerId: null),
            new DayVote(VoterPlayerId: 2, TargetPlayerId: null),
            new DayVote(VoterPlayerId: 3, TargetPlayerId: null),
            new DayVote(VoterPlayerId: 4, TargetPlayerId: 5),
            new DayVote(VoterPlayerId: 5, TargetPlayerId: 4)
        };

        var result = new DayVoteResolver().Resolve(players, votes);

        Assert.Null(result.EliminatedPlayerId);
        Assert.False(result.IsTie);
        Assert.True(result.IsSkipped);
        Assert.Equal(3, result.SkipVoteCount);
        Assert.All(result.UpdatedPlayers.Values, p => Assert.True(p.IsAlive));
    }

    [Fact]
    public void Resolve_SkipTiesWithTopCandidate_MarksTieAndEliminatesNobody()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia)
        };

        var votes = new[]
        {
            new DayVote(VoterPlayerId: 1, TargetPlayerId: 4),
            new DayVote(VoterPlayerId: 2, TargetPlayerId: 4),
            new DayVote(VoterPlayerId: 3, TargetPlayerId: null),
            new DayVote(VoterPlayerId: 4, TargetPlayerId: null)
        };

        var result = new DayVoteResolver().Resolve(players, votes);

        Assert.Null(result.EliminatedPlayerId);
        Assert.True(result.IsTie);
        Assert.False(result.IsSkipped);
        Assert.Equal([4L], result.TiedPlayerIds);
        Assert.Equal(2, result.SkipVoteCount);
    }

    [Fact]
    public void Resolve_IgnoresDeadVoterDeadTargetSelfVoteAndUsesLatestVote()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Citizen, isAlive: false)
        };

        var votes = new[]
        {
            new DayVote(VoterPlayerId: 4, TargetPlayerId: 3), // 사망자 투표 무효
            new DayVote(VoterPlayerId: 1, TargetPlayerId: 4), // 사망자 대상 투표 무효
            new DayVote(VoterPlayerId: 3, TargetPlayerId: 3), // 자기 자신 투표 무효
            new DayVote(VoterPlayerId: 2, TargetPlayerId: 1), // 최초 투표
            new DayVote(VoterPlayerId: 2, TargetPlayerId: 3)  // 최신 투표로 덮어쓰기
        };

        var result = new DayVoteResolver().Resolve(players, votes);

        Assert.Equal(3L, result.EliminatedPlayerId);
        Assert.Equal(1, result.VoteCounts[3]);
        Assert.False(result.VoteCounts.ContainsKey(1));
        Assert.False(result.UpdatedPlayers[3].IsAlive);
    }
}
