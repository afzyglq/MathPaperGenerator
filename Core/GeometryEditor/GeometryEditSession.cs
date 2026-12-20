using System.Text.Json;
using MathPaperGenerator.Core;
using MathPaperGenerator.Editor;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 2D 几何编辑会话：负责**改动的可撤销性**与选中状态，不含任何 UI。
///
/// <para><b>为什么放在内核</b>：撤销栈与选中逻辑是纯数据操作，与画布无关；
/// 放在内核后桌面与手机共用同一套语义，也能被单元测试守住 ——
/// 而不是两端各写一份"看起来差不多"的撤销。</para>
///
/// <para><b>为什么用快照而不是命令模式</b>：几何数据本身就是可序列化的完整快照
/// （工程文件用的就是它），因此"压一份 JSON"是最短路径且**必然完整** ——
/// 命令模式要求每个操作都自己实现反向操作，漏一个就会出现"撤销后状态不对"的隐蔽缺陷。
/// 代价是每步一份快照的内存占用，而几何数据量很小（几十个对象），完全可接受。</para>
///
/// <para><b>与桌面端已知的差异</b>：桌面端 <c>GeometryCanvas.Undo()</c> 实际是
/// "删除最后一个对象"（见其实现代码），并非真正的撤销 ✗。
/// 手机端按需求做**真撤销/重做**；桌面端后续可切换到本会话以取得同样语义。</para>
///
/// <para><b>契约</b>：所有改动都必须先调用 <see cref="BeginChange"/> 再改
/// <see cref="Data"/>（或使用本类提供的 Add/Remove）。直接改 <see cref="Data"/>
/// 而不告知会话，撤销栈就会与真实状态脱节。</para>
/// </summary>
public sealed class GeometryEditSession
{
    private readonly Stack<string> _undoStack = new();
    private readonly Stack<string> _redoStack = new();
    private readonly List<string> _selectedIds = new();

    /// <summary>
    /// 当前几何数据。
    ///
    /// <para>**注意它会被替换**：撤销/重做是通过"换成快照反序列化出的新实例"实现的
    /// （因为撤销栈里存的是字符串）。因此调用方**不要长期持有它的引用**，
    /// 每次渲染都从 <see cref="Data"/> 现取。</para>
    /// </summary>
    public GeometryEditData Data { get; private set; }

    public GeometryEditSession(GeometryEditData data) => Data = data ?? new GeometryEditData();

    /// <summary>撤销栈快照数（诊断与测试用）。</summary>
    public int UndoDepth => _undoStack.Count;

    /// <summary>重做栈快照数（诊断与测试用）。</summary>
    public int RedoDepth => _redoStack.Count;

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// 记录一次可撤销改动。
    ///
    /// <para>必须在**改动之前**调用：它保存的是"改动前"的快照。
    /// 同时清空重做栈 —— 这是撤销/重做的通行语义（在旧分支上产生新分支后，
    /// 原来的重做路径已不可达）。</para>
    /// </summary>
    public void BeginChange()
    {
        _undoStack.Push(Snapshot());
        _redoStack.Clear();
    }

    /// <summary>撤销一步。无可撤销时什么也不做。</summary>
    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;

        _redoStack.Push(Snapshot());
        Data = Restore(_undoStack.Pop());

        PruneSelection();

        return true;
    }

    /// <summary>重做一步。无可重做时什么也不做。</summary>
    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;

        _undoStack.Push(Snapshot());
        Data = Restore(_redoStack.Pop());

        PruneSelection();

        return true;
    }

    // ===== 改动入口 =====

    /// <summary>加一个对象（可撤销）。</summary>
    public void Add(GeoObject obj) => AddRange(new[] { obj });

    /// <summary>
    /// 一次加入多个对象，**只占一格撤销历史**。
    ///
    /// <para>为什么需要它：画一条线段在实现上要落三个对象（两个端点 + 线段本身）。
    /// 若逐个调用 <see cref="Add"/>，用户按一次"撤销"只会退掉线段、
    /// 留下一对孤零零的端点 —— 那不是他理解的"撤销上一步"。</para>
    /// </summary>
    public void AddRange(IEnumerable<GeoObject> objects)
    {
        var list = objects.ToList();
        if (list.Count == 0) return;

        BeginChange();

        foreach (var obj in list) Data.Objects.Add(obj);
    }

    /// <summary>
    /// 删除一个对象（可撤销），并**连带删除依赖它的对象**。
    ///
    /// <para>为什么必须连带：线段/圆等对象持有的是 <see cref="GeoPoint"/> 引用，
    /// 删掉点却留下引用它的线段，就会得到一个"指向已删除点"的残缺对象 ——
    /// 渲染时被 <see cref="GeoObject.IsRenderable"/> 过滤掉而看不见，
    /// 但**会被原样存进工程文件**，成为随文件传播的脏数据。</para>
    /// </summary>
    public IReadOnlyList<GeoObject> Remove(GeoObject obj)
    {
        BeginChange();

        var removed = new List<GeoObject> { obj };

        if (obj is GeoPoint point)
        {
            // 依赖判定用统一的"定义点"口径（见 GeometryObjectPoints 的说明）
            foreach (var dependent in Data.Objects.Where(o => o != point && o.DependsOn(point)).ToList())
                removed.Add(dependent);
        }

        foreach (var item in removed) Data.Objects.Remove(item);

        _selectedIds.Clear();

        return removed;
    }

    // ===== 选中 =====

    /// <summary>当前选中的对象（按 Id 现求解，因此撤销/重做后依然有效）。</summary>
    public IReadOnlyList<GeoObject> Selected =>
        _selectedIds
            .Select(id => Data.Objects.FirstOrDefault(o => o.Id == id))
            .Where(o => o != null)
            .Select(o => o!)
            .ToList();

    /// <summary>选中的第一个对象（单选场景的便利入口）。</summary>
    public GeoObject? PrimarySelected => Selected.FirstOrDefault();

    /// <summary>选中/取消选中一个对象。传 <c>null</c> 等价于清空。</summary>
    public void Select(GeoObject? obj, bool additive = false)
    {
        if (!additive) _selectedIds.Clear();

        if (obj == null) return;

        if (_selectedIds.Contains(obj.Id)) _selectedIds.Remove(obj.Id);
        else _selectedIds.Add(obj.Id);
    }

    public void ClearSelection() => _selectedIds.Clear();

    /// <summary>当前选中的点（用于拖动/数值面板）。</summary>
    public IReadOnlyList<GeoPoint> SelectedPoints =>
        Selected.OfType<GeoPoint>().ToList();

    /// <summary>
    /// 在给定容差内找最上层的可命中对象（后添加的优先，与绘制顺序一致）。
    /// </summary>
    public GeoObject? HitTest(Point point, double tolerance)
    {
        for (var i = Data.Objects.Count - 1; i >= 0; i--)
        {
            var obj = Data.Objects[i];
            if (!GeoObject.IsRenderable(obj)) continue;
            if (obj.HitTest(point, tolerance)) return obj;
        }

        return null;
    }

    /// <summary>
    /// 移动一个点（可撤销）。返回是否发生了实际改动 ——
    /// 拖动结束但没真正移动时不该占一格撤销历史。
    /// </summary>
    public bool MovePoint(GeoPoint point, Point newPosition)
    {
        if (point.Position == newPosition) return false;

        BeginChange();
        point.Position = newPosition;

        return true;
    }

    // ===== 内部 =====

    private string Snapshot() => JsonSerializer.Serialize(Data, GeometryEditData.JsonOptions);

    private static GeometryEditData Restore(string snapshot) =>
        JsonSerializer.Deserialize<GeometryEditData>(snapshot, GeometryEditData.JsonOptions)
        ?? new GeometryEditData();

    /// <summary>
    /// 撤销/重做后清理已不存在的选中项（按 Id 判断）。
    ///
    /// <para>不这么做的话，面板上会显示"已选中某对象"而画布上什么都没有 ——
    /// 用户接着点"删除"就会删到别的东西或什么也删不掉。</para>
    /// </summary>
    private void PruneSelection()
    {
        var existing = Data.Objects.Select(o => o.Id).ToHashSet();
        _selectedIds.RemoveAll(id => !existing.Contains(id));
    }
}
