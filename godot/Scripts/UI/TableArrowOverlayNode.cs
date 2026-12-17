using System;
using System.Collections.Generic;
using Godot;

namespace Game.UI;

/// <summary>
/// 원형 테이블 위에서 좌석 간 지목 화살표(밤 본인 행동 지목, 낮 본인 투표 지목, '의심!' 핑 붉은 지목 선)를
/// 부드러운 2차 베지어 곡선 + 화살촉 + 이동 펄스로 그리는 전용 오버레이 노드.
/// </summary>
[GlobalClass]
public partial class TableArrowOverlayNode : Control
{
    private sealed class TempArrow
    {
        public long FromPeerId { get; init; }
        public long ToPeerId { get; init; }
        public Color Color { get; init; }
        public float Width { get; init; }
        public float RemainingSeconds { get; set; }
        public float TotalSeconds { get; init; }
    }

    private readonly List<TempArrow> _tempArrows = new();
    private Func<long, Vector2?>? _seatCenterResolver;

    private long? _localArrowFromId;
    private long? _localArrowToId;
    private Color _localArrowColor = new(1.0f, 0.84f, 0.30f, 0.95f);
    private float _elapsed;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 11;
    }

    public void BindSeatResolver(Func<long, Vector2?> resolver)
    {
        _seatCenterResolver = resolver;
    }

    public void SetLocalTargetArrow(long fromPeerId, long toPeerId, Color color)
    {
        if (fromPeerId == toPeerId)
        {
            ClearLocalTargetArrow();
            return;
        }

        _localArrowFromId = fromPeerId;
        _localArrowToId = toPeerId;
        _localArrowColor = color;
        QueueRedraw();
    }

    public void ClearLocalTargetArrow()
    {
        _localArrowFromId = null;
        _localArrowToId = null;
        QueueRedraw();
    }

    public void AddTemporaryArrow(long fromPeerId, long toPeerId, Color color, float durationSeconds = 1.7f, float width = 5.0f)
    {
        if (fromPeerId == toPeerId)
        {
            return;
        }

        _tempArrows.Add(new TempArrow
        {
            FromPeerId = fromPeerId,
            ToPeerId = toPeerId,
            Color = color,
            Width = width,
            RemainingSeconds = durationSeconds,
            TotalSeconds = MathF.Max(0.1f, durationSeconds)
        });
        QueueRedraw();
    }

    public void ClearAllArrows()
    {
        _localArrowFromId = null;
        _localArrowToId = null;
        _tempArrows.Clear();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        var dt = (float)delta;
        _elapsed += dt;

        var needsRedraw = _localArrowFromId.HasValue && _localArrowToId.HasValue;

        for (var i = _tempArrows.Count - 1; i >= 0; i--)
        {
            _tempArrows[i].RemainingSeconds -= dt;
            if (_tempArrows[i].RemainingSeconds <= 0f)
            {
                _tempArrows.RemoveAt(i);
            }

            needsRedraw = true;
        }

        if (needsRedraw)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (_seatCenterResolver is null)
        {
            return;
        }

        var tableCenter = Size * 0.5f;

        if (_localArrowFromId.HasValue && _localArrowToId.HasValue)
        {
            var fromPos = _seatCenterResolver(_localArrowFromId.Value);
            var toPos = _seatCenterResolver(_localArrowToId.Value);
            if (fromPos.HasValue && toPos.HasValue)
            {
                DrawCurvedArrow(fromPos.Value, toPos.Value, tableCenter, _localArrowColor, width: 4.5f, alpha: 0.92f, dashed: true);
            }
        }

        foreach (var arrow in _tempArrows)
        {
            var fromPos = _seatCenterResolver(arrow.FromPeerId);
            var toPos = _seatCenterResolver(arrow.ToPeerId);
            if (!fromPos.HasValue || !toPos.HasValue)
            {
                continue;
            }

            var progress = arrow.RemainingSeconds / arrow.TotalSeconds;
            var alpha = Mathf.Clamp(progress * 1.4f, 0f, 1f);
            DrawCurvedArrow(fromPos.Value, toPos.Value, tableCenter, arrow.Color, arrow.Width, alpha, dashed: false);
        }
    }

    private void DrawCurvedArrow(
        Vector2 rawFrom,
        Vector2 rawTo,
        Vector2 tableCenter,
        Color baseColor,
        float width,
        float alpha,
        bool dashed)
    {
        var dir = rawTo - rawFrom;
        var length = dir.Length();
        if (length < 40f)
        {
            return;
        }

        var unit = dir / length;
        var start = rawFrom + unit * 52f;
        var end = rawTo - unit * 58f;
        if ((end - start).Length() < 20f)
        {
            return;
        }

        // 테이블 중심 쪽으로 살짝 휘는 2차 베지어 제어점
        var mid = (start + end) * 0.5f;
        var control = mid.Lerp(tableCenter, 0.34f);

        const int segments = 22;
        var points = new Vector2[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var t = i / (float)segments;
            points[i] = EvaluateQuadraticBezier(start, control, end, t);
        }

        var outlineColor = new Color(0.04f, 0.09f, 0.16f, alpha * 0.90f);
        var glowColor = baseColor with { A = alpha * 0.32f };
        var lineColor = baseColor with { A = alpha };

        // 밝은 유빙(table_arctic.png) 위에서도 화살표가 묻히지 않도록 어두운 외곽선 케이싱을 먼저 그린다.
        if (dashed)
        {
            DrawPolyline(points, glowColor, width + 8f, antialiased: true);
            for (var i = 0; i < segments; i += 2)
            {
                DrawLine(points[i], points[i + 1], outlineColor, width + 4.4f, antialiased: true);
                DrawLine(points[i], points[i + 1], lineColor, width, antialiased: true);
            }
        }
        else
        {
            DrawPolyline(points, glowColor, width + 9f, antialiased: true);
            DrawPolyline(points, outlineColor, width + 4.6f, antialiased: true);
            DrawPolyline(points, lineColor, width, antialiased: true);
        }

        // 이동하는 발광 펄스 점 (어두운 테두리 포함)
        var pulseT = (_elapsed * 0.95f) % 1.0f;
        var pulsePos = EvaluateQuadraticBezier(start, control, end, pulseT);
        DrawCircle(pulsePos, width * 1.25f + 2.2f, outlineColor);
        DrawCircle(pulsePos, width * 1.15f, Colors.White with { A = alpha * 0.98f });

        // 화살촉 삼각형 (어두운 외곽선 + 메인 채움)
        var tipDir = (points[segments] - points[segments - 1]).Normalized();
        var perp = new Vector2(-tipDir.Y, tipDir.X);
        var headLength = 17f + width;
        var headWidth = 10f + width * 0.72f;
        var headTip = end + tipDir * 7f;
        var headLeft = headTip - tipDir * headLength + perp * headWidth;
        var headRight = headTip - tipDir * headLength - perp * headWidth;

        var outTip = headTip + tipDir * 3.5f;
        var outLeft = headLeft - tipDir * 2.5f + perp * 3.2f;
        var outRight = headRight - tipDir * 2.5f - perp * 3.2f;
        DrawColoredPolygon([outTip, outLeft, outRight], outlineColor);
        DrawColoredPolygon([headTip, headLeft, headRight], lineColor);
    }

    private static Vector2 EvaluateQuadraticBezier(Vector2 p0, Vector2 p1, Vector2 p2, float t)
    {
        var u = 1f - t;
        return u * u * p0 + 2f * u * t * p1 + t * t * p2;
    }
}
