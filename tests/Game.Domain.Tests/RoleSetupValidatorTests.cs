using Game.Domain;

namespace Game.Domain.Tests;

public sealed class RoleSetupValidatorTests
{
    private sealed class FixedRandom(int fixedValue) : IRandom
    {
        public int Next(int maxValue) => fixedValue % maxValue;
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
    public void Validate_DefaultPresetsForFiveToTwelvePlayers_AlwaysPass(int playerCount)
    {
        var setup = CustomRoleSetup.FromPreset(playerCount);
        var result = RoleSetupValidator.Validate(setup, playerCount);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Equal(playerCount, setup.TotalCount);
    }

    [Fact]
    public void Validate_ValidCustomSetupWithInsaneCountedAsCitizen_Passes()
    {
        // 5인: 포식자 2명(Mafia 1 + Blocker 1) < 시민 3명(Citizen 1 + Insane 2)
        var setup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = 1,
            [RoleId.Blocker] = 1,
            [RoleId.Insane] = 2,
            [RoleId.Citizen] = 1
        });

        var result = RoleSetupValidator.Validate(setup, playerCount: 5);

        Assert.True(result.IsValid);
        Assert.Equal(2, setup.PredatorFactionCount);
        Assert.Equal(3, setup.CitizenFactionCount);
    }

    [Fact]
    public void Validate_TotalCountMismatch_FailsWithTotalCountMismatch()
    {
        var setup = CustomRoleSetup.FromPreset(5).AdjustCount(RoleId.Citizen, +1);

        var result = RoleSetupValidator.Validate(setup, playerCount: 5);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.TotalCountMismatch, result.Errors);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(13)]
    public void Validate_UnsupportedPlayerCount_FailsWithUnsupportedPlayerCount(int playerCount)
    {
        var setup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = 1,
            [RoleId.Citizen] = playerCount - 1
        });

        var result = RoleSetupValidator.Validate(setup, playerCount);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.UnsupportedPlayerCount, result.Errors);
    }

    [Fact]
    public void Validate_BlockerOnlyWithoutMafia_FailsWithMissingMafia()
    {
        var setup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = 0,
            [RoleId.Blocker] = 1,
            [RoleId.Citizen] = 4
        });

        var result = RoleSetupValidator.Validate(setup, playerCount: 5);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.MissingMafia, result.Errors);
        Assert.DoesNotContain(RoleSetupValidationError.MissingPredatorFaction, result.Errors);
    }

    [Fact]
    public void Validate_ZeroPredators_FailsWithMissingPredatorAndMissingMafia()
    {
        var setup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Citizen] = 5
        });

        var result = RoleSetupValidator.Validate(setup, playerCount: 5);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.MissingPredatorFaction, result.Errors);
        Assert.Contains(RoleSetupValidationError.MissingMafia, result.Errors);
    }

    [Theory]
    [InlineData(6, 2, 1, 3)] // 포식자 3 == 시민 3 -> 시작 즉시 포식자 승리 불가
    [InlineData(5, 2, 1, 2)] // 포식자 3 > 시민 2 -> 시작 즉시 포식자 승리 불가
    public void Validate_PredatorEqualOrGreaterThanCitizen_FailsWithPredatorMajorityAtStart(
        int playerCount,
        int mafiaCount,
        int blockerCount,
        int citizenCount)
    {
        var setup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = mafiaCount,
            [RoleId.Blocker] = blockerCount,
            [RoleId.Citizen] = citizenCount
        });

        var result = RoleSetupValidator.Validate(setup, playerCount);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.PredatorMajorityAtStart, result.Errors);
    }

    [Fact]
    public void Validate_NegativeRoleCount_FailsWithNegativeRoleCount()
    {
        var setup = CustomRoleSetup.FromPreset(5).WithCount(RoleId.Doctor, -1).WithCount(RoleId.Citizen, 3);

        var result = RoleSetupValidator.Validate(setup, playerCount: 5);

        Assert.False(result.IsValid);
        Assert.Contains(RoleSetupValidationError.NegativeRoleCount, result.Errors);
    }

    [Fact]
    public void AssignRoles_CustomSetupWithZeroSpecialCitizenRoles_StillDisguisesInsaneAcrossAllThreePoolRoles()
    {
        // Investigator, Doctor, Police가 모두 0명인 커스텀 방 설정
        var customSetup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = 1,
            [RoleId.Insane] = 1,
            [RoleId.Citizen] = 3
        });

        var playerIds = new long[] { 1, 2, 3, 4, 5 };
        var observedDisguises = new HashSet<RoleId>();

        for (var poolIndex = 0; poolIndex < RoleIdExtensions.InsaneDisguisePool.Count; poolIndex++)
        {
            var assigned = RolePresetTable.AssignRoles(playerIds, customSetup, new FixedRandom(poolIndex));
            var insane = Assert.Single(assigned, p => p.TrueRole == RoleId.Insane);
            Assert.True(insane.DisplayRole.IsValidInsaneDisguise());
            observedDisguises.Add(insane.DisplayRole);
        }

        Assert.Equal(3, observedDisguises.Count);
        Assert.Contains(RoleId.Investigator, observedDisguises);
        Assert.Contains(RoleId.Doctor, observedDisguises);
        Assert.Contains(RoleId.Police, observedDisguises);
    }

    [Fact]
    public void AssignRoles_InvalidCustomSetup_ThrowsArgumentException()
    {
        var invalidSetup = new CustomRoleSetup(new Dictionary<RoleId, int>
        {
            [RoleId.Mafia] = 3,
            [RoleId.Citizen] = 2
        });

        Assert.Throws<ArgumentException>(() =>
            RolePresetTable.AssignRoles([1, 2, 3, 4, 5], invalidSetup, seed: 42));
    }

    [Fact]
    public void CustomRoleSetup_CountArrayRoundTrip_PreservesAllSevenRoles()
    {
        var original = CustomRoleSetup.FromPreset(9).AdjustCount(RoleId.Insane, +1).AdjustCount(RoleId.Citizen, -1);
        var restored = CustomRoleSetup.FromCountArray(original.ToCountArray());

        foreach (var role in CustomRoleSetup.AllRoles)
        {
            Assert.Equal(original.GetCount(role), restored.GetCount(role));
        }
    }
}
