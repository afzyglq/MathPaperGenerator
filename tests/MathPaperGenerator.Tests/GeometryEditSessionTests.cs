using System.Linq;
using System.Text.Json;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using Xunit;

// 测试里统一用内核坐标（WPF 也有 Point，必须显式别名）
using Point = MathPaperGenerator.Core.Point;

namespace MathPaperGenerator.Tests;

/// <summary>
/// 2D 编辑会话（撤销/重做/选中/删除）的回归用例。
///
/// <para>这组用例守的是"改动可撤销"这条**用户可感知的正确性**：
/// 撤销栈与真实状态一旦脱节，表现为"点撤销后图形变错"，
/// 靠手工点几下很难发现，靠用例则一眼可见。</para>
/// </summary>
public class GeometryEditSessionTests
{
    private static GeometryEditSession NewSession() => new(new GeometryEditData());

    private static GeoPoint NewPoint(double x, double y, string label = "") =>
        new(new Point(x, y), label);

    [Fact]
    public void 添加可撤销与重做()
    {
        var session = NewSession();

        session.Add(NewPoint(10, 10, "A"));
        session.Add(NewPoint(20, 20, "B"));

        Assert.Equal(2, session.Data.Objects.Count);
        Assert.True(session.CanUndo);

        Assert.True(session.Undo());
        Assert.Single(session.Data.Objects);

        Assert.True(session.Undo());
        Assert.Empty(session.Data.Objects);
        Assert.False(session.CanUndo);

        Assert.True(session.Redo());
        Assert.Single(session.Data.Objects);
        Assert.Equal("A", ((GeoPoint)session.Data.Objects[0]).Label);
    }

    [Fact]
    public void 新的改动会清空重做栈()
    {
        var session = NewSession();

        session.Add(NewPoint(1, 1, "A"));
        session.Undo();

        Assert.True(session.CanRedo);

        session.Add(NewPoint(2, 2, "B"));

        Assert.False(session.CanRedo);
        Assert.Single(session.Data.Objects);
    }

    [Fact]
    public void 删除点会连带删除依赖它的线段()
    {
        var session = NewSession();

        var a = NewPoint(0, 0, "A");
        var b = NewPoint(100, 0, "B");
        var c = NewPoint(100, 100, "C");

        session.Add(a);
        session.Add(b);
        session.Add(c);
        session.Add(new GeoSegment(a, b));
        session.Add(new GeoSegment(b, c));

        // 删掉 b：两条线段都依赖它，必须一起消失（否则留下指向已删除点的残缺对象，
        // 渲染时看不见却会被原样存进工程文件）
        var removed = session.Remove(b);

        Assert.Equal(3, removed.Count);                          // b + 两条线段
        Assert.Equal(2, session.Data.Objects.Count);             // 只剩 a 与 c
        Assert.Contains(a, session.Data.Objects);
        Assert.Contains(c, session.Data.Objects);
        Assert.DoesNotContain(session.Data.Objects, o => o is GeoSegment);
    }

    [Fact]
    public void 撤销可恢复连带删除的对象()
    {
        var session = NewSession();

        var a = NewPoint(0, 0, "A");
        var b = NewPoint(10, 0, "B");

        session.Add(a);
        session.Add(b);
        session.Add(new GeoSegment(a, b));

        session.Remove(a);

        Assert.Single(session.Data.Objects);                     // 线段随 a 一起消失，只剩 b

        session.Undo();

        Assert.Equal(3, session.Data.Objects.Count);             // a、b 与线段全部回来
    }

    [Fact]
    public void 选中在撤销后依然有效_按Id求解()
    {
        var session = NewSession();

        var a = NewPoint(5, 5, "A");
        session.Add(a);
        session.Select(a);

        // 改动一次再撤销：数据对象被快照替换成新实例，但选中的 Id 仍在
        session.MovePoint(a, new Point(50, 50));
        session.Undo();

        var selected = Assert.Single(session.Selected);
        Assert.Equal("A", ((GeoPoint)selected).Label);
    }

    [Fact]
    public void 撤销把选中的对象删掉后选中被清理()
    {
        var session = NewSession();

        var a = NewPoint(1, 1, "A");
        session.Add(a);
        session.Select(a);

        session.Undo();   // 撤销"添加 a" → a 不存在了

        Assert.Empty(session.Selected);
    }

    [Fact]
    public void 移动到相同位置不产生撤销记录()
    {
        var session = NewSession();

        var a = NewPoint(3, 4, "A");
        session.Add(a);

        var depth = session.UndoDepth;

        Assert.False(session.MovePoint(a, new Point(3, 4)));
        Assert.Equal(depth, session.UndoDepth);

        Assert.True(session.MovePoint(a, new Point(6, 8)));
        Assert.Equal(depth + 1, session.UndoDepth);
    }

    [Fact]
    public void 命中测试返回最上层对象()
    {
        var session = NewSession();

        var lower = NewPoint(100, 100, "下");
        var upper = NewPoint(100, 100, "上");

        session.Add(lower);
        session.Add(upper);

        var hit = session.HitTest(new Point(102, 100), tolerance: 5);

        Assert.Same(upper, hit);
    }

    [Fact]
    public void 命中测试忽略残缺对象()
    {
        var session = NewSession();

        // 反序列化残缺数据：线段没有端点，不应被命中也不该抛异常
        session.Data.Objects.Add(new GeoSegment());

        Assert.Null(session.HitTest(new Point(0, 0), tolerance: 10));
    }

    [Fact]
    public void 快照往返后数据完全一致()
    {
        var session = NewSession();

        var a = NewPoint(0, 0, "A");
        var b = NewPoint(30, 40, "B");
        session.Add(a);
        session.Add(b);
        session.Add(new GeoSegment(a, b));

        var before = JsonSerializer.Serialize(session.Data, GeometryEditData.JsonOptions);

        session.MovePoint(a, new Point(7, 7));
        session.Undo();

        var after = JsonSerializer.Serialize(session.Data, GeometryEditData.JsonOptions);

        Assert.Equal(before, after);
    }

    [Fact]
    public void 删除单个点不影响不相干的线段()
    {
        var session = NewSession();

        var a = NewPoint(0, 0, "A");
        var b = NewPoint(10, 0, "B");
        var c = NewPoint(20, 0, "C");
        var d = NewPoint(30, 0, "D");

        session.Add(a);
        session.Add(b);
        session.Add(c);
        session.Add(d);
        session.Add(new GeoSegment(a, b));
        session.Add(new GeoSegment(c, d));

        var removed = session.Remove(a);

        Assert.Equal(2, removed.Count);                          // a 与依赖它的那条线段
        Assert.Equal(4, session.Data.Objects.Count);             // b、c、d 与第二条线段都还在
        Assert.Single(session.Data.Objects.OfType<GeoSegment>());
    }
}
