using Game.Domain;
using Godot;

namespace Game.Theme;

/// <summary>
/// 단일 역할에 대한 테마별 표시 데이터 리소스.
/// 도메인 계층의 RoleId만 참조하며, 테마 변경 시 .tres 파일 교체만으로 표시 이름/설명/아이콘을 바꿀 수 있다.
/// </summary>
[GlobalClass]
public partial class RoleConfig : Resource
{
    [Export]
    public RoleId RoleId { get; set; } = RoleId.Citizen;

    [Export]
    public string DisplayName { get; set; } = string.Empty;

    [Export(PropertyHint.MultilineText)]
    public string Description { get; set; } = string.Empty;

    [Export]
    public Texture2D? IconTexture { get; set; }
}
