using Game.Domain;

namespace Game.Domain.Tests;

public class RoomCodePolicyTests
{
    [Fact]
    public void GenerateCode_ProducesSixAllowedCharactersExcludingAmbiguousChars()
    {
        var rng = new SystemRandom(20260801);
        var forbidden = new[] { '0', 'O', '1', 'I', 'L' };

        for (var i = 0; i < 200; i++)
        {
            var code = RoomCodePolicy.GenerateCode(rng);
            Assert.Equal(RoomCodePolicy.CodeLength, code.Length);
            Assert.True(RoomCodePolicy.IsNormalizedValid(code));
            Assert.True(RoomCodePolicy.IsValid(code));

            foreach (var bad in forbidden)
            {
                Assert.DoesNotContain(bad, code);
            }
        }
    }

    [Fact]
    public void GenerateCode_IsDeterministicWithSameSeed()
    {
        var first = RoomCodePolicy.GenerateCode(new SystemRandom(777));
        var second = RoomCodePolicy.GenerateCode(new SystemRandom(777));

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("  ab-c234  ", "ABC234", true)]
    [InlineData("k7m-p9x", "K7MP9X", true)]
    [InlineData("  w 8 - r 2 - t 9 ", "W8R2T9", true)]
    [InlineData("ABCDEF", "ABCDEF", true)]
    [InlineData("234567", "234567", true)]
    public void NormalizeAndTryNormalize_AcceptsLowercaseSpacesAndHyphens(
        string raw,
        string expectedNormalized,
        bool expectedValid)
    {
        Assert.Equal(expectedNormalized, RoomCodePolicy.Normalize(raw));
        Assert.Equal(expectedValid, RoomCodePolicy.IsValid(raw));

        var ok = RoomCodePolicy.TryNormalize(raw, out var normalized);
        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ABC23")]       // 5 chars (too short)
    [InlineData("ABC2345")]     // 7 chars (too long)
    [InlineData("ABC023")]      // contains '0'
    [InlineData("ABCO23")]      // contains 'O'
    [InlineData("ABC123")]      // contains '1'
    [InlineData("ABCI23")]      // contains 'I'
    [InlineData("ABCL23")]      // contains 'L'
    [InlineData("abc_23")]      // underscore forbidden
    [InlineData("ABC!23")]      // special symbol forbidden
    [InlineData("물범1234")]     // non-ASCII forbidden
    public void IsValid_RejectsInvalidOrAmbiguousCodes(string? invalidRaw)
    {
        Assert.False(RoomCodePolicy.IsValid(invalidRaw));
        Assert.False(RoomCodePolicy.TryNormalize(invalidRaw, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void FormatForDisplay_FormatsSixCharCodeWithHyphen()
    {
        Assert.Equal("K7M-P9X", RoomCodePolicy.FormatForDisplay(" k7mp9x "));
        Assert.Equal("ABC", RoomCodePolicy.FormatForDisplay("abc"));
    }

    [Theory]
    [InlineData("0.8.1", "0.8.1", true)]
    [InlineData("0.8.5", "0.8.1", true)]
    [InlineData("0.8", "0.8.1", true)]
    [InlineData("0.9.0", "0.8.1", false)]
    [InlineData("1.8.1", "0.8.1", false)]
    [InlineData("0.7.9", "0.8.1", false)]
    [InlineData("", "0.8.1", false)]
    [InlineData(null, "0.8.1", false)]
    [InlineData("0.8.1.2", "0.8.1", false)]
    [InlineData("invalid", "0.8.1", false)]
    public void IsProtocolCompatible_ComparesMajorAndMinorVersionStrictly(
        string? remoteVersion,
        string localVersion,
        bool expectedCompatible)
    {
        Assert.Equal(expectedCompatible, RoomCodePolicy.IsProtocolCompatible(remoteVersion, localVersion));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(8, true)]
    [InlineData(12, true)]
    [InlineData(13, false)]
    public void IsValidMaxPlayers_EnforcesFiveToTwelveBoundary(int maxPlayers, bool expectedValid)
    {
        Assert.Equal(expectedValid, RoomCodePolicy.IsValidMaxPlayers(maxPlayers));
    }

    [Fact]
    public void ValidateMetadata_PassesForValidSteamLobbyMetadata()
    {
        var meta = new LobbyMetadata(
            GameTag: RoomCodePolicy.DefaultGameIdentifier,
            ProtocolVersion: RoomCodePolicy.CurrentProtocolVersion,
            RoomCode: "k7m-p9x",
            HostDisplayName: "호스트_물범",
            ThemeId: "arctic",
            Visibility: RoomVisibility.Public,
            MaxPlayers: 8,
            CurrentPlayers: 5,
            RoomTitle: "북극 유빙 추리방");

        var result = RoomCodePolicy.ValidateMetadata(meta);
        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void ValidateMetadata_FailsOnWrongGameTagIncompatibleVersionBadCodeLongNameAndOutOfRangePlayers()
    {
        var meta = new LobbyMetadata(
            GameTag: "other_game",
            ProtocolVersion: "0.7.0",
            RoomCode: "BAD01L",
            HostDisplayName: new string('가', RoomCodePolicy.MaxHostNameLength + 1),
            ThemeId: "",
            Visibility: RoomVisibility.CodeOnly,
            MaxPlayers: 13,
            CurrentPlayers: 20,
            RoomTitle: new string('방', RoomCodePolicy.MaxRoomTitleLength + 1));

        var result = RoomCodePolicy.ValidateMetadata(meta);
        Assert.False(result.IsValid);
        Assert.True(result.Errors.Count >= 6);
    }

    [Fact]
    public void ValidateMetadata_FailsWhenCurrentPlayersExceedsMaxPlayers()
    {
        var meta = new LobbyMetadata(
            GameTag: RoomCodePolicy.DefaultGameIdentifier,
            ProtocolVersion: RoomCodePolicy.CurrentProtocolVersion,
            RoomCode: "K7MP9X",
            HostDisplayName: "물범방장",
            ThemeId: "aquarium",
            Visibility: RoomVisibility.FriendsOnly,
            MaxPlayers: 5,
            CurrentPlayers: 6);

        var result = RoomCodePolicy.ValidateMetadata(meta);
        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
    }

    [Theory]
    [InlineData(new[] { "+connect_lobby", "109775241234567890" }, true, 109775241234567890UL)]
    [InlineData(new[] { "--windowed", "+CONNECT_LOBBY", "9876543210" }, true, 9876543210UL)]
    [InlineData(new[] { "+connect_lobby=109775241234567899" }, true, 109775241234567899UL)]
    [InlineData(new[] { "+connect_lobby" }, false, 0UL)]
    [InlineData(new[] { "+connect_lobby", "0" }, false, 0UL)]
    [InlineData(new[] { "+connect_lobby", "not_a_number" }, false, 0UL)]
    [InlineData(new[] { "--autoplay", "--port=17701" }, false, 0UL)]
    public void TryParseConnectLobbyArgument_ParsesValidSteamLaunchInviteArgs(
        string[] args,
        bool expectedOk,
        ulong expectedLobbyId)
    {
        var ok = RoomCodePolicy.TryParseConnectLobbyArgument(args, out var lobbyId);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedLobbyId, lobbyId);
    }
}
