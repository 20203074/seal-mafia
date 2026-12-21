using Game.Domain;
using Xunit;

namespace Game.Domain.Tests;

public sealed class VoiceRoutingPolicyTests
{
    [Theory]
    [InlineData(CommunicationPhase.Lobby)]
    [InlineData(CommunicationPhase.RoleAssign)]
    [InlineData(CommunicationPhase.Result)]
    public void LobbyRoleAssignResult_AllPlayersSharePublicVoice(CommunicationPhase phase)
    {
        var decision = VoiceRoutingPolicy.EvaluatePair(
            phase,
            senderAlive: false,
            senderTrueRole: RoleId.Mafia,
            receiverAlive: true,
            receiverTrueRole: RoleId.Citizen,
            allowNightPredatorVoice: false);

        Assert.True(decision.CanDeliver);
        Assert.Equal(VoiceChannelKind.Public, decision.Channel);
    }

    [Theory]
    [InlineData(CommunicationPhase.DayDiscussion)]
    [InlineData(CommunicationPhase.DayVote)]
    public void DayPhases_AliveSpeakerHeardByBothAliveAndDead(CommunicationPhase phase)
    {
        var toAlive = VoiceRoutingPolicy.EvaluatePair(phase, true, RoleId.Police, true, RoleId.Mafia, true);
        var toDead = VoiceRoutingPolicy.EvaluatePair(phase, true, RoleId.Police, false, RoleId.Citizen, true);

        Assert.True(toAlive.CanDeliver);
        Assert.Equal(VoiceChannelKind.Public, toAlive.Channel);
        Assert.True(toDead.CanDeliver);
        Assert.Equal(VoiceChannelKind.Public, toDead.Channel);
    }

    [Theory]
    [InlineData(CommunicationPhase.DayDiscussion)]
    [InlineData(CommunicationPhase.DayVote)]
    public void DayPhases_DeadSpeakerIsolatedToSpectatorsOnly(CommunicationPhase phase)
    {
        var toDead = VoiceRoutingPolicy.EvaluatePair(phase, false, RoleId.Citizen, false, RoleId.Doctor, true);
        var toAlive = VoiceRoutingPolicy.EvaluatePair(phase, false, RoleId.Citizen, true, RoleId.Police, true);

        Assert.True(toDead.CanDeliver);
        Assert.Equal(VoiceChannelKind.SpectatorOnly, toDead.Channel);
        Assert.False(toAlive.CanDeliver);
        Assert.Equal(VoiceChannelKind.Muted, toAlive.Channel);
    }

    [Theory]
    [InlineData(RoleId.Citizen)]
    [InlineData(RoleId.Investigator)]
    [InlineData(RoleId.Doctor)]
    [InlineData(RoleId.Police)]
    [InlineData(RoleId.Insane)]
    public void NightPhase_AliveCitizensIncludingInsane_AreCompletelyMuted(RoleId citizenRole)
    {
        var toCitizen = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, citizenRole, true, RoleId.Citizen, allowNightPredatorVoice: true);
        var toPredator = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, citizenRole, true, RoleId.Mafia, allowNightPredatorVoice: true);
        var fromPredator = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Mafia, true, citizenRole, allowNightPredatorVoice: true);

        Assert.False(toCitizen.CanDeliver);
        Assert.Equal(VoiceChannelKind.Muted, toCitizen.Channel);
        Assert.False(toPredator.CanDeliver);
        Assert.Equal(VoiceChannelKind.Muted, toPredator.Channel);
        Assert.False(fromPredator.CanDeliver);
        Assert.Equal(VoiceChannelKind.Muted, fromPredator.Channel);
    }

    [Fact]
    public void NightPhase_PredatorVoiceOn_AllowsAlivePredatorsOnlyAndBlocksDeadAndCitizens()
    {
        var mafiaToBlocker = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Mafia, true, RoleId.Blocker, allowNightPredatorVoice: true);
        var blockerToMafia = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Blocker, true, RoleId.Mafia, allowNightPredatorVoice: true);
        var mafiaToDeadPredator = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Mafia, false, RoleId.Blocker, allowNightPredatorVoice: true);
        var mafiaToDeadCitizen = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Mafia, false, RoleId.Citizen, allowNightPredatorVoice: true);
        var deadToDead = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, false, RoleId.Citizen, false, RoleId.Doctor, allowNightPredatorVoice: true);
        var deadToMafia = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, false, RoleId.Citizen, true, RoleId.Mafia, allowNightPredatorVoice: true);

        Assert.True(mafiaToBlocker.CanDeliver);
        Assert.Equal(VoiceChannelKind.PredatorNightWhisper, mafiaToBlocker.Channel);
        Assert.True(blockerToMafia.CanDeliver);
        Assert.Equal(VoiceChannelKind.PredatorNightWhisper, blockerToMafia.Channel);

        Assert.False(mafiaToDeadPredator.CanDeliver);
        Assert.False(mafiaToDeadCitizen.CanDeliver);
        Assert.True(deadToDead.CanDeliver);
        Assert.Equal(VoiceChannelKind.SpectatorOnly, deadToDead.Channel);
        Assert.False(deadToMafia.CanDeliver);
    }

    [Fact]
    public void NightPhase_PredatorVoiceOff_BlocksPredatorWhisperWhileKeepingSpectatorsIsolated()
    {
        var mafiaToBlocker = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, true, RoleId.Mafia, true, RoleId.Blocker, allowNightPredatorVoice: false);
        var deadToDead = VoiceRoutingPolicy.EvaluatePair(CommunicationPhase.Night, false, RoleId.Citizen, false, RoleId.Doctor, allowNightPredatorVoice: false);

        Assert.False(mafiaToBlocker.CanDeliver);
        Assert.Equal(VoiceChannelKind.Muted, mafiaToBlocker.Channel);

        Assert.True(deadToDead.CanDeliver);
        Assert.Equal(VoiceChannelKind.SpectatorOnly, deadToDead.Channel);
    }

    [Fact]
    public void HotMicCutoff_TriggersOnlyOnNightToDayAndBlocksFirstOneSecond()
    {
        Assert.True(VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(CommunicationPhase.Night, CommunicationPhase.DayDiscussion));
        Assert.True(VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(CommunicationPhase.Night, CommunicationPhase.DayVote));
        Assert.False(VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(CommunicationPhase.DayDiscussion, CommunicationPhase.DayVote));
        Assert.False(VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(CommunicationPhase.RoleAssign, CommunicationPhase.Night));
        Assert.False(VoiceRoutingPolicy.ShouldTriggerHotMicCutoff(CommunicationPhase.Lobby, CommunicationPhase.RoleAssign));

        Assert.True(VoiceRoutingPolicy.IsInHotMicCutoffWindow(0.0));
        Assert.True(VoiceRoutingPolicy.IsInHotMicCutoffWindow(0.5));
        Assert.True(VoiceRoutingPolicy.IsInHotMicCutoffWindow(0.99));
        Assert.False(VoiceRoutingPolicy.IsInHotMicCutoffWindow(1.0));
        Assert.False(VoiceRoutingPolicy.IsInHotMicCutoffWindow(2.5));
    }

    [Fact]
    public void ResolveRelay_EnforcesHotMicCutoffAndExactRecipientIsolation()
    {
        var states = new Dictionary<long, PlayerRoleState>
        {
            [1] = new(1, RoleId.Mafia, RoleId.Mafia, isAlive: true),
            [2] = new(2, RoleId.Blocker, RoleId.Blocker, isAlive: true),
            [3] = new(3, RoleId.Insane, RoleId.Police, isAlive: true),
            [4] = new(4, RoleId.Doctor, RoleId.Doctor, isAlive: true),
            [5] = new(5, RoleId.Citizen, RoleId.Citizen, isAlive: false),
            [6] = new(6, RoleId.Investigator, RoleId.Investigator, isAlive: false)
        };
        var connected = states.Keys.ToArray();

        // 밤 포식자 밀담 ON: Mafia(1) -> 오직 Blocker(2)에게만 전달 (Insane(3), Doctor(4), Dead(5,6) 제외)
        var nightWhisper = VoiceRoutingPolicy.ResolveRelay(
            CommunicationPhase.Night, 1, connected, states, allowNightPredatorVoice: true);
        Assert.True(nightWhisper.CanSend);
        Assert.Equal(VoiceChannelKind.PredatorNightWhisper, nightWhisper.Channel);
        Assert.Equal(new long[] { 2 }, nightWhisper.RecipientPlayerIds);

        // 밤 관전자(5) -> 오직 다른 관전자(6)에게만 전달
        var nightSpectator = VoiceRoutingPolicy.ResolveRelay(
            CommunicationPhase.Night, 5, connected, states, allowNightPredatorVoice: true);
        Assert.True(nightSpectator.CanSend);
        Assert.Equal(VoiceChannelKind.SpectatorOnly, nightSpectator.Channel);
        Assert.Equal(new long[] { 6 }, nightSpectator.RecipientPlayerIds);

        // 밤->낮 직후 0.4초: Hot-Mic 차단
        var hotMicBlocked = VoiceRoutingPolicy.ResolveRelay(
            CommunicationPhase.DayDiscussion, 1, connected, states, allowNightPredatorVoice: true, secondsSinceNightToDayTransition: 0.4);
        Assert.False(hotMicBlocked.CanSend);
        Assert.Equal(VoiceChannelKind.Muted, hotMicBlocked.Channel);
        Assert.Empty(hotMicBlocked.RecipientPlayerIds);

        // 밤->낮 1.0초 이후: 생존자(1) -> 본인 제외한 모든 피어(2,3,4,5,6) Public 전달
        var dayAllowed = VoiceRoutingPolicy.ResolveRelay(
            CommunicationPhase.DayDiscussion, 1, connected, states, allowNightPredatorVoice: true, secondsSinceNightToDayTransition: 1.05);
        Assert.True(dayAllowed.CanSend);
        Assert.Equal(VoiceChannelKind.Public, dayAllowed.Channel);
        Assert.Equal(new long[] { 2, 3, 4, 5, 6 }, dayAllowed.RecipientPlayerIds);
    }

    [Fact]
    public void DefaultVoiceRoomSettings_HasNightPredatorVoiceEnabled()
    {
        Assert.True(VoiceRoomSettings.Default.AllowNightPredatorVoice);
    }
}
