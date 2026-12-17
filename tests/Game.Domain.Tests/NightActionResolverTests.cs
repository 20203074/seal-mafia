using Game.Domain;

namespace Game.Domain.Tests;

public sealed class NightActionResolverTests
{
    private sealed class FixedRandom(int fixedValue) : IRandom
    {
        public int Next(int maxValue)
        {
            if (maxValue <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxValue));
            }

            return fixedValue % maxValue;
        }
    }

    #region Role, Faction, PlayerRoleState & RolePresetTable

    [Theory]
    [InlineData(RoleId.Citizen, Faction.Citizen)]
    [InlineData(RoleId.Investigator, Faction.Citizen)]
    [InlineData(RoleId.Doctor, Faction.Citizen)]
    [InlineData(RoleId.Police, Faction.Citizen)]
    [InlineData(RoleId.Insane, Faction.Citizen)]
    [InlineData(RoleId.Mafia, Faction.Predator)]
    [InlineData(RoleId.Blocker, Faction.Predator)]
    public void RoleId_GetFaction_MatchesConfirmedSevenSealRoles(RoleId role, Faction expectedFaction)
    {
        Assert.Equal(expectedFaction, role.GetFaction());
    }

    [Theory]
    [InlineData(RoleId.Investigator)]
    [InlineData(RoleId.Doctor)]
    [InlineData(RoleId.Police)]
    public void PlayerRoleState_CreateInsane_AllowsOnlyCitizenSpecialRoles(RoleId disguisedRole)
    {
        var insane = PlayerRoleState.CreateInsane(playerId: 7, disguisedRole: disguisedRole);

        Assert.Equal(RoleId.Insane, insane.TrueRole);
        Assert.Equal(disguisedRole, insane.DisplayRole);
        Assert.Equal(Faction.Citizen, insane.Faction);
        Assert.True(insane.IsInsane);
        Assert.True(insane.CanActAtNight);

        var clientAssignment = insane.ToClientAssignment();
        Assert.Equal(7L, clientAssignment.PlayerId);
        Assert.Equal(disguisedRole, clientAssignment.DisplayRole);
    }

    [Theory]
    [InlineData(RoleId.Citizen)]
    [InlineData(RoleId.Mafia)]
    [InlineData(RoleId.Blocker)]
    [InlineData(RoleId.Insane)]
    public void PlayerRoleState_CreateInsane_RejectsInvalidDisguises(RoleId invalidDisguise)
    {
        Assert.Throws<ArgumentException>(() => PlayerRoleState.CreateInsane(playerId: 7, disguisedRole: invalidDisguise));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void RolePresetTable_FiveToTwelvePlayers_MatchesCountAndStartsInProgress(int playerCount)
    {
        var preset = RolePresetTable.GetPreset(playerCount);

        Assert.Equal(playerCount, preset.Count);
        Assert.Contains(RoleId.Mafia, preset);
        Assert.Contains(RoleId.Insane, preset);

        var playerIds = Enumerable.Range(1, playerCount).Select(i => (long)i).ToArray();
        var assigned = RolePresetTable.AssignRoles(playerIds, seed: 2026);
        var initialEvaluation = new WinConditionEvaluator().Evaluate(assigned);

        Assert.Equal(playerCount, assigned.Count);
        Assert.False(initialEvaluation.IsGameOver);
        Assert.Equal(GameOutcome.InProgress, initialEvaluation.Outcome);
        Assert.True(initialEvaluation.AlivePredatorCount > 0);
        Assert.True(initialEvaluation.AlivePredatorCount < initialEvaluation.AliveCitizenCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(13)]
    public void RolePresetTable_UnsupportedPlayerCounts_ThrowsOutOfRange(int unsupportedCount)
    {
        Assert.False(RolePresetTable.IsSupportedPlayerCount(unsupportedCount));
        Assert.Throws<ArgumentOutOfRangeException>(() => RolePresetTable.GetPreset(unsupportedCount));
    }

    [Fact]
    public void RolePresetTable_FivePlayerPreset_AllowsInsaneToDisguiseAsInvestigatorEvenWhenPresetHasZeroInvestigators()
    {
        var preset = RolePresetTable.GetPreset(5);
        Assert.DoesNotContain(RoleId.Investigator, preset);

        // InsaneDisguisePool[0] == RoleId.Investigator, FixedRandom(0)으로 항상 Investigator 위장 선택 유도
        var assigned = RolePresetTable.AssignRoles([1, 2, 3, 4, 5], new FixedRandom(0));
        var insane = Assert.Single(assigned, p => p.TrueRole == RoleId.Insane);

        Assert.Equal(RoleId.Investigator, insane.DisplayRole);
    }

    #endregion

    #region Doctor Protection (하프 물범 보호)

    [Fact]
    public void Resolve_DoctorProtectsMafiaTarget_TargetSurvivesAndDoctorReceivesSave()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Police),
            PlayerRoleState.CreateInsane(5, RoleId.Investigator)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1), // 하프 물범 -> 시민 보호
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1)  // 범고래 -> 시민 습격
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Empty(result.DeadPlayerIds);
        Assert.True(result.UpdatedPlayers[1].IsAlive);
        Assert.Contains(1L, result.ProtectedPlayerIds);
        Assert.Contains(1L, result.SavedPlayerIds);
        Assert.Equal(1L, result.SelectedMafiaTargetId);

        var doctorResult = result.PrivateResults[2];
        Assert.Equal(NightActionOutcome.Succeeded, doctorResult.Outcome);
        Assert.Equal(RoleId.Doctor, doctorResult.DisplayRole);
        Assert.Equal(1L, doctorResult.TargetPlayerId);
        Assert.True(doctorResult.SavedFromAttack);

        var mafiaResult = result.PrivateResults[3];
        Assert.Equal(NightActionOutcome.Prevented, mafiaResult.Outcome);
        Assert.Equal(1L, mafiaResult.TargetPlayerId);
    }

    [Fact]
    public void Resolve_DoctorSelfProtection_PreventsMafiaKill()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Doctor),
            PlayerRoleState.Create(2, RoleId.Mafia),
            PlayerRoleState.Create(3, RoleId.Citizen)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 1),
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1)
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Empty(result.DeadPlayerIds);
        Assert.True(result.UpdatedPlayers[1].IsAlive);
        Assert.True(result.PrivateResults[1].SavedFromAttack);
    }

    #endregion

    #region Blocker Action Nullification (레오파드 물범 행동 방해)

    [Fact]
    public void Resolve_BlockerBlocksDoctor_ProtectionNullifiedAndTargetDies()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Blocker)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 2), // 레오파드 물범 -> 하프 물범 방해
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1), // 하프 물범 -> 시민 보호 시도
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1)  // 범고래 -> 시민 처치
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Equal([1L], result.DeadPlayerIds);
        Assert.False(result.UpdatedPlayers[1].IsAlive);
        Assert.Contains(2L, result.BlockedPlayerIds);
        Assert.Empty(result.ProtectedPlayerIds);

        var doctorResult = result.PrivateResults[2];
        Assert.Equal(NightActionOutcome.Blocked, doctorResult.Outcome);
        Assert.False(doctorResult.SavedFromAttack);

        Assert.Equal(NightActionOutcome.Succeeded, result.PrivateResults[3].Outcome);
        Assert.Equal(NightActionOutcome.Succeeded, result.PrivateResults[4].Outcome);
    }

    [Fact]
    public void Resolve_BlockerBlocksMafia_KillNullifiedAndTargetSurvives()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Mafia),
            PlayerRoleState.Create(3, RoleId.Blocker)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 2),
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1)
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Empty(result.DeadPlayerIds);
        Assert.Null(result.SelectedMafiaTargetId);
        Assert.True(result.UpdatedPlayers[1].IsAlive);
        Assert.Equal(NightActionOutcome.Blocked, result.PrivateResults[2].Outcome);
    }

    [Fact]
    public void Resolve_BlockerBlocksPoliceAndInvestigator_BothReceiveBlockedWithNoIntel()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Police),
            PlayerRoleState.Create(2, RoleId.Investigator),
            PlayerRoleState.Create(3, RoleId.Blocker),
            PlayerRoleState.Create(4, RoleId.Blocker),
            PlayerRoleState.Create(5, RoleId.Mafia),
            PlayerRoleState.Create(6, RoleId.Citizen)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1),
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 2),
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 5),
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 5),
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 6)
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Equal(NightActionOutcome.Blocked, result.PrivateResults[1].Outcome);
        Assert.Null(result.PrivateResults[1].InvestigatedFaction);

        Assert.Equal(NightActionOutcome.Blocked, result.PrivateResults[2].Outcome);
        Assert.Null(result.PrivateResults[2].TrackedVisitedPlayerId);
    }

    #endregion

    #region Multiple Mafia Single Kill (범고래 2명 이상 단일 처치 판정)

    [Fact]
    public void Resolve_TwoMafiasSelectDifferentTargets_ResolvesSingleKillDeterministically()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia), // 범고래 A -> 1번 지목
            PlayerRoleState.Create(5, RoleId.Mafia)  // 범고래 B -> 2번 지목
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 1),
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 2)
        };

        // 정렬된 동률 후보 [1, 2] 중 인덱스 0 -> 1번 단일 처치 확정
        var firstResult = new NightActionResolver(new FixedRandom(0)).Resolve(players, actions);
        Assert.Equal(1L, firstResult.SelectedMafiaTargetId);
        Assert.Equal([1L], firstResult.DeadPlayerIds);
        Assert.False(firstResult.UpdatedPlayers[1].IsAlive);
        Assert.True(firstResult.UpdatedPlayers[2].IsAlive);
        Assert.Equal(NightActionOutcome.Succeeded, firstResult.PrivateResults[4].Outcome);
        Assert.Equal(NightActionOutcome.NotSelected, firstResult.PrivateResults[5].Outcome);

        // 정렬된 동률 후보 [1, 2] 중 인덱스 1 -> 2번 단일 처치 확정
        var secondResult = new NightActionResolver(new FixedRandom(1)).Resolve(players, actions);
        Assert.Equal(2L, secondResult.SelectedMafiaTargetId);
        Assert.Equal([2L], secondResult.DeadPlayerIds);
        Assert.True(secondResult.UpdatedPlayers[1].IsAlive);
        Assert.False(secondResult.UpdatedPlayers[2].IsAlive);
        Assert.Equal(NightActionOutcome.NotSelected, secondResult.PrivateResults[4].Outcome);
        Assert.Equal(NightActionOutcome.Succeeded, secondResult.PrivateResults[5].Outcome);

        // 동일 시드 주입 시 동일 단일 처치 결과가 재현되어야 한다.
        var seededRun1 = new NightActionResolver(seed: 777).Resolve(players, actions);
        var seededRun2 = new NightActionResolver(seed: 777).Resolve(players, actions);
        Assert.Single(seededRun1.DeadPlayerIds);
        Assert.Equal(seededRun1.SelectedMafiaTargetId, seededRun2.SelectedMafiaTargetId);
        Assert.Equal(seededRun1.DeadPlayerIds, seededRun2.DeadPlayerIds);
    }

    [Fact]
    public void Resolve_TwoMafiasDifferentTargetsAndSelectedTargetProtected_NobodyDies()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Citizen),
            PlayerRoleState.Create(3, RoleId.Doctor),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Mafia)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1), // 하프 물범이 1번 보호
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 1), // 범고래 A -> 1번
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 2)  // 범고래 B -> 2번
        };

        // 인덱스 0 -> 1번이 단일 처치 대상으로 확정되지만, 의사의 보호로 저지됨 (2번도 생존)
        var result = new NightActionResolver(new FixedRandom(0)).Resolve(players, actions);

        Assert.Equal(1L, result.SelectedMafiaTargetId);
        Assert.Empty(result.DeadPlayerIds);
        Assert.Contains(1L, result.SavedPlayerIds);
        Assert.True(result.PrivateResults[3].SavedFromAttack);
        Assert.Equal(NightActionOutcome.Prevented, result.PrivateResults[4].Outcome);
        Assert.Equal(NightActionOutcome.NotSelected, result.PrivateResults[5].Outcome);
    }

    [Fact]
    public void Resolve_TwoMafiasAndOneBlocked_UnblockedMafiaTargetIsConfirmed()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Citizen),
            PlayerRoleState.Create(3, RoleId.Blocker),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Mafia)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 4), // 범고래 A 방해
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 1),
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 2)  // 방해받지 않은 범고래 B -> 2번
        };

        var result = new NightActionResolver(new FixedRandom(0)).Resolve(players, actions);

        Assert.Equal(2L, result.SelectedMafiaTargetId);
        Assert.Equal([2L], result.DeadPlayerIds);
        Assert.Equal(NightActionOutcome.Blocked, result.PrivateResults[4].Outcome);
        Assert.Equal(NightActionOutcome.Succeeded, result.PrivateResults[5].Outcome);
    }

    [Fact]
    public void Resolve_ThreeMafiasTwoAgreeOnOneTarget_MajorityTargetWins()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Citizen),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Mafia)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1),
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 2),
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 2)
        };

        // FixedRandom(0)이라도 다수결(2표 vs 1표)로 2번이 확정되어야 한다.
        var result = new NightActionResolver(new FixedRandom(0)).Resolve(players, actions);

        Assert.Equal(2L, result.SelectedMafiaTargetId);
        Assert.Equal([2L], result.DeadPlayerIds);
        Assert.Equal(NightActionOutcome.NotSelected, result.PrivateResults[3].Outcome);
        Assert.Equal(NightActionOutcome.Succeeded, result.PrivateResults[4].Outcome);
        Assert.Equal(NightActionOutcome.Succeeded, result.PrivateResults[5].Outcome);
    }

    #endregion

    #region Real Police & Investigator (코끼리 물범 / 바이칼 물범)

    [Fact]
    public void Resolve_RealPolice_IdentifiesFactionsCorrectlyIncludingInsaneAndBlocker()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Police),
            PlayerRoleState.Create(2, RoleId.Police),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Blocker),
            PlayerRoleState.CreateInsane(6, RoleId.Doctor)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 4), // Mafia -> Predator
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 5), // Blocker -> Predator
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 6)  // Insane -> Citizen
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Equal(Faction.Predator, result.PrivateResults[1].InvestigatedFaction);
        Assert.Equal(Faction.Predator, result.PrivateResults[2].InvestigatedFaction);
        Assert.Equal(Faction.Citizen, result.PrivateResults[3].InvestigatedFaction);
    }

    [Fact]
    public void Resolve_RealInvestigator_TracksActualVisitAndReturnsNullWhenBlockedOrIdle()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Investigator),
            PlayerRoleState.Create(2, RoleId.Investigator),
            PlayerRoleState.Create(3, RoleId.Investigator),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Doctor),
            PlayerRoleState.Create(6, RoleId.Blocker),
            PlayerRoleState.Create(7, RoleId.Citizen)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 7), // Mafia visits 7
            new NightAction(ActorPlayerId: 5, TargetPlayerId: 7), // Doctor visits 7 (blocked)
            new NightAction(ActorPlayerId: 6, TargetPlayerId: 5), // Blocker blocks Doctor
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 4), // Track Mafia -> 7
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 5), // Track blocked Doctor -> null
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 7)  // Track Citizen -> null
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Equal(7L, result.PrivateResults[1].TrackedVisitedPlayerId);
        Assert.Null(result.PrivateResults[2].TrackedVisitedPlayerId);
        Assert.Null(result.PrivateResults[3].TrackedVisitedPlayerId);
    }

    #endregion

    #region Insane Distortion Rules (점박이 물범 위장 왜곡)

    [Theory]
    [InlineData(RoleId.Citizen, Faction.Predator)]
    [InlineData(RoleId.Doctor, Faction.Predator)]
    [InlineData(RoleId.Mafia, Faction.Citizen)]
    [InlineData(RoleId.Blocker, Faction.Citizen)]
    public void Resolve_InsaneDisguisedAsPolice_ReturnsOppositeFaction(
        RoleId targetRole,
        Faction expectedDistortedFaction)
    {
        var players = new[]
        {
            PlayerRoleState.CreateInsane(1, RoleId.Police),
            PlayerRoleState.Create(2, targetRole),
            PlayerRoleState.Create(3, RoleId.Citizen)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 2)
        };

        var result = new NightActionResolver().Resolve(players, actions);

        var insaneResult = result.PrivateResults[1];
        Assert.Equal(NightActionOutcome.Succeeded, insaneResult.Outcome);
        Assert.Equal(RoleId.Police, insaneResult.DisplayRole);
        Assert.Equal(2L, insaneResult.TargetPlayerId);
        Assert.Equal(expectedDistortedFaction, insaneResult.InvestigatedFaction);
    }

    [Fact]
    public void Resolve_InsaneDisguisedAsInvestigator_ReturnsFakeAlivePlayerExcludingTargetAndDeadPlayers()
    {
        var players = new[]
        {
            PlayerRoleState.CreateInsane(1, RoleId.Investigator),
            PlayerRoleState.Create(2, RoleId.Citizen),                // 추적 대상 (실제 방문 없음)
            PlayerRoleState.Create(3, RoleId.Doctor),                 // 생존 후보
            PlayerRoleState.Create(4, RoleId.Mafia),                  // 생존 후보
            PlayerRoleState.Create(5, RoleId.Citizen, isAlive: false) // 이미 사망한 플레이어 (후보 제외)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 2)
        };

        // 정렬된 생존 후보(대상 2 제외): [1, 3, 4]
        var expectedCandidates = new long[] { 1, 3, 4 };
        for (var index = 0; index < expectedCandidates.Length; index++)
        {
            var resolver = new NightActionResolver(new FixedRandom(index));
            var result = resolver.Resolve(players, actions);

            var insaneResult = result.PrivateResults[1];
            Assert.Equal(NightActionOutcome.Succeeded, insaneResult.Outcome);
            Assert.Equal(RoleId.Investigator, insaneResult.DisplayRole);
            Assert.Equal(2L, insaneResult.TargetPlayerId);
            Assert.Equal(expectedCandidates[index], insaneResult.TrackedVisitedPlayerId);
            Assert.NotEqual(2L, insaneResult.TrackedVisitedPlayerId);
            Assert.NotEqual(5L, insaneResult.TrackedVisitedPlayerId);
        }

        // 시드 주입 시 결정론적으로 동일한 가짜 방문 결과 반환
        var seedRun1 = new NightActionResolver(new DistortionRule(seed: 42)).Resolve(players, actions);
        var seedRun2 = new NightActionResolver(new DistortionRule(seed: 42)).Resolve(players, actions);
        Assert.Equal(
            seedRun1.PrivateResults[1].TrackedVisitedPlayerId,
            seedRun2.PrivateResults[1].TrackedVisitedPlayerId);
        Assert.Contains(seedRun1.PrivateResults[1].TrackedVisitedPlayerId!.Value, expectedCandidates);
    }

    [Fact]
    public void Resolve_InsaneDisguisedAsDoctor_ReportsSucceededButDoesNotProtectTarget()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.CreateInsane(2, RoleId.Doctor), // 점박이 물범 (의사 위장)
            PlayerRoleState.Create(3, RoleId.Mafia)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1), // 가짜 보호 시도
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1)  // 범고래 처치
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Equal([1L], result.DeadPlayerIds);
        Assert.False(result.UpdatedPlayers[1].IsAlive);
        Assert.Empty(result.ProtectedPlayerIds);
        Assert.Empty(result.SavedPlayerIds);

        var insaneResult = result.PrivateResults[2];
        Assert.Equal(NightActionOutcome.Succeeded, insaneResult.Outcome);
        Assert.Equal(RoleId.Doctor, insaneResult.DisplayRole);
        Assert.Equal(1L, insaneResult.TargetPlayerId);
        Assert.False(insaneResult.SavedFromAttack);
    }

    [Theory]
    [InlineData(RoleId.Police)]
    [InlineData(RoleId.Investigator)]
    [InlineData(RoleId.Doctor)]
    public void Resolve_InsaneBlockedByBlocker_AlwaysReturnsBlockedRegardlessOfDisguise(RoleId disguisedRole)
    {
        var players = new[]
        {
            PlayerRoleState.CreateInsane(1, disguisedRole),
            PlayerRoleState.Create(2, RoleId.Blocker),
            PlayerRoleState.Create(3, RoleId.Mafia),
            PlayerRoleState.Create(4, RoleId.Citizen)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1), // 레오파드 물범 -> 점박이 물범 방해
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 3)  // 점박이 물범 행동 시도
        };

        var result = new NightActionResolver(new FixedRandom(0)).Resolve(players, actions);

        Assert.Contains(1L, result.BlockedPlayerIds);

        var insaneResult = result.PrivateResults[1];
        Assert.Equal(NightActionOutcome.Blocked, insaneResult.Outcome);
        Assert.Equal(disguisedRole, insaneResult.DisplayRole);
        Assert.Equal(3L, insaneResult.TargetPlayerId);
        Assert.Null(insaneResult.InvestigatedFaction);
        Assert.Null(insaneResult.TrackedVisitedPlayerId);
        Assert.False(insaneResult.SavedFromAttack);
    }

    #endregion

    #region Collect Validation Edge Cases

    [Fact]
    public void Resolve_IgnoresCitizenDeadActorDeadTargetAndInvalidSelfTarget()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.Create(2, RoleId.Mafia, isAlive: false),
            PlayerRoleState.Create(3, RoleId.Police),
            PlayerRoleState.Create(4, RoleId.Mafia),
            PlayerRoleState.Create(5, RoleId.Citizen, isAlive: false)
        };

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 1, TargetPlayerId: 3), // Citizen은 밤 행동 불가
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 3), // 사망한 Mafia 행동 무효
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 5), // 사망자 대상 조사 무효
            new NightAction(ActorPlayerId: 4, TargetPlayerId: 4)  // Doctor 외 자기 자신 대상 무효
        };

        var result = new NightActionResolver().Resolve(players, actions);

        Assert.Empty(result.DeadPlayerIds);
        Assert.Empty(result.PrivateResults);
    }

    #endregion

    #region WinConditionEvaluator (승리 조건 판정)

    [Fact]
    public void Evaluate_AllPredatorsDeadWithAliveInsane_CitizenWins()
    {
        var players = new[]
        {
            PlayerRoleState.CreateInsane(1, RoleId.Police, isAlive: true), // Insane은 Faction.Citizen 카운트
            PlayerRoleState.Create(2, RoleId.Citizen, isAlive: false),
            PlayerRoleState.Create(3, RoleId.Mafia, isAlive: false),
            PlayerRoleState.Create(4, RoleId.Blocker, isAlive: false)
        };

        var evaluation = new WinConditionEvaluator().Evaluate(players);

        Assert.True(evaluation.IsGameOver);
        Assert.Equal(GameOutcome.CitizenWin, evaluation.Outcome);
        Assert.Equal(Faction.Citizen, evaluation.WinningFaction);
        Assert.Equal(1, evaluation.AliveCitizenCount);
        Assert.Equal(0, evaluation.AlivePredatorCount);
    }

    [Fact]
    public void Evaluate_AlivePredatorsEqualOrExceedAliveCitizens_PredatorWins()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen, isAlive: true),
            PlayerRoleState.CreateInsane(2, RoleId.Doctor, isAlive: true),
            PlayerRoleState.Create(3, RoleId.Mafia, isAlive: true),
            PlayerRoleState.Create(4, RoleId.Blocker, isAlive: true)
        };

        var evaluation = new WinConditionEvaluator().Evaluate(players);

        Assert.True(evaluation.IsGameOver);
        Assert.Equal(GameOutcome.PredatorWin, evaluation.Outcome);
        Assert.Equal(Faction.Predator, evaluation.WinningFaction);
        Assert.Equal(2, evaluation.AliveCitizenCount);
        Assert.Equal(2, evaluation.AlivePredatorCount);
    }

    [Fact]
    public void Evaluate_AlivePredatorsLessThanAliveCitizens_GameRemainsInProgress()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen, isAlive: true),
            PlayerRoleState.CreateInsane(2, RoleId.Investigator, isAlive: true),
            PlayerRoleState.Create(3, RoleId.Mafia, isAlive: false),
            PlayerRoleState.Create(4, RoleId.Blocker, isAlive: true) // 포식자 1 vs 시민 2(Insane 포함)
        };

        var evaluation = new WinConditionEvaluator().Evaluate(players);

        Assert.False(evaluation.IsGameOver);
        Assert.Equal(GameOutcome.InProgress, evaluation.Outcome);
        Assert.Null(evaluation.WinningFaction);
        Assert.Equal(2, evaluation.AliveCitizenCount);
        Assert.Equal(1, evaluation.AlivePredatorCount);
    }

    [Fact]
    public void ResolveThenEvaluate_NightKillReachesParity_TriggersPredatorWin()
    {
        var players = new[]
        {
            PlayerRoleState.Create(1, RoleId.Citizen),
            PlayerRoleState.CreateInsane(2, RoleId.Doctor),
            PlayerRoleState.Create(3, RoleId.Mafia)
        };

        var evaluator = new WinConditionEvaluator();
        Assert.Equal(GameOutcome.InProgress, evaluator.Evaluate(players).Outcome);

        var actions = new[]
        {
            new NightAction(ActorPlayerId: 2, TargetPlayerId: 1), // 위장 의사는 보호 불가
            new NightAction(ActorPlayerId: 3, TargetPlayerId: 1)  // 범고래 처치 성공
        };

        var nightResult = new NightActionResolver().Resolve(players, actions);
        var postNightOutcome = evaluator.Evaluate(nightResult.UpdatedPlayers.Values);

        Assert.Equal([1L], nightResult.DeadPlayerIds);
        Assert.True(postNightOutcome.IsGameOver);
        Assert.Equal(GameOutcome.PredatorWin, postNightOutcome.Outcome);
        Assert.Equal(Faction.Predator, postNightOutcome.WinningFaction);
        Assert.Equal(1, postNightOutcome.AliveCitizenCount);
        Assert.Equal(1, postNightOutcome.AlivePredatorCount);
    }

    #endregion
}
