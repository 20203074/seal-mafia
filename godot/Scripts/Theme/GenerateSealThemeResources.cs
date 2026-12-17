#if TOOLS
using Godot;

namespace Game.Theme;

/// <summary>
/// Godot 에디터 스크립트 편집기에서 이 파일을 열고 [File > Run] (Ctrl+Shift+X)으로 실행하면
/// res://Resources/Roles/seal_*.tres 7개와 res://Resources/Themes/seal_theme.tres를
/// ResourceSaver API로 자동 생성한다.
/// </summary>
[Tool]
public partial class GenerateSealThemeResources : EditorScript
{
    private const string RolesDir = "res://Resources/Roles";
    private const string ThemesDir = "res://Resources/Themes";

    public override void _Run()
    {
        DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(RolesDir));
        DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(ThemesDir));

        var savedRoles = new Godot.Collections.Array<RoleConfig>();

        foreach (var def in SealThemeFactory.DefaultRoleDefinitions)
        {
            var roleResourcePath = $"{RolesDir}/{def.FileSlug}.tres";
            var roleConfig = new RoleConfig
            {
                RoleId = def.RoleId,
                DisplayName = def.DisplayName,
                Description = def.Description,
                IconTexture = ArtTextureLoader.LoadRoleBadgeTexture(def.BadgeSlug)
            };

            var saveError = ResourceSaver.Save(roleConfig, roleResourcePath);
            if (saveError != Error.Ok)
            {
                GD.PushError($"[GenerateSealThemeResources] RoleConfig 저장 실패 ({roleResourcePath}): {saveError}");
                return;
            }

            // 외부 리소스 참조(ext_resource)로 연결되도록 저장 직후 다시 로드한다.
            var loadedRole = ResourceLoader.Load<RoleConfig>(roleResourcePath, cacheMode: ResourceLoader.CacheMode.Replace);
            savedRoles.Add(loadedRole ?? roleConfig);
        }

        var themeData = SealThemeFactory.CreateDefaultSealTheme();
        themeData.Roles = savedRoles;

        var themeError = ResourceSaver.Save(themeData, SealThemeFactory.DefaultSealThemeResourcePath);
        if (themeError != Error.Ok)
        {
            GD.PushError(
                $"[GenerateSealThemeResources] ThemeData 저장 실패 ({SealThemeFactory.DefaultSealThemeResourcePath}): {themeError}");
            return;
        }

        EditorInterface.Singleton.GetResourceFilesystem().Scan();
        GD.Print(
            $"[GenerateSealThemeResources] 물범 테마 리소스 생성 완료: Roles 7종 + {SealThemeFactory.DefaultSealThemeResourcePath}");
    }
}
#endif
