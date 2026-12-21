using System.Text;

namespace Game.Domain;

/// <summary>
/// 6자리 온라인 방 코드 생성·정규화·유효성 검증 및 로비 메타데이터 호환성 정책.
/// - 혼동하기 쉬운 문자(0, O, 1, I, L)를 제외한 대문자 영숫자 31자 알파벳을 사용한다.
/// - 순수 C# 도메인 로직으로 Godot 의존성이 없다.
/// </summary>
public static class RoomCodePolicy
{
    public const string DefaultGameIdentifier = "seal_mafia";
    public const string CurrentProtocolVersion = "0.8.1";
    public const int CodeLength = 6;
    public const int MinHostNameLength = 1;
    public const int MaxHostNameLength = 24;
    public const int MaxRoomTitleLength = 32;

    /// <summary>
    /// 혼동 문자(0, O, 1, I, L)를 제외한 31자 허용 문자 집합.
    /// </summary>
    public const string AllowedAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    private static readonly HashSet<char> AllowedCharSet = new(AllowedAlphabet);

    /// <summary>
    /// 허용 알파벳에서 6자리 방 코드를 생성한다.
    /// 결정론적 테스트를 위해 <see cref="IRandom"/> 주입을 지원한다.
    /// </summary>
    public static string GenerateCode(IRandom? random = null)
    {
        var rng = random ?? new SystemRandom();
        var chars = new char[CodeLength];
        for (var i = 0; i < CodeLength; i++)
        {
            chars[i] = AllowedAlphabet[rng.Next(AllowedAlphabet.Length)];
        }

        return new string(chars);
    }

    /// <summary>
    /// 사용자가 입력한 방 코드 문자열의 앞뒤/내부 공백과 하이픈(-)을 제거하고 대문자로 정규화한다.
    /// </summary>
    public static string Normalize(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(rawCode.Length);
        foreach (var ch in rawCode)
        {
            if (char.IsWhiteSpace(ch) || ch == '-')
            {
                continue;
            }

            sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.ToString();
    }

    /// <summary>
    /// 정규화된 방 코드가 정확히 6자리이며 혼동 문자를 제외한 허용 문자만 포함하는지 검사한다.
    /// </summary>
    public static bool IsNormalizedValid(string? normalizedCode)
    {
        if (string.IsNullOrEmpty(normalizedCode) || normalizedCode.Length != CodeLength)
        {
            return false;
        }

        foreach (var ch in normalizedCode)
        {
            if (!AllowedCharSet.Contains(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 사용자 입력 방 코드를 정규화한 뒤 유효성(6자리 허용 영숫자)을 판정한다.
    /// </summary>
    public static bool IsValid(string? rawOrNormalizedCode) =>
        IsNormalizedValid(Normalize(rawOrNormalizedCode));

    /// <summary>
    /// 사용자 입력 방 코드를 정규화하고 유효하면 true와 정규화된 6자리 코드를 반환한다.
    /// </summary>
    public static bool TryNormalize(string? rawCode, out string normalizedCode)
    {
        normalizedCode = Normalize(rawCode);
        if (IsNormalizedValid(normalizedCode))
        {
            return true;
        }

        normalizedCode = string.Empty;
        return false;
    }

    /// <summary>
    /// 6자리 방 코드를 UI 가독성용 "ABC-234" 형식으로 포맷한다.
    /// </summary>
    public static string FormatForDisplay(string? rawCode)
    {
        var normalized = Normalize(rawCode);
        return normalized.Length == CodeLength
            ? $"{normalized[..3]}-{normalized[3..]}"
            : normalized;
    }

    /// <summary>
    /// 프로토콜 버전 호환성을 비교한다.
    /// SemVer 형식(Major.Minor[.Patch])에서 Major와 Minor가 모두 일치해야 호환으로 판정한다.
    /// </summary>
    public static bool IsProtocolCompatible(string? remoteVersion, string? localVersion = null)
    {
        var targetLocal = string.IsNullOrWhiteSpace(localVersion)
            ? CurrentProtocolVersion
            : localVersion.Trim();

        if (!TryParseMajorMinor(targetLocal, out var localMajor, out var localMinor) ||
            !TryParseMajorMinor(remoteVersion, out var remoteMajor, out var remoteMinor))
        {
            return false;
        }

        return localMajor == remoteMajor && localMinor == remoteMinor;
    }

    /// <summary>
    /// 호스트 표시 이름 유효성(공백 제외 1~24자)을 검사한다.
    /// </summary>
    public static bool IsValidHostDisplayName(string? hostDisplayName)
    {
        if (string.IsNullOrWhiteSpace(hostDisplayName))
        {
            return false;
        }

        var trimmed = hostDisplayName.Trim();
        return trimmed.Length is >= MinHostNameLength and <= MaxHostNameLength;
    }

    /// <summary>
    /// 선택적 방 제목 유효성(비어 있거나 32자 이하)을 검사한다.
    /// </summary>
    public static bool IsValidRoomTitle(string? roomTitle)
    {
        if (string.IsNullOrWhiteSpace(roomTitle))
        {
            return true;
        }

        return roomTitle.Trim().Length <= MaxRoomTitleLength;
    }

    /// <summary>
    /// 최대 인원 범위가 게임 규칙(5~12인)을 만족하는지 검사한다.
    /// </summary>
    public static bool IsValidMaxPlayers(int maxPlayers) =>
        RolePresetTable.IsSupportedPlayerCount(maxPlayers);

    /// <summary>
    /// 로비 메타데이터(게임 태그, 프로토콜 버전, 6자리 방 코드, 호스트명/제목 길이, 5~12인 범위)를 일괄 검증한다.
    /// </summary>
    public static LobbyMetadataValidationResult ValidateMetadata(
        LobbyMetadata? metadata,
        string? expectedProtocolVersion = null)
    {
        if (metadata is null)
        {
            return LobbyMetadataValidationResult.Failure(new[] { "로비 메타데이터가 비어 있습니다." });
        }

        var errors = new List<string>();

        if (!string.Equals(metadata.GameTag?.Trim(), DefaultGameIdentifier, StringComparison.Ordinal))
        {
            errors.Add($"게임 식별자가 일치하지 않습니다. (기대값: {DefaultGameIdentifier})");
        }

        if (!IsProtocolCompatible(metadata.ProtocolVersion, expectedProtocolVersion))
        {
            var expected = string.IsNullOrWhiteSpace(expectedProtocolVersion)
                ? CurrentProtocolVersion
                : expectedProtocolVersion.Trim();
            errors.Add($"프로토콜 버전이 호환되지 않습니다. (상대: {metadata.ProtocolVersion ?? "없음"}, 로컬: {expected})");
        }

        if (!IsValid(metadata.RoomCode))
        {
            errors.Add("방 코드는 혼동 문자(0,O,1,I,L)를 제외한 6자리 영숫자여야 합니다.");
        }

        if (!IsValidHostDisplayName(metadata.HostDisplayName))
        {
            errors.Add($"호스트 이름은 {MinHostNameLength}~{MaxHostNameLength}자여야 합니다.");
        }

        if (!IsValidRoomTitle(metadata.RoomTitle))
        {
            errors.Add($"방 제목은 {MaxRoomTitleLength}자 이하여야 합니다.");
        }

        if (string.IsNullOrWhiteSpace(metadata.ThemeId))
        {
            errors.Add("테마 식별자(ThemeId)가 비어 있습니다.");
        }

        if (!IsValidMaxPlayers(metadata.MaxPlayers))
        {
            errors.Add($"최대 인원은 {RolePresetTable.MinPlayers}~{RolePresetTable.MaxPlayers}명이어야 합니다.");
        }
        else if (metadata.CurrentPlayers < 0 || metadata.CurrentPlayers > metadata.MaxPlayers)
        {
            errors.Add($"현재 인원({metadata.CurrentPlayers})은 0~{metadata.MaxPlayers} 범위여야 합니다.");
        }

        return errors.Count == 0
            ? LobbyMetadataValidationResult.Success()
            : LobbyMetadataValidationResult.Failure(errors);
    }

    /// <summary>
    /// Steam 친구 초대 수락 시 실행 인자로 전달되는 "+connect_lobby &lt;lobby_id&gt;"(또는 "+connect_lobby=&lt;lobby_id&gt;")를 파싱한다.
    /// </summary>
    public static bool TryParseConnectLobbyArgument(IReadOnlyList<string>? cmdlineArgs, out ulong lobbyId)
    {
        lobbyId = 0;
        if (cmdlineArgs is null || cmdlineArgs.Count == 0)
        {
            return false;
        }

        const string flag = "+connect_lobby";
        const string prefix = "+connect_lobby=";

        for (var i = 0; i < cmdlineArgs.Count; i++)
        {
            var arg = cmdlineArgs[i]?.Trim();
            if (string.IsNullOrEmpty(arg))
            {
                continue;
            }

            if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < cmdlineArgs.Count &&
                    ulong.TryParse(cmdlineArgs[i + 1]?.Trim(), out var parsedNext) &&
                    parsedNext > 0)
                {
                    lobbyId = parsedNext;
                    return true;
                }
            }
            else if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var valuePart = arg[prefix.Length..].Trim();
                if (ulong.TryParse(valuePart, out var parsedInline) && parsedInline > 0)
                {
                    lobbyId = parsedInline;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseMajorMinor(string? versionText, out int major, out int minor)
    {
        major = 0;
        minor = 0;

        if (string.IsNullOrWhiteSpace(versionText))
        {
            return false;
        }

        var parts = versionText.Trim().Split('.');
        if (parts.Length < 2 || parts.Length > 3)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out major) || major < 0)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out minor) || minor < 0)
        {
            return false;
        }

        if (parts.Length == 3 && (!int.TryParse(parts[2], out var patch) || patch < 0))
        {
            return false;
        }

        return true;
    }
}
