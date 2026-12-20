namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 几何对象的"定义点"查询。
///
/// <para><b>为什么单独抽出来</b>：这个映射有三处消费者 —— 删除时的连带判定、
/// 选中高亮（要在定义点上画标记）、拖动（要知道拖的是哪个点）。
/// 三处各写一份 switch 是典型的分歧来源：将来新增一种对象时，
/// 只改其中一处就会出现"能删但高亮不对"这种半对半错的状态。
/// 因此口径只保留这一个。</para>
///
/// <para>返回的列表可能为空（无法识别的类型），也可能含 <c>null</c>
/// （反序列化得到的残缺对象）—— 后者由 <see cref="GeoObject.IsRenderable"/> 把关，
/// 这里只负责**过滤掉空引用**，不负责判定完整性。</para>
/// </summary>
public static class GeometryObjectPoints
{
    /// <summary>取对象的定义点（不含空引用）。</summary>
    public static IReadOnlyList<GeoPoint> GetDefiningPoints(this GeoObject? obj)
    {
        var points = obj switch
        {
            GeoPoint p => new[] { p },
            GeoSegment s => new[] { s.Start, s.End },
            GeoCircle c => new[] { c.Center, c.RadiusPoint },
            GeoEllipse e => new[] { e.Center, e.RadiusXPoint, e.RadiusYPoint },
            GeoAngle a => new[] { a.Vertex, a.Point1, a.Point2 },
            GeoPerpMark p => new[] { p.Vertex, p.Point1, p.Point2 },
            GeoVector v => new[] { v.Start, v.End },
            GeoRay r => new[] { r.Start, r.End },
            GeoEqualMark m => new[] { m.Start, m.End },
            GeoParallelMark m => new[] { m.Start, m.End },
            _ => Array.Empty<GeoPoint>(),
        };

        return points.Where(p => p != null).ToList();
    }

    /// <summary>对象是否依赖（引用）某个点。</summary>
    public static bool DependsOn(this GeoObject obj, GeoPoint point) =>
        obj.GetDefiningPoints().Any(p => ReferenceEquals(p, point));
}
