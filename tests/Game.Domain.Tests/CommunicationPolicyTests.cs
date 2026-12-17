using Game.Domain;

namespace Game.Domain.Tests;

public sealed class CommunicationPolicyTests
{
    private static (long[] Connected, Dictionary<long, PlayerRoleState> HostRoles) CreateSevenPlayerMatchState(
        params long[] deadIds)
    {
        var deadSet = deadIds.ToHashSet();
        var roles = new Dictionary<long, PlayerRoleState>
        {
            [1] = PlayerRoleState.Create(1, RoleId.Citizen, !deadSet.Contains(1)),
            [2] = PlayerRoleState.Create(2, RoleId.Doctor, !deadSet.Contains(2)),
            [3] = PlayerRoleState.Create(3, RoleId.Police, !deadSet.Contains(3)),
            [4] = PlayerRoleState.Create(4, RoleId.Investigator, !deadSet.Contains(4)),
            [5] = PlayerRoleState.CreateInsane(5, RoleId.Police, !deadSet.Contains(5)),
            [6] = PlayerRoleState.Create(6, RoleId.Mafia, !deadSet.Contains(6)),
            [7] = PlayerRoleState.Create(7, RoleId.Blocker, !deadSet.Contains(7))
        };

        return (roles.Keys.ToArray(), roles);
    }

    #region ChatRoutingPolicy

    [Theory]
    [InlineData(CommunicationPhase.Lobby)]
    [InlineData(CommunicationPhase.Result)]
    public void Chat_LobbyAndResult_AllowsAllPlayersIncludingPreviouslyDeadToPublic(CommunicationPhase phase)
    {
        var (connected, roles) = CreateSevenPlayerMatchState(deadIds: [1, 6]);

        var result = ChatRoutingPolicy.Resolve(phase, senderPlayerId: 1, "수고하셨습니다!", connected, roles);

        Assert.True(result.IsAllowed);
        Assert.Equal(ChatChannel.Public, result.Channel);
        Assert.Equal(connected.OrderBy(x => x).ToArray(), result.RecipientPlayerIds);
    }

    [Theory]
    [InlineData(CommunicationPhase.DayDiscussion)]
    [InlineData(CommunicationPhase.DayVote)]
    public void Chat_DayPhases_AlivePlayerBroadcastsToAllConnected(CommunicationPhase phase)
    {
        var (connected, roles) = CreateSevenPlayerMatchState(deadIds: [1]);

        var result = ChatRoutingPolicy.Resolve(phase, senderPlayerId: 3, "6번 의심됩니다", connected, roles);

        Assert.True(result.IsAllowed);
        Assert.Equal(ChatChannel.Public, result.Channel);
        Assert.Equal(7, result.RecipientPlayerIds.Count);
    }

    [Theory]
    [InlineData(CommunicationPhase.DayDiscussion)]
    [InlineData(CommunicationPhase.DayVote)]
    [InlineData(CommunicationPhase.Night)]
    public void Chat_DeadPlayerDuringActiveMatch_IsolatedStrictlyToDeadSpectators(CommunicationPhase phase)
    {
        // 1(시민)과 6(범고래)가 탈락한 상태 -> 6(탈락 포식자)이 밤에 채팅해도 생존 포식자(7)에게 절대 전달되지 않고 관전자(1, 6)끼리만 수신
        var (connected, roles) = CreateSevenPlayerMatchState(deadIds: [1, 6]);

        var result = ChatRoutingPolicy.Resolve(phase, senderPlayerId: 6, "관전 채팅 테스트", connected, roles);

        Assert.True(result.IsAllowed);
        Assert.Equal(ChatChannel.Spectator, result.Channel);
        Assert.Equal([1L, 6L], result.RecipientPlayerIds);
        Assert.DoesNotContain(7L, result.RecipientPlayerIds);
        Assert.DoesNotContain(2L, result.RecipientPlayerIds);
    }

    [Theory]
    [InlineData(6)] // Mafia (범고래)
    [InlineData(7)] // Blocker (레오파드 물범)
    public void Chat_NightPhase_AlivePredatorsUsePredatorNightChannelWithZeroLeakToCitizensOrInsane(long predatorId)
    {
        var (connected, roles) = CreateSevenPlayerMatchState();

        var result = ChatRoutingPolicy.Resolve(
            CommunicationPhase.Night,
            senderPlayerId: predatorId,
            rawMessage: "2번 하프 물범부터 노리자",
            connected,
            roles);

        Assert.True(result.IsAllowed);
        Assert.Equal(ChatChannel.PredatorNight, result.Channel);
        Assert.Equal([6L, 7L], result.RecipientPlayerIds);
        Assert.DoesNotContain(1L, result.RecipientPlayerIds); // Citizen 제외
        Assert.DoesNotContain(5L, result.RecipientPlayerIds); // Insane(점박이 물범) 절대 제외
    }

    [Theory]
    [InlineData(1)] // Citizen
    [InlineData(2)] // Doctor
    [InlineData(3)] // Police
    [InlineData(4)] // Investigator
    [InlineData(5)] // Insane (시민 진영 판정)
    public void Chat_NightPhase_CitizensAndInsaneAreBlockedFromChatting(long citizenSideId)
    {
        var (connected, roles) = CreateSevenPlayerMatchState();

        var result = ChatRoutingPolicy.Resolve(
            CommunicationPhase.Night,
            senderPlayerId: citizenSideId,
            rawMessage: "밤에 채팅 시도",
            connected,
            roles);

        Assert.False(result.IsAllowed);
        Assert.Empty(result.RecipientPlayerIds);
    }

    [Fact]
    public void Chat_EmptyOrWhitespaceMessage_DeniedAndLongMessageClamped()
    {
        var (connected, roles) = CreateSevenPlayerMatchState();

        var empty = ChatRoutingPolicy.Resolve(CommunicationPhase.Lobby, 1, "   \r\n  ", connected, roles);
        Assert.False(empty.IsAllowed);

        var longText = new string('가', ChatRoutingPolicy.MaxMessageLength + 50);
        var clamped = ChatRoutingPolicy.Resolve(CommunicationPhase.Lobby, 1, longText, connected, roles);
        Assert.True(clamped.IsAllowed);
        Assert.Equal(ChatRoutingPolicy.MaxMessageLength, clamped.SanitizedMessage.Length);
    }

    #endregion

    #region QuickPingPolicy

    [Theory]
    [InlineData(QuickPingType.Suspect)]
    [InlineData(QuickPingType.Innocent)]
    [InlineData(QuickPingType.Agree)]
    [InlineData(QuickPingType.Question)]
    public void QuickPing_AlivePlayerInDayDiscussion_AllowsTacticalPingWithTarget(QuickPingType pingType)
    {
        var (connected, roles) = CreateSevenPlayerMatchState();

        var result = QuickPingPolicy.Validate(
            CommunicationPhase.DayDiscussion,
            senderPlayerId: 2,
            pingType: pingType,
            requestedTargetPlayerId: 6,
            connected,
            roles);

        Assert.True(result.IsAllowed);
        Assert.Equal(6L, result.ResolvedTargetPlayerId);
        Assert.False(result.IsFromSpectator);
    }

    [Theory]
    [InlineData(QuickPingType.Suspect)]
    [InlineData(QuickPingType.Innocent)]
    [InlineData(QuickPingType.Agree)]
    [InlineData(QuickPingType.Question)]
    public void QuickPing_DeadSpectatorDuringMatch_BlocksTacticalPings(QuickPingType tacticalPing)
    {
        var (connected, roles) = CreateSevenPlayerMatchState(deadIds: [1]);

        var result = QuickPingPolicy.Validate(
            CommunicationPhase.DayDiscussion,
            senderPlayerId: 1,
            pingType: tacticalPing,
            requestedTargetPlayerId: 6,
            connected,
            roles);

        Assert.False(result.IsAllowed);
    }

    [Theory]
    [InlineData(QuickPingType.Laugh)]
    [InlineData(QuickPingType.Clap)]
    public void QuickPing_DeadSpectatorDuringMatch_AllowsReactionEmoticonOnlyAndStripsTarget(QuickPingType reactionPing)
    {
        var (connected, roles) = CreateSevenPlayerMatchState(deadIds: [1]);

        // 탈락자가 리액션 이모티콘에 타깃 ID를 실어 보내도 강제로 null 제거되어야 한다.
        var result = QuickPingPolicy.Validate(
            CommunicationPhase.DayDiscussion,
            senderPlayerId: 1,
            pingType: reactionPing,
            requestedTargetPlayerId: 6,
            connected,
            roles);

        Assert.True(result.IsAllowed);
        Assert.True(result.IsFromSpectator);
        Assert.Null(result.ResolvedTargetPlayerId);
    }

    [Fact]
    public void QuickPing_NightPhase_BlocksTacticalPingsButAllowsReactions()
    {
        var (connected, roles) = CreateSevenPlayerMatchState();

        var tactical = QuickPingPolicy.Validate(
            CommunicationPhase.Night, 2, QuickPingType.Suspect, 6, connected, roles);
        var reaction = QuickPingPolicy.Validate(
            CommunicationPhase.Night, 2, QuickPingType.Laugh, 6, connected, roles);

        Assert.False(tactical.IsAllowed);
        Assert.True(reaction.IsAllowed);
        Assert.Null(reaction.ResolvedTargetPlayerId);
    }

    #endregion
}
