using System.Collections.Generic;
using Game.Domain;
using Godot;

namespace Game.Theme;

/// <summary>
/// 고품질 PNG 드롭인 자동 우선 로드 + Mipmap 생성 + SVG 폴백 + 커스텀 폰트(.ttf/.otf) 로더.
/// 지정된 경로에 .png 또는 .ttf/.otf 파일을 배치하면 코드 수정 없이 즉시 교체된다.
/// </summary>
public static class ArtTextureLoader
{
    private static readonly Dictionary<string, Texture2D?> TextureCache = new();
    private static readonly Dictionary<string, Font?> FontCache = new();

    public static Texture2D? LoadSkinTexture(int skinId) =>
        LoadTexture($"res://Assets/Art/Skins/seal_skin_{skinId}", svgScale: 1.5f);

    public static Texture2D? LoadRoleBadgeTexture(string roleSlug) =>
        LoadTexture($"res://Assets/Art/Roles/role_{roleSlug}", svgScale: 1.5f);

    /// <summary>
    /// 테마별 중앙 원형 테이블 PNG 로드 (예: res://Assets/Art/Tables/table_arctic.png, table_aquarium.png).
    /// 파일이 없으면 null을 반환해 TableCenterNode의 프로시저럴 렌더링으로 자동 폴백한다.
    /// </summary>
    public static Texture2D? LoadTableTexture(string themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId))
        {
            return null;
        }

        return LoadTexture($"res://Assets/Art/Tables/table_{themeId.Trim().ToLowerInvariant()}", svgScale: 1.0f);
    }

    /// <summary>
    /// 보드게임 직업 카드 프레임 PNG 로드:
    /// - card_frame_citizen.png (시민 진영)
    /// - card_frame_predator.png (포식자 진영)
    /// - card_frame_insane.png (점박이 물범)
    /// </summary>
    public static Texture2D? LoadCardFrameTexture(string cardSlug)
    {
        if (string.IsNullOrWhiteSpace(cardSlug))
        {
            return null;
        }

        return LoadTexture($"res://Assets/Art/Cards/card_frame_{cardSlug.Trim().ToLowerInvariant()}", svgScale: 1.0f);
    }

    public static Texture2D? LoadCardFrameForRole(RoleId roleId)
    {
        var slug = roleId switch
        {
            RoleId.Insane => "insane",
            _ when roleId.GetFaction() == Faction.Predator => "predator",
            _ => "citizen"
        };

        return LoadCardFrameTexture(slug);
    }

    /// <summary>
    /// 커스텀 게임 폰트 로드 (res://Assets/Fonts/display_font 또는 body_font).
    /// .ttf를 우선 탐색하고 없으면 .otf를 탐색한다.
    /// </summary>
    public static Font? LoadCustomFont(string fontBaseName)
    {
        if (string.IsNullOrWhiteSpace(fontBaseName))
        {
            return null;
        }

        var key = fontBaseName.Trim().ToLowerInvariant();
        if (FontCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var basePath = $"res://Assets/Fonts/{key}";
        var loaded = TryLoadSingleFont(basePath + ".ttf")
            ?? TryLoadSingleFont(basePath + ".otf");

        FontCache[key] = loaded;
        return loaded;
    }

    /// <summary>
    /// 확장자를 제외한 res:// 경로에서 .png를 먼저 탐색하고 없으면 .svg를 로드해 캐싱한다.
    /// PNG 직접 로드 시 Mipmap을 생성해 축소 창에서도 필터링(LinearWithMipmaps)이 선명하게 유지되도록 한다.
    /// </summary>
    public static Texture2D? LoadTexture(string baseResPathWithoutExtension, float svgScale = 1.5f)
    {
        var cacheKey = $"{baseResPathWithoutExtension}@{svgScale:F2}";
        if (TextureCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var pngPath = baseResPathWithoutExtension + ".png";
        var loaded = TryLoadSingleTexture(pngPath, isSvg: false, svgScale);

        if (loaded is null)
        {
            var svgPath = baseResPathWithoutExtension + ".svg";
            loaded = TryLoadSingleTexture(svgPath, isSvg: true, svgScale);
        }

        TextureCache[cacheKey] = loaded;
        return loaded;
    }

    public static void ClearCaches()
    {
        TextureCache.Clear();
        FontCache.Clear();
    }

    private static Texture2D? TryLoadSingleTexture(string resPath, bool isSvg, float svgScale)
    {
        // 1. Godot 에디터가 이미 임포트한 리소스(.import 존재)라면 ResourceLoader 우선 사용
        if (FileAccess.FileExists(resPath + ".import") && ResourceLoader.Exists(resPath))
        {
            var resTexture = ResourceLoader.Load<Texture2D>(resPath);
            if (resTexture is not null)
            {
                return resTexture;
            }
        }

        // 2. CLI/초기 드롭인 실행 등 .import가 없는 경우 바이트 직접 로드 + Mipmap 생성 (경고 로그 0건)
        if (!FileAccess.FileExists(resPath))
        {
            return null;
        }

        var bytes = FileAccess.GetFileAsBytes(resPath);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        var image = new Image();
        var err = isSvg
            ? image.LoadSvgFromBuffer(bytes, svgScale)
            : image.LoadPngFromBuffer(bytes);

        if (err != Error.Ok || image.IsEmpty())
        {
            return null;
        }

        if (!image.HasMipmaps())
        {
            image.GenerateMipmaps();
        }

        return ImageTexture.CreateFromImage(image);
    }

    private static Font? TryLoadSingleFont(string resPath)
    {
        if (FileAccess.FileExists(resPath + ".import") && ResourceLoader.Exists(resPath))
        {
            var resFont = ResourceLoader.Load<Font>(resPath);
            if (resFont is not null)
            {
                return resFont;
            }
        }

        if (!FileAccess.FileExists(resPath))
        {
            return null;
        }

        var bytes = FileAccess.GetFileAsBytes(resPath);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        var fontFile = new FontFile
        {
            Data = bytes,
            Antialiasing = TextServer.FontAntialiasing.Gray,
            GenerateMipmaps = true
        };

        return fontFile;
    }
}
