using System;
using Game.Domain;
using Godot;

namespace Game.UI;

/// <summary>
/// 보드게임 3:4 카드 프레임 PNG 상단 중앙의 원형 메달 슬롯에 그려지는 진영별 미니 엠블럼 벡터 노드.
/// - 시민 진영(Citizen): 빙하 결정(눈꽃/방패 톤) 엠블럼
/// - 포식자 진영(Predator): 황금·크림슨 송곳니/크레스트 엠블럼
/// - 점박이 물범(Insane, Result 공개 전용): 바이올렛·골드 물음표(?) 엠블럼
/// - 주의: 경기 진행 중 RoleAssign/하단 카드에는 반드시 DisplayRole을 전달해 TrueRole 은닉 불변 조건을 지킨다.
/// </summary>
[GlobalClass]
public partial class CardFactionMedallionNode : Control
{
    private enum EmblemKind
    {
        Citizen,
        Predator,
        Insane
    }

    private EmblemKind _kind = EmblemKind.Citizen;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void SetRole(RoleId roleId)
    {
        _kind = roleId switch
        {
            RoleId.Insane => EmblemKind.Insane,
            _ when roleId.GetFaction() == Faction.Predator => EmblemKind.Predator,
            _ => EmblemKind.Citizen
        };
        QueueRedraw();
    }

    public override void _Draw()
    {
        var s = Size;
        var radius = Mathf.Min(s.X, s.Y) * 0.44f;
        if (radius < 2.5f)
        {
            return;
        }

        var center = s * 0.5f;
        switch (_kind)
        {
            case EmblemKind.Citizen:
                DrawCitizenIceEmblem(center, radius);
                break;
            case EmblemKind.Predator:
                DrawPredatorFangEmblem(center, radius);
                break;
            case EmblemKind.Insane:
                DrawInsaneMysteryEmblem(center, radius);
                break;
        }
    }

    private void DrawCitizenIceEmblem(Vector2 c, float r)
    {
        // 밝은 크림 메달 배경 위에서 또렷한 빙하 블루 육각 눈꽃·방패 엠블럼
        var deepBlue = new Color(0.08f, 0.36f, 0.62f, 1.0f);
        var iceCyan = new Color(0.24f, 0.74f, 0.96f, 1.0f);
        var stroke = Mathf.Clamp(r * 0.24f, 1.4f, 4.0f);

        for (var i = 0; i < 6; i++)
        {
            var angle = i * Mathf.Pi / 3.0f - Mathf.Pi * 0.5f;
            var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var tip = c + dir * r;
            DrawLine(c, tip, deepBlue, stroke + 1.0f, antialiased: true);
            DrawLine(c, tip, iceCyan, stroke * 0.55f, antialiased: true);

            // 작은 가지
            var branchBase = c + dir * (r * 0.56f);
            var leftDir = new Vector2(Mathf.Cos(angle + 0.65f), Mathf.Sin(angle + 0.65f));
            var rightDir = new Vector2(Mathf.Cos(angle - 0.65f), Mathf.Sin(angle - 0.65f));
            DrawLine(branchBase, branchBase + leftDir * (r * 0.30f), deepBlue, stroke * 0.68f, antialiased: true);
            DrawLine(branchBase, branchBase + rightDir * (r * 0.30f), deepBlue, stroke * 0.68f, antialiased: true);
        }

        DrawCircle(c, r * 0.30f, deepBlue);
        DrawCircle(c, r * 0.16f, Colors.White);
    }

    private void DrawPredatorFangEmblem(Vector2 c, float r)
    {
        // 짙은 버건디 메달 배경 위에서 강렬하게 빛나는 황금·크림슨 포식자 송곳니 크레스트
        var darkOutline = new Color(0.16f, 0.04f, 0.06f, 1.0f);
        var gold = new Color(1.00f, 0.82f, 0.28f, 1.0f);
        var crimson = new Color(0.96f, 0.22f, 0.30f, 1.0f);

        // 뾰족한 4각 다이아몬드 + 상단 송곳니 3개 실루엣
        Vector2[] outerStar =
        [
            c + new Vector2(0f, -r * 0.98f),
            c + new Vector2(r * 0.34f, -r * 0.32f),
            c + new Vector2(r * 0.96f, 0f),
            c + new Vector2(r * 0.34f, r * 0.32f),
            c + new Vector2(0f, r * 0.98f),
            c + new Vector2(-r * 0.34f, r * 0.32f),
            c + new Vector2(-r * 0.96f, 0f),
            c + new Vector2(-r * 0.34f, -r * 0.32f)
        ];
        DrawColoredPolygon(outerStar, darkOutline);

        var innerScale = 0.82f;
        var innerStar = new Vector2[outerStar.Length];
        for (var i = 0; i < outerStar.Length; i++)
        {
            innerStar[i] = c + (outerStar[i] - c) * innerScale;
        }

        DrawColoredPolygon(innerStar, gold);

        // 중앙 붉은 포식자 보석
        Vector2[] gem =
        [
            c + new Vector2(0f, -r * 0.44f),
            c + new Vector2(r * 0.34f, 0f),
            c + new Vector2(0f, r * 0.44f),
            c + new Vector2(-r * 0.34f, 0f)
        ];
        DrawColoredPolygon(gem, crimson);
        DrawCircle(c + new Vector2(-r * 0.08f, -r * 0.12f), Mathf.Max(1.0f, r * 0.10f), Colors.White with { A = 0.9f });
    }

    private void DrawInsaneMysteryEmblem(Vector2 c, float r)
    {
        // 밝은 크림 메달 배경 위에서 선명한 바이올렛·골드 물음표(?) 심볼
        var violetDark = new Color(0.32f, 0.09f, 0.52f, 1.0f);
        var violetBright = new Color(0.64f, 0.24f, 0.94f, 1.0f);
        var gold = new Color(0.98f, 0.78f, 0.20f, 1.0f);
        var stroke = Mathf.Clamp(r * 0.34f, 1.8f, 5.2f);

        // 물음표 상단 아치 + 목 부분 (부드러운 폴리라인)
        const int arcSteps = 12;
        var pts = new Vector2[arcSteps + 2];
        var arcCenter = c + new Vector2(0f, -r * 0.26f);
        var arcRadius = r * 0.42f;
        for (var i = 0; i <= arcSteps; i++)
        {
            // 왼쪽 아래(-165 deg) -> 위(-90 deg) -> 오른쪽(25 deg)
            var t = i / (float)arcSteps;
            var angle = Mathf.Lerp(-Mathf.Pi * 0.95f, Mathf.Pi * 0.18f, t);
            pts[i] = arcCenter + new Vector2(Mathf.Cos(angle) * arcRadius, Mathf.Sin(angle) * arcRadius);
        }

        pts[arcSteps + 1] = c + new Vector2(0f, r * 0.26f);

        DrawPolyline(pts, violetDark, stroke + 1.4f, antialiased: true);
        DrawPolyline(pts, violetBright, stroke * 0.65f, antialiased: true);

        // 하단 황금 점
        var dotCenter = c + new Vector2(0f, r * 0.66f);
        DrawCircle(dotCenter, Mathf.Max(1.8f, stroke * 0.62f), violetDark);
        DrawCircle(dotCenter, Mathf.Max(1.2f, stroke * 0.42f), gold);
    }
}
