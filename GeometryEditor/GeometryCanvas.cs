using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MathPaperGenerator.Editor;

// 画布内部的**坐标**统一使用内核类型（Point/Vector）。
//
// 理由：模型层（Core）的坐标就是这些类型，若画布内部仍用 WPF 类型，
// 每次与模型交换坐标都要转换（实测有 180 余处）。
//
// 只别名 Point/Vector，**不**别名 Size/Color：后两者与 WPF 的混合更密
// （RenderSize、ArrangeOverride 的签名、以及大量 new SolidColorBrush(color)），
// 实测别名后错误总数并没有减少（212 对 234），因此改为在真正的 WPF 边界逐点转换。
// 绘制调用处的转换由 CanvasDrawExtensions 的扩展重载自动完成，调用点无需改动。
using Point = MathPaperGenerator.Core.Point;
using Vector = MathPaperGenerator.Core.Vector;

namespace MathPaperGenerator.GeometryEditor;

public enum GeoTool
{
    Move, Select, Point, Segment, Perpendicular, Parallel, Circle, Ellipse, Angle, AngleMark, PerpMark,
    Vector, Ray, EqualMark, ParallelMark
}

/// <summary>
/// 几何编辑画布：渲染所有几何对象并处理鼠标交互
/// </summary>
public class GeometryCanvas : FrameworkElement, IDisposable
{
    private readonly VisualCollection _visuals;
    private DrawingVisual _mainVisual;

    // 数据
    public List<GeoObject> Objects { get; } = new();
    public List<GeoPoint> Points => Objects.OfType<GeoPoint>().ToList();
    public List<GeoSegment> Segments => Objects.OfType<GeoSegment>().ToList();
    public CoordinateSystem Coord { get; set; } = new();
    public List<FunctionDef> Functions { get; } = new();
    /// <summary>
    /// 为true时，几何对象使用数学坐标，渲染时自动通过Coord.ToScreen转换。
    /// 脚本导入设为true；交互式编辑器保持false（对象已是屏幕坐标）。
    /// </summary>
    public bool UseMathCoords { get; set; } = false;
    /// <summary>新建线段的默认线型（由编辑器工具栏ComboBox控制）</summary>
    public LineStyle DefaultSegmentStyle { get; set; } = LineStyle.Solid;

    // 工具状态
    public GeoTool CurrentTool { get; set; } = GeoTool.Move;
    public bool SnapEnabled { get; set; } = false;
    public bool ParallelPerpFixed { get; set; } = false;
    public bool AutoLabel { get; set; } = false;

    // 交互状态
    private GeoObject? _dragObject;
    private GeoPoint? _dragPoint;
    private bool _isShiftDragging; // shift拖动模式
    private Point _dragStart;
    private Point _lastMousePos;
    private readonly List<Point> _toolClickPoints = new();
    private GeoSegment? _toolBaseSegment; // 垂线/平行线的基准线段
    private Point? _segmentStart; // 线段绘制起点
    private GeoPoint? _segmentStartPoint; // 线段起点复用的已有点
    private GeoSnapResult? _segmentStartSnap; // 线段起点按下时的吸附结果
    private bool _isDrawingSegment;
    private int _autoLabelIndex = 0;

    // 预览
    private Point _previewPoint;
    private bool _showPreview;
    private readonly GeoSnapEngine2D _snapEngine = new();
    private GeoSnapResult? _snapResult;

    // 动画与悬停
    private long _animTime; // 动画时间戳(ms)
    private GeoObject? _hoverObject;
    private GeoObject? _lastCreatedObject; // 最后创建的对象(用于闪光动画)
    private long _lastCreatedTime; // 创建时间戳
    private System.Windows.Threading.DispatcherTimer? _animTimer;

    // 选择模式状态
    private readonly HashSet<GeoObject> _selectedObjects = new();
    private bool _isBoxSelecting;
    private Point _boxSelectStart;
    private Point _boxSelectEnd;

    // 渲染参数

    /// <summary>默认前景色（深色主题下的浅灰）。</summary>
    private static readonly Color DefaultForegroundColor = Color.FromRgb(0xE8, 0xE8, 0xE8);

    /// <summary>
    /// 默认前景色的共享笔刷，供离屏渲染在不指定颜色时使用。
    ///
    /// 必须冻结：它会被多个线程各自的离屏画布同时使用，
    /// 未冻结的 Freezable 跨线程使用会抛异常。
    /// </summary>
    public static Brush DefaultForeground { get; } = CreateFrozenBrush(DefaultForegroundColor);

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public Brush ForegroundBrush { get; set; } = new SolidColorBrush(DefaultForegroundColor);
    public double FontSize { get; set; } = 14;
    private readonly Typeface _typeface;

    /// <summary>创建交互式编辑器用的画布（含 30fps 动画心跳）。</summary>
    /// <remarks>
    /// 必须保留一个**真正的**无参构造函数：XAML 中的
    /// <c>&lt;GeometryCanvas x:Name="..."/&gt;</c>（见 GeometryEditorWindow / ScriptImportWindow）
    /// 要求类型具备无参构造，而"带默认值的参数"不算——那样会在标记编译阶段报 MC3054。
    /// </remarks>
    public GeometryCanvas()
        : this(enableAnimation: true)
    {
    }

    /// <summary>
    /// 创建几何画布。
    /// </summary>
    /// <param name="enableAnimation">
    /// 是否启动 30fps 动画心跳。只有交互式编辑器需要它（脉冲、悬停、创建闪光等效果）；
    /// 导出、重渲染这类离屏用途应传 <c>false</c>——定时器被 Dispatcher 强引用，常驻空转纯属浪费。
    /// </param>
    public GeometryCanvas(bool enableAnimation)
    {
        _visuals = new VisualCollection(this);
        _mainVisual = new DrawingVisual();
        _visuals.Add(_mainVisual);
        _typeface = new Typeface(new FontFamily("Cambria Math, Times New Roman"),
            FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);

        ClipToBounds = true;
        Focusable = true;

        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        KeyDown += OnKeyDown;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)); // 匹配窗口背景，去除可见边界

        // 动画定时器 - 用于脉冲、悬停、创建闪光等效果
        _animTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33), // ~30fps
        };
        _animTimer.Tick += OnAnimationTick;

        // 离屏渲染不需要心跳：那些场景不会产生悬停/创建动画，OnAnimationTick 本来也不会重绘，
        // 让定时器常驻只是白白占用 UI 线程调度。
        if (enableAnimation)
            _animTimer.Start();
    }

    /// <summary>
    /// 动画心跳：仅在确有需要动画的对象时重绘。
    /// 注意：本控件会被大量临时创建（加载工程、PDF 导出、脚本解析时都会 new 一个用于渲染），
    /// 而 DispatcherTimer 被 Dispatcher 强引用，若不显式释放就会一直空转并连同控件一起泄漏，
    /// 因此临时实例必须 using / 显式 Dispose（见 <see cref="Dispose"/>）。
    /// </summary>
    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _animTime = Environment.TickCount64;
        if (_snapResult != null || _hoverObject != null || _showPreview || _lastCreatedObject != null)
            Redraw();
    }

    private bool _disposed;

    /// <summary>
    /// 停止并解绑动画定时器。
    /// 临时画布（导出/重新渲染）用完必须调用，否则 30fps 定时器会随控件一起泄漏并持续空转。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _animTimer?.Stop();
            if (_animTimer != null)
                _animTimer.Tick -= OnAnimationTick;
        }
        catch { }
    }

    public Brush Background { get; set; }

    /// <summary>
    /// 导出时的"显示缩放补偿"系数。
    /// 几何图片在文档里会按 GeoImageContainer 的规则被整体缩放（图画得越大、显示时缩得越小），
    /// 若不补偿，点标 / 角标文字和线宽就会跟着一起变小。
    /// 导出时把它设为 "原始尺寸 / 文档显示尺寸"，使文字与线宽在**文档中的最终显示大小保持一致**。
    /// </summary>
    private double _contentScale = 1.0;

    public Pen CreatePen(double thickness)
    {
        return new Pen(ForegroundBrush, thickness * _contentScale);
    }

    /// <summary>
    /// 当前 DPI 缩放比例。传给 FormattedText 用于正确计算字形度量，
    /// 写死 1.0 会在高分屏（125%/150% 缩放）下导致文字模糊或偏移。
    /// </summary>
    private double _pixelsPerDip = 1.0;

    public FormattedText FormatText(string text, double size)
    {
        return new FormattedText(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, _typeface, size * _contentScale, ForegroundBrush, _pixelsPerDip);
    }

    /// <summary>
    /// 按**最终**字号排版文字（不再乘内容缩放）。
    ///
    /// <para>供图元绘制后端使用：图元里的字号已由内核按显示缩放补偿过，
    /// 再乘一次就会让导出到文档的文字明显偏大。老的 <see cref="FormatText"/>
    /// 保留给尚未迁移的对象（它们传的是原始字号、由画布负责补偿）。</para>
    /// </summary>
    public FormattedText FormatTextFinal(string text, double finalSize)
    {
        return new FormattedText(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, _typeface, finalSize, ForegroundBrush, _pixelsPerDip);
    }

    /// <summary>
    /// 构造 2D 渲染上下文，供对象发射图元时使用。
    ///
    /// <para>它是"画布状态 → 平台无关上下文"的唯一转换点：坐标模式、画布尺寸、
    /// 前景色、字号、显示缩放与坐标映射都在这里汇总。对象因此不再需要认识画布。</para>
    /// </summary>
    public RenderContext2D CreateRenderContext2D() =>
        new(
            UseMathCoords,
            RenderSize.ToCore(),
            (ForegroundBrush as SolidColorBrush)?.Color.ToCore() ?? DefaultForegroundColor.ToCore(),
            FontSize,
            _contentScale,
            mathToScreen: p => Coord.ToScreen(p.X, p.Y),
            // 全限定：本文件不能整体 using MathPaperGenerator.Core（Point/Color 会与 WPF 冲突）
            mathBounds: new MathPaperGenerator.Core.MathBounds2D(Coord.XMin, Coord.XMax, Coord.YMin, Coord.YMax));

    /// <summary>
    /// 绘制文本。
    /// 关键：把文字先转成**矢量轮廓**再绘制，而不是直接 DrawText。
    /// 这样生成的 DrawingImage 里只有路径、**不携带字体引用**，
    /// 打印 / XPS 时就不需要嵌入字体——可避免"某字体（如 cambria.ttc 中的 Cambria Math）
    /// 无法嵌入导致打印失败"，同时保留矢量输出（比位图更清晰）。
    /// </summary>
    // 这是"画布 → WPF"的边界方法（内部会把文字转成矢量轮廓绘制），因此参数用 WPF 类型
    public void DrawText(DrawingContext dc, FormattedText formattedText, System.Windows.Point origin)
    {
        if (formattedText == null) return;

        var geometry = formattedText.BuildGeometry(new System.Windows.Point(origin.X, origin.Y));
        if (geometry == null) return;

        dc.DrawGeometry(ForegroundBrush, null, geometry);
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    public void Redraw()
    {
        // 刷新 DPI 缩放；控件尚未挂到视觉树（临时导出画布）时取默认值
        try { _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }

        // 自动适配画布大小
        if (Coord.AutoFit && RenderSize.Width > 0 && RenderSize.Height > 0)
        {
            Coord.AutoFitToCanvas(RenderSize.Width, RenderSize.Height);
        }

        using var dc = _mainVisual.RenderOpen();
        dc.DrawRectangle(Background, null, new Rect(0, 0, RenderSize.Width, RenderSize.Height));

        // 渲染坐标系 / 函数 / 几何对象
        PaintScene(dc);

        // 渲染预览
        if (_showPreview)
        {
            RenderPreview(dc);
        }

        // 渲染吸附提示（带脉冲动画）
        if (_snapResult != null && SnapEnabled)
        {
            var snapPos = _snapResult.Position;
            double pulse = 10 + Math.Sin(_animTime * 0.008) * 3;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x50, 0xB1, 0x80, 0xD7)), null,
                snapPos, pulse, pulse);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xB1, 0x80, 0xD7)), 1.5),
                snapPos, pulse + 4, pulse + 4);
            DrawSnapGlyph(dc, _snapResult, snapPos);
        }

        // 渲染悬停高亮
        if (_hoverObject != null)
        {
            RenderHoverHighlight(dc);
        }

        // 渲染工具提示
        RenderToolHint(dc);

        // 渲染选择高亮
        RenderSelection(dc);

        // 渲染创建闪光动画
        RenderCreationFlash(dc);
    }

    /// <summary>
    /// 渲染选中对象的高亮和框选矩形
    /// </summary>
    private void RenderSelection(DrawingContext dc)
    {
        // 选中对象高亮
        var selPen = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x9A, 0xCC)), 1.5);
        var selBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x9A, 0xCC));
        foreach (var obj in _selectedObjects)
        {
            switch (obj)
            {
                case GeoPoint p:
                    dc.DrawEllipse(selBrush, selPen, p.Position, 8, 8);
                    break;
                case GeoSegment s:
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x00, 0x9A, 0xCC)), 4),
                        s.Start.Position, s.End.Position);
                    // 端点高亮
                    dc.DrawEllipse(selBrush, selPen, s.Start.Position, 5, 5);
                    dc.DrawEllipse(selBrush, selPen, s.End.Position, 5, 5);
                    break;
                case GeoCircle c:
                    dc.DrawEllipse(null, selPen, c.Center.Position, c.Radius + 2, c.Radius + 2);
                    dc.DrawEllipse(selBrush, selPen, c.Center.Position, 5, 5);
                    break;
                case GeoAngle a:
                    dc.DrawEllipse(selBrush, selPen, a.Vertex.Position, 8, 8);
                    break;
                case GeoPerpMark pm:
                    dc.DrawEllipse(selBrush, selPen, pm.Vertex.Position, 8, 8);
                    break;
            }
        }

        // 框选矩形
        if (_isBoxSelecting)
        {
            var rect = new Rect(new System.Windows.Point(_boxSelectStart.X, _boxSelectStart.Y), new System.Windows.Point(_boxSelectEnd.X, _boxSelectEnd.Y));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0x9A, 0xCC)),
                             new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x9A, 0xCC)), 1), rect);
        }
    }

    /// <summary>
    /// 删除当前选中的所有对象
    /// </summary>
    public void DeleteSelected()
    {
        if (_selectedObjects.Count == 0) return;
        foreach (var obj in _selectedObjects.ToList())
        {
            Objects.Remove(obj);
        }
        _selectedObjects.Clear();
        // 被删对象上的附着点退化为自由点
        GeoAttachment2D.RefreshAttachedPoints(Objects);
        Redraw();
    }

    /// <summary>
    /// 清除选择
    /// </summary>
    public void ClearSelection()
    {
        _selectedObjects.Clear();
        Redraw();
    }

    /// <summary>
    /// 获取当前选中的对象列表（只读）
    /// </summary>
    public IReadOnlyList<GeoObject> GetSelectedObjects() => _selectedObjects.ToList();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete || e.Key == Key.Back)
        {
            if (_selectedObjects.Count > 0)
            {
                DeleteSelected();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            ResetToolState();
            ClearSelection();
            e.Handled = true;
        }
    }

    /// <summary>
    /// 添加对象并触发创建闪光动画
    /// </summary>
    private void AddObject(GeoObject obj)
    {
        Objects.Add(obj);
        _lastCreatedObject = obj;
        _lastCreatedTime = Environment.TickCount64;
    }

    /// <summary>
    /// 渲染对象创建时的闪光扩散动画
    /// </summary>
    private void RenderCreationFlash(DrawingContext dc)
    {
        if (_lastCreatedObject == null) return;

        long elapsed = Environment.TickCount64 - _lastCreatedTime;
        if (elapsed > 600)
        {
            _lastCreatedObject = null;
            return;
        }

        double progress = elapsed / 600.0;
        byte alpha = (byte)((1 - progress) * 0x90);
        var flashPen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 0x00, 0x9A, 0xCC)), 2);

        switch (_lastCreatedObject)
        {
            case GeoPoint p:
                double ringR = 4 + progress * 18;
                dc.DrawEllipse(null, flashPen, p.Position, ringR, ringR);
                break;
            case GeoSegment s:
                var mid = new Point((s.Start.Position.X + s.End.Position.X) / 2,
                                    (s.Start.Position.Y + s.End.Position.Y) / 2);
                double segR = 8 + progress * 25;
                dc.DrawEllipse(null, flashPen, mid, segR, segR);
                break;
            case GeoCircle c:
                double circleR = c.Radius + progress * 12;
                dc.DrawEllipse(null, flashPen, c.Center.Position, circleR, circleR);
                break;
            case GeoAngle a:
                double angleR = 6 + progress * 16;
                dc.DrawEllipse(null, flashPen, a.Vertex.Position, angleR, angleR);
                break;
            case GeoVector v:
            case GeoRay r:
            case GeoEqualMark em:
            case GeoParallelMark pm2:
                // 标记类/向量/射线：以中点为圆心闪光
                Point fp1, fp2;
                if (_lastCreatedObject is GeoVector vv) { fp1 = vv.Start.Position; fp2 = vv.End.Position; }
                else if (_lastCreatedObject is GeoRay rr) { fp1 = rr.Start.Position; fp2 = rr.End.Position; }
                else if (_lastCreatedObject is GeoEqualMark ee) { fp1 = ee.Start.Position; fp2 = ee.End.Position; }
                else { fp1 = ((GeoParallelMark)_lastCreatedObject).Start.Position; fp2 = ((GeoParallelMark)_lastCreatedObject).End.Position; }
                var fmid = new Point((fp1.X + fp2.X) / 2, (fp1.Y + fp2.Y) / 2);
                double markR = 8 + progress * 20;
                dc.DrawEllipse(null, flashPen, fmid, markR, markR);
                break;
        }
    }

    /// <summary>
    /// 绘制动画虚线（marching ants效果）
    /// </summary>
    private void DrawAnimatedDashedLine(DrawingContext dc, Point from, Point to, long time, Pen? basePen = null)
    {
        var dir = to - from;
        double len = dir.Length;
        if (len < 1) return;
        dir.Normalize();

        var pen = basePen ?? new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x7A, 0xCC)), 1.5);

        double dashLen = 6;
        double gapLen = 4;
        double totalLen = dashLen + gapLen;
        double offset = (time * 0.06) % totalLen;

        for (double d = -offset; d < len; d += totalLen)
        {
            double s = Math.Max(0, d);
            double e2 = Math.Min(len, d + dashLen);
            if (e2 > s)
                dc.DrawLine(pen, from + dir * s, from + dir * e2);
        }
    }

    /// <summary>
    /// 绘制动画虚线圆（marching ants效果）
    /// </summary>
    private void DrawAnimatedDashedCircle(DrawingContext dc, Point center, double radius, long time, Pen? basePen = null)
    {
        if (radius < 1) return;
        var pen = basePen ?? new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x7A, 0xCC)), 1.5);

        double circumference = 2 * Math.PI * radius;
        double dashLen = 6;
        double gapLen = 4;
        double totalLen = dashLen + gapLen;
        double offset = (time * 0.06) % totalLen;
        int numDashes = (int)(circumference / totalLen) + 2;

        for (int i = 0; i < numDashes; i++)
        {
            double startAngle = (i * totalLen - offset) / circumference * 2 * Math.PI;
            double endAngle = (i * totalLen - offset + dashLen) / circumference * 2 * Math.PI;
            if (endAngle < 0 || startAngle > 2 * Math.PI) continue;
            startAngle = Math.Clamp(startAngle, 0, 2 * Math.PI);
            endAngle = Math.Clamp(endAngle, 0, 2 * Math.PI);
            if (endAngle <= startAngle) continue;

            var p1 = center + new Vector(Math.Cos(startAngle) * radius, Math.Sin(startAngle) * radius);
            var p2 = center + new Vector(Math.Cos(endAngle) * radius, Math.Sin(endAngle) * radius);
            dc.DrawLine(pen, p1, p2);
        }
    }

    /// <summary>
    /// 绘制动画虚线椭圆（marching ants效果）
    /// </summary>
    private void DrawAnimatedDashedEllipse(DrawingContext dc, Point center, double rx, double ry, long time, Pen? basePen = null)
    {
        if (rx < 1 || ry < 1) return;
        var pen = basePen ?? new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x7A, 0xCC)), 1.5);

        // 椭圆周长近似（Ramanujan公式）
        double h = ((rx - ry) * (rx - ry)) / ((rx + ry) * (rx + ry));
        double circumference = Math.PI * (rx + ry) * (1 + 3 * h / (10 + Math.Sqrt(4 - 3 * h)));
        double dashLen = 6;
        double gapLen = 4;
        double totalLen = dashLen + gapLen;
        double offset = (time * 0.06) % totalLen;
        int numDashes = (int)(circumference / totalLen) + 2;

        for (int i = 0; i < numDashes; i++)
        {
            double startAngle = (i * totalLen - offset) / circumference * 2 * Math.PI;
            double endAngle = (i * totalLen - offset + dashLen) / circumference * 2 * Math.PI;
            if (endAngle < 0 || startAngle > 2 * Math.PI) continue;
            startAngle = Math.Clamp(startAngle, 0, 2 * Math.PI);
            endAngle = Math.Clamp(endAngle, 0, 2 * Math.PI);
            if (endAngle <= startAngle) continue;

            int steps = 4;
            Point? prev = null;
            for (int k = 0; k <= steps; k++)
            {
                double a = startAngle + (endAngle - startAngle) * k / steps;
                var p = center + new Vector(Math.Cos(a) * rx, Math.Sin(a) * ry);
                if (prev != null) dc.DrawLine(pen, prev.Value, p);
                prev = p;
            }
        }
    }

    /// <summary>
    /// 绘制吸附类型标记与提示文字（仅编辑器叠加层，不影响导出图形）。
    /// </summary>
    private void DrawSnapGlyph(DrawingContext dc, GeoSnapResult snap, Point pos)
    {
        var brush = new SolidColorBrush(Color.FromArgb(0xE0, 0xB1, 0x80, 0xD7));
        var pen = new Pen(brush, 1.5);

        switch (snap.Kind)
        {
            case GeoSnapKind.Intersection:
                // 交点：叉形
                dc.DrawLine(pen, new Point(pos.X - 5, pos.Y - 5), new Point(pos.X + 5, pos.Y + 5));
                dc.DrawLine(pen, new Point(pos.X - 5, pos.Y + 5), new Point(pos.X + 5, pos.Y - 5));
                break;
            case GeoSnapKind.Midpoint:
                // 中点：菱形
                dc.DrawGeometry(brush, null, CreateDiamond(pos, 4));
                break;
            case GeoSnapKind.OnCircle:
            case GeoSnapKind.OnEllipse:
                // 曲线上的点：小圆环
                dc.DrawEllipse(null, pen, pos, 4, 4);
                break;
            case GeoSnapKind.OnSegment:
            case GeoSnapKind.OnRay:
            case GeoSnapKind.OnVector:
                // 线性对象上的点：小方块
                dc.DrawRectangle(brush, null, new Rect(pos.X - 3, pos.Y - 3, 6, 6));
                break;
            case GeoSnapKind.Point:
                dc.DrawEllipse(brush, null, pos, 2.5, 2.5);
                break;
        }

        if (string.IsNullOrEmpty(snap.Hint)) return;

        var text = new FormattedText(
            snap.Hint,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            12,
            brush,
            _pixelsPerDip);

        dc.DrawText(text, new Point(pos.X + 12, pos.Y - 26));
    }

    private static Geometry CreateDiamond(Point center, double radius)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new System.Windows.Point(center.X, center.Y - radius), true, true);
            ctx.LineTo(new System.Windows.Point(center.X + radius, center.Y), true, false);
            ctx.LineTo(new System.Windows.Point(center.X, center.Y + radius), true, false);
            ctx.LineTo(new System.Windows.Point(center.X - radius, center.Y), true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private void RenderPreview(DrawingContext dc)
    {
        var previewPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x7A, 0xCC)), 1.5);
        var previewBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x7A, 0xCC));

        switch (CurrentTool)
        {
            case GeoTool.Point:
                // 脉冲预览点 + 十字准星
                double pulseR = 3 + Math.Sin(_animTime * 0.008) * 1;
                dc.DrawEllipse(previewBrush, previewPen, _previewPoint, pulseR, pulseR);
                // 十字准星
                dc.DrawLine(previewPen, new Point(_previewPoint.X - 10, _previewPoint.Y), new Point(_previewPoint.X + 10, _previewPoint.Y));
                dc.DrawLine(previewPen, new Point(_previewPoint.X, _previewPoint.Y - 10), new Point(_previewPoint.X, _previewPoint.Y + 10));
                break;
            case GeoTool.Segment:
                if (_segmentStart.HasValue)
                {
                    // marching ants 虚线预览
                    DrawAnimatedDashedLine(dc, _segmentStart.Value, _previewPoint, _animTime, previewPen);
                    // 起点标记
                    dc.DrawEllipse(previewBrush, previewPen, _segmentStart.Value, 4, 4);
                }
                break;
            case GeoTool.Circle:
                if (_toolClickPoints.Count == 1)
                {
                    double r = (_previewPoint - _toolClickPoints[0]).Length;
                    // marching ants 虚线圆预览
                    DrawAnimatedDashedCircle(dc, _toolClickPoints[0], r, _animTime, previewPen);
                    // 圆心标记
                    dc.DrawEllipse(previewBrush, previewPen, _toolClickPoints[0], 3, 3);
                }
                break;
            case GeoTool.Ellipse:
                if (_toolClickPoints.Count == 1)
                {
                    // 预览X方向半轴
                    DrawAnimatedDashedLine(dc, _toolClickPoints[0], _previewPoint, _animTime, previewPen);
                    dc.DrawEllipse(previewBrush, previewPen, _toolClickPoints[0], 3, 3);
                }
                else if (_toolClickPoints.Count == 2)
                {
                    // 预览椭圆轮廓
                    double rx = (_toolClickPoints[1] - _toolClickPoints[0]).Length;
                    double ry = (_previewPoint - _toolClickPoints[0]).Length;
                    // marching ants 虚线椭圆预览
                    DrawAnimatedDashedEllipse(dc, _toolClickPoints[0], rx, ry, _animTime, previewPen);
                    dc.DrawEllipse(previewBrush, previewPen, _toolClickPoints[0], 3, 3);
                    dc.DrawEllipse(previewBrush, previewPen, _toolClickPoints[1], 3, 3);
                }
                break;
            case GeoTool.Perpendicular:
            case GeoTool.Parallel:
                // 显示已选基准线段高亮和已点击的点
                if (_toolBaseSegment != null)
                {
                    var hlPen = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x00, 0x9A, 0xCC)), 3);
                    dc.DrawLine(hlPen, _toolBaseSegment.Start.Position, _toolBaseSegment.End.Position);
                }
                foreach (var p in _toolClickPoints)
                {
                    double pr = 4 + Math.Sin(_animTime * 0.008) * 1;
                    dc.DrawEllipse(previewBrush, previewPen, p, pr, pr);
                }
                break;
            case GeoTool.Angle:
            case GeoTool.AngleMark:
            case GeoTool.PerpMark:
            case GeoTool.EqualMark:
            case GeoTool.ParallelMark:
                // 显示已点击的点 + 连线预览
                foreach (var p in _toolClickPoints)
                {
                    double pr = 4 + Math.Sin(_animTime * 0.008) * 1;
                    dc.DrawEllipse(previewBrush, previewPen, p, pr, pr);
                }
                // 如果有至少两个点，画连线
                if (_toolClickPoints.Count >= 2)
                {
                    DrawAnimatedDashedLine(dc, _toolClickPoints[^2], _previewPoint, _animTime, previewPen);
                }
                break;
        }
    }

    /// <summary>
    /// 查找鼠标悬停的对象
    /// </summary>
    private GeoObject? FindHoverObject(Point pos)
    {
        // 优先查找点
        var point = FindPointAt(pos, 10);
        if (point != null) return point;
        // 查找角度标注
        var angle = Objects.OfType<GeoAngle>().FirstOrDefault(a => a.HitTest(pos, 5));
        if (angle != null) return angle;
        // 查找线段
        var seg = Segments.FirstOrDefault(s => s.HitTest(pos, 5));
        if (seg != null) return seg;
        // 查找圆
        var circle = Objects.OfType<GeoCircle>().FirstOrDefault(c => c.HitTest(pos, 5));
        if (circle != null) return circle;
        // 查找向量/射线
        var vec = Objects.OfType<GeoVector>().FirstOrDefault(v => v.HitTest(pos, 5));
        if (vec != null) return vec;
        var ray = Objects.OfType<GeoRay>().FirstOrDefault(r => r.HitTest(pos, 5));
        if (ray != null) return ray;
        // 查找标记类（相等标记/平行符号）
        var eq = Objects.OfType<GeoEqualMark>().FirstOrDefault(m => m.HitTest(pos, 8));
        if (eq != null) return eq;
        var par = Objects.OfType<GeoParallelMark>().FirstOrDefault(m => m.HitTest(pos, 8));
        return par;
    }

    /// <summary>
    /// 渲染悬停高亮
    /// </summary>
    private void RenderHoverHighlight(DrawingContext dc)
    {
        var hlBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x9A, 0xCC));
        var hlPen = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0x00, 0x9A, 0xCC)), 1.5);

        switch (_hoverObject)
        {
            case GeoPoint p:
                double r = 8 + Math.Sin(_animTime * 0.008) * 1.5;
                dc.DrawEllipse(hlBrush, hlPen, p.Position, r, r);
                break;
            case GeoSegment s:
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x00, 0x9A, 0xCC)), 4),
                    s.Start.Position, s.End.Position);
                break;
            case GeoCircle c:
                dc.DrawEllipse(null, hlPen, c.Center.Position, c.Radius + 2, c.Radius + 2);
                break;
            case GeoAngle a:
                // 高亮顶点
                dc.DrawEllipse(hlBrush, hlPen, a.Vertex.Position, 6, 6);
                break;
        }
    }

    /// <summary>
    /// 渲染当前工具的操作提示
    /// </summary>
    private void RenderToolHint(DrawingContext dc)
    {
        string? hint = CurrentTool switch
        {
            GeoTool.Move => _hoverObject != null ? "双击编辑" : "Shift+拖动可移动点/线段/圆",
            GeoTool.Select => _selectedObjects.Count > 0
                ? $"已选中 {_selectedObjects.Count} 个对象 | Del删除 | Esc取消 | Shift+点击多选"
                : "点击选择 | 拖拽框选 | Shift+点击多选 | 右键/Del删除",
            GeoTool.Point => "点击空白处落点",
            GeoTool.Segment => _segmentStart.HasValue ? "点击终点位置" : "点击起点（可靠近已有点）",
            GeoTool.Perpendicular => _toolBaseSegment == null ? "点击基准线段" : $"点击两个点 ({_toolClickPoints.Count}/2)",
            GeoTool.Parallel => _toolBaseSegment == null ? "点击基准线段" : $"点击两个点 ({_toolClickPoints.Count}/2)",
            GeoTool.Circle => _toolClickPoints.Count == 0 ? "点击圆心" : "点击圆上一点",
            GeoTool.Ellipse => _toolClickPoints.Count switch
            {
                0 => "点击椭圆中心",
                1 => "点击X方向半轴端点（确定水平半径）",
                _ => "点击Y方向半轴端点（确定垂直半径）",
            },
            GeoTool.Angle => $"点击角的三个点 ({_toolClickPoints.Count}/3)",
            GeoTool.AngleMark => $"点击角的三个点 ({_toolClickPoints.Count}/3)",
            GeoTool.PerpMark => $"点击三个点 ({_toolClickPoints.Count}/3)",
            _ => null,
        };

        if (string.IsNullOrEmpty(hint)) return;

        var ft = new FormattedText(hint, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12, new SolidColorBrush(Color.FromArgb(0xB0, 0xAA, 0xAA, 0xAA)), 1.0);

        double x = 10;
        double y = RenderSize.Height - ft.Height - 10;
        // 背景框
        var bgRect = new Rect(x - 6, y - 3, ft.Width + 12, ft.Height + 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x80, 0x2D, 0x2D, 0x30)), null, bgRect, 3, 3);
        dc.DrawText(ft, new Point(x, y));
    }

    // 签名必须用 WPF 的 Size（框架要求），因此这里全限定；
    // 它同时是"布局系统 → 画布"的边界，正好在此处完成一次转换。
    protected override System.Windows.Size ArrangeOverride(System.Windows.Size finalSize)
    {
        RenderSize = new Size(finalSize.Width, finalSize.Height);
        Redraw();
        return finalSize;
    }

    // ===== 鼠标事件 =====

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        var pos = e.GetPosition(this).ToCore();
        _lastMousePos = pos;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

        // 右键：选中对象时弹出删除菜单
        if (e.ChangedButton == MouseButton.Right)
        {
            HandleRightClick(pos);
            e.Handled = true;
            return;
        }

        // 双击编辑点标/角度标注
        if (e.ClickCount >= 2 && e.ChangedButton == MouseButton.Left)
        {
            HandleDoubleClick(pos);
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            switch (CurrentTool)
            {
                case GeoTool.Move:
                    HandleMoveDown(pos, shift);
                    break;
                case GeoTool.Select:
                    HandleSelectDown(pos, shift);
                    break;
                case GeoTool.Point:
                    HandlePointTool(pos);
                    break;
                case GeoTool.Segment:
                    HandleSegmentDown(pos);
                    break;
                case GeoTool.Perpendicular:
                    HandlePerpendicularTool(pos);
                    break;
                case GeoTool.Parallel:
                    HandleParallelTool(pos);
                    break;
                case GeoTool.Circle:
                    HandleCircleTool(pos);
                    break;
                case GeoTool.Ellipse:
                    HandleEllipseTool(pos);
                    break;
                case GeoTool.Angle:
                    HandleAngleTool(pos, true);
                    break;
                case GeoTool.AngleMark:
                    HandleAngleTool(pos, false);
                    break;
                case GeoTool.PerpMark:
                    HandlePerpMarkTool(pos);
                    break;
                case GeoTool.Vector:
                    HandleVectorTool(pos);
                    break;
                case GeoTool.Ray:
                    HandleRayTool(pos);
                    break;
                case GeoTool.EqualMark:
                    HandleEqualMarkTool(pos);
                    break;
                case GeoTool.ParallelMark:
                    HandleParallelMarkTool(pos);
                    break;
            }
        }

        Redraw();
    }

    // ===== Select工具 =====

    private void HandleSelectDown(Point pos, bool shift)
    {
        // 点击命中对象
        var hit = FindHoverObject(pos);
        if (hit != null)
        {
            if (shift)
            {
                // Shift+点击：切换选中
                if (_selectedObjects.Contains(hit))
                    _selectedObjects.Remove(hit);
                else
                    _selectedObjects.Add(hit);
            }
            else
            {
                // 普通点击：若未选中则只选这个
                if (!_selectedObjects.Contains(hit))
                {
                    _selectedObjects.Clear();
                    _selectedObjects.Add(hit);
                }
            }
        }
        else
        {
            // 点击空白：开始框选
            if (!shift)
                _selectedObjects.Clear();
            _isBoxSelecting = true;
            _boxSelectStart = pos;
            _boxSelectEnd = pos;
        }
    }

    private void HandleRightClick(Point pos)
    {
        var hit = FindHoverObject(pos);
        if (hit != null && !_selectedObjects.Contains(hit))
        {
            _selectedObjects.Clear();
            _selectedObjects.Add(hit);
            Redraw();
        }

        if (_selectedObjects.Count > 0)
        {
            var menu = new ContextMenu
            {
                Background = (Brush)Application.Current.FindResource("SurfaceBrush"),
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            };
            var delItem = new MenuItem { Header = $"删除选中 ({_selectedObjects.Count})", FontWeight = FontWeights.Medium };
            delItem.Click += (s, e2) => DeleteSelected();
            menu.Items.Add(delItem);
            menu.IsOpen = true;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(this).ToCore();
        _lastMousePos = pos;
        _previewPoint = pos;
        _showPreview = CurrentTool != GeoTool.Move && CurrentTool != GeoTool.Select;

        // 框选更新
        if (_isBoxSelecting)
        {
            _boxSelectEnd = pos;
            Redraw();
            return;
        }

        // 吸附
        if (SnapEnabled && CurrentTool != GeoTool.Move && CurrentTool != GeoTool.Select)
        {
            _snapResult = ResolveSnap(pos);
            if (_snapResult != null)
            {
                _previewPoint = _snapResult.Position;
            }
        }
        else
        {
            _snapResult = null;
        }

        // 拖动
        if (_dragObject != null || _dragPoint != null)
        {
            HandleDrag(pos);
        }

        // 悬停检测（Move/Select工具下）
        if ((CurrentTool == GeoTool.Move || CurrentTool == GeoTool.Select)
            && _dragObject == null && _dragPoint == null)
        {
            _hoverObject = FindHoverObject(pos);
        }
        else
        {
            _hoverObject = null;
        }

        Redraw();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            if (_isBoxSelecting)
            {
                _isBoxSelecting = false;
                // 完成框选：选中矩形内所有对象
                var rect = new Rect(new System.Windows.Point(_boxSelectStart.X, _boxSelectStart.Y), new System.Windows.Point(_boxSelectEnd.X, _boxSelectEnd.Y));
                if (rect.Width > 3 || rect.Height > 3)
                {
                    foreach (var obj in Objects)
                    {
                        if (IsObjectInRect(obj, rect))
                            _selectedObjects.Add(obj);
                    }
                }
            }
            if (_isDrawingSegment)
            {
                HandleSegmentUp(e.GetPosition(this).ToCore());
            }
            _dragObject = null;
            _dragPoint = null;
            _isShiftDragging = false;

            // Move/Select 工具不显示创建预览，吸附提示也不应残留
            if (CurrentTool == GeoTool.Move || CurrentTool == GeoTool.Select)
                _snapResult = null;
        }
        Redraw();
    }

    /// <summary>
    /// 判断对象是否在矩形内（用于框选）
    /// </summary>
    private bool IsObjectInRect(GeoObject obj, Rect rect)
    {
        return obj switch
        {
            GeoPoint p => rect.Contains(p.Position),
            GeoSegment s => rect.Contains(s.Start.Position) && rect.Contains(s.End.Position),
            GeoCircle c => rect.Contains(c.Center.Position),
            GeoAngle a => rect.Contains(a.Vertex.Position),
            GeoPerpMark pm => rect.Contains(pm.Vertex.Position),
            GeoVector v => rect.Contains(v.Start.Position) && rect.Contains(v.End.Position),
            GeoRay r => rect.Contains(r.Start.Position),
            GeoEqualMark em => rect.Contains(em.Start.Position) && rect.Contains(em.End.Position),
            GeoParallelMark pm2 => rect.Contains(pm2.Start.Position) && rect.Contains(pm2.End.Position),
            _ => false,
        };
    }

    // ===== Move工具 =====

    private void HandleMoveDown(Point pos, bool shift)
    {
        _isShiftDragging = shift;

        if (!shift)
        {
            // 普通模式：只能拖动文字属性和符号位置
            // 查找角标/角度标注
            var angle = Objects.OfType<GeoAngle>().FirstOrDefault(a => a.HitTest(pos, 5));
            if (angle != null)
            {
                _dragObject = angle;
                _dragStart = pos;
                return;
            }

            // 查找点标（点本身不能拖动，但标签位置可以微调）
            var point = FindPointAt(pos, 8);
            if (point != null)
            {
                _dragObject = point;
                _dragStart = pos;
                return;
            }
        }
        else
        {
            // Shift模式：拖动点、线段、圆
            // 先找点
            var point = FindPointAt(pos, 10);
            if (point != null)
            {
                _dragPoint = point;
                _dragStart = pos;
                return;
            }

            // 找线段
            var seg = Segments.FirstOrDefault(s => s.HitTest(pos, 5));
            if (seg != null)
            {
                _dragObject = seg;
                _dragStart = pos;
                return;
            }

            // 找圆
            var circle = Objects.OfType<GeoCircle>().FirstOrDefault(c => c.HitTest(pos, 5));
            if (circle != null)
            {
                // 判断是拖动圆心还是圆弧
                double distToCenter = (pos - circle.Center.Position).Length;
                if (distToCenter < 15)
                {
                    _dragPoint = circle.Center;
                }
                else
                {
                    _dragPoint = circle.RadiusPoint;
                }
                _dragStart = pos;
                return;
            }

            // 找椭圆
            var ellipse = Objects.OfType<GeoEllipse>().FirstOrDefault(e => e.HitTest(pos, 5));
            if (ellipse != null)
            {
                _dragObject = ellipse;
                _dragStart = pos;
                return;
            }
        }
    }

    private void HandleDrag(Point pos)
    {
        var delta = pos - _dragStart;

        if (_dragPoint != null)
        {
            MovePoint(_dragPoint, pos);

            // 如果是平行线/垂线端点且开启了固定，保持约束
            if (ParallelPerpFixed)
            {
                MaintainConstraints(_dragPoint);
            }

            // 端点移动后，挂在该线段/圆/椭圆上的附着点跟着走
            GeoAttachment2D.RefreshAttachedPoints(Objects);
        }
        else if (_dragObject is GeoSegment seg)
        {
            // 平移线段
            if (!ParallelPerpFixed || (!seg.IsPerpendicular && !seg.IsParallel))
            {
                seg.Start.Position += delta;
                seg.End.Position += delta;
            }
            GeoAttachment2D.RefreshAttachedPoints(Objects);
        }
        else if (_dragObject is GeoAngle angle)
        {
            // 拖动角标/角度的文本位置
            angle.LabelOffset = new Point(angle.LabelOffset.X + delta.X, angle.LabelOffset.Y + delta.Y);
        }
        else if (_dragObject is GeoPoint point)
        {
            // 拖动点（Move 工具非 Shift 模式）：旧实现就是移动点本身
            MovePoint(point, pos);
            GeoAttachment2D.RefreshAttachedPoints(Objects);
        }
        else if (_dragObject is GeoCircle circle)
        {
            // 拖动整个圆
            circle.Center.Position += delta;
            circle.RadiusPoint.Position += delta;
            GeoAttachment2D.RefreshAttachedPoints(Objects);
        }
        else if (_dragObject is GeoEllipse ellipse)
        {
            // 拖动整个椭圆
            ellipse.Center.Position += delta;
            ellipse.RadiusXPoint.Position += delta;
            ellipse.RadiusYPoint.Position += delta;
            GeoAttachment2D.RefreshAttachedPoints(Objects);
        }

        _dragStart = pos;
    }

    /// <summary>
    /// 把一个点移到光标处，并按吸附规则维护附着关系。
    ///
    /// <para>已附着在线/圆上的点：沿原对象滑动（保持附着），这是几何软件里
    /// "动点"的直觉行为；自由点：开启吸附时贴到附近的对象上，否则自由移动。</para>
    /// </summary>
    private void MovePoint(GeoPoint point, Point cursor)
    {
        if (point.IsInterpolated && point.AttachedObjectId != null)
        {
            var target = GeoAttachment2D.FindTarget(Objects, point.AttachedObjectId);
            if (target != null
                && target is not GeoPoint
                && GeoAttachment2D.TryGetProximity(target, cursor, out var attached, out var parameter, out _))
            {
                point.Position = attached;
                point.AttachedParameter = parameter;
                _snapResult = new GeoSnapResult
                {
                    Kind = GeoSnapEngine2D.KindOf(target),
                    Position = attached,
                    Target = target,
                    Parameter = parameter,
                    Hint = GeoSnapEngine2D.HintOf(GeoSnapEngine2D.KindOf(target)),
                };
                return;
            }

            // 附着目标已被删除：退化为自由点
            point.IsInterpolated = false;
            point.AttachedObjectId = null;
        }

        if (SnapEnabled)
        {
            var snap = _snapEngine.Snap(
                Objects, cursor, ModelUnitsPerPixel, exclude: point, attachmentsOnly: true);

            if (snap != null && snap.Target != null && GeoAttachment2D.IsAttachable(snap.Kind))
            {
                point.Position = snap.Position;
                point.IsInterpolated = true;
                point.AttachedObjectId = snap.Target.Id;
                point.AttachedParameter = snap.Parameter;
                _snapResult = snap;
                return;
            }
        }

        point.Position = cursor;
        point.IsInterpolated = false;
        point.AttachedObjectId = null;
        _snapResult = null;
    }

    private void MaintainConstraints(GeoPoint draggedPoint)
    {
        // 如果点是垂线或平行线的端点，保持约束
        foreach (var seg in Segments)
        {
            if (seg.IsParallel && seg.BaseSegmentId != null)
            {
                var baseSeg = Segments.FirstOrDefault(s => s.Id == seg.BaseSegmentId);
                if (baseSeg != null && (seg.Start == draggedPoint || seg.End == draggedPoint))
                {
                    // 保持平行：调整另一个端点使线段方向与基准线段相同
                    var baseDir = baseSeg.Direction;
                    baseDir.Normalize();
                    if (seg.Start == draggedPoint)
                    {
                        double len = seg.Length;
                        seg.End.Position = draggedPoint.Position + baseDir * len;
                    }
                    else
                    {
                        double len = seg.Length;
                        seg.Start.Position = draggedPoint.Position - baseDir * len;
                    }
                }
            }
            if (seg.IsPerpendicular && seg.BaseSegmentId != null)
            {
                var baseSeg = Segments.FirstOrDefault(s => s.Id == seg.BaseSegmentId);
                if (baseSeg != null && (seg.Start == draggedPoint || seg.End == draggedPoint))
                {
                    // 保持垂直
                    var baseDir = baseSeg.Direction;
                    var perpDir = new Vector(-baseDir.Y, baseDir.X);
                    perpDir.Normalize();
                    if (seg.Start == draggedPoint)
                    {
                        double len = seg.Length;
                        seg.End.Position = draggedPoint.Position + perpDir * len;
                    }
                    else
                    {
                        double len = seg.Length;
                        seg.Start.Position = draggedPoint.Position - perpDir * len;
                    }
                }
            }
        }
    }

    // ===== Point工具 =====

    private void HandlePointTool(Point pos)
    {
        var snap = ResolveSnap(pos);

        // 命中已有点时直接复用：旧实现会在同一点再建一个点，
        // 之后连线时很容易连到"另一个看不见的副本"上
        if (snap?.ExistingPoint != null)
        {
            _snapResult = snap;
            return;
        }

        string? label = "";
        if (AutoLabel)
        {
            label = GetNextAutoLabel();
        }
        else
        {
            label = PromptForLabel("输入点标");
            if (label == null) return; // 取消
        }

        CreatePoint(snap?.Position ?? pos, label, snap);
    }

    // ===== Segment工具 =====

    private void HandleSegmentDown(Point pos)
    {
        // 记住按下时的完整吸附结果（含线段/圆上的投影与附着参数）。
        // 旧实现只在按下时算一次位置，松开时又重新判断，导致起点的吸附关系被丢掉。
        var snap = ResolveSnap(pos);
        _segmentStartSnap = snap;
        _segmentStartPoint = snap?.ExistingPoint;
        _segmentStart = snap?.Position ?? pos;
        _isDrawingSegment = true;
        _snapResult = snap;
    }

    private void HandleSegmentUp(Point pos)
    {
        if (!_isDrawingSegment || !_segmentStart.HasValue)
        {
            _isDrawingSegment = false;
            return;
        }

        _isDrawingSegment = false;
        Point startPos = _segmentStart.Value;
        GeoSnapResult? startSnap = _segmentStartSnap;
        GeoPoint? startPoint = _segmentStartPoint;
        _segmentStart = null;
        _segmentStartSnap = null;
        _segmentStartPoint = null;

        var endSnap = ResolveSnap(pos);
        Point endPos = endSnap?.Position ?? pos;
        GeoPoint? endPoint = endSnap?.ExistingPoint;

        // 起点与终点是同一个已有点：不能生成零长度线段
        if (startPoint != null && ReferenceEquals(startPoint, endPoint)) return;
        if (startPoint == null && endPoint == null && (endPos - startPos).Length < 1e-6) return;

        if (startPoint == null && endPoint == null)
        {
            // 两端都要新建：先把两个点标都问完，避免取消时留下孤立点
            var label1 = PromptForLabel("输入起始点标");
            if (label1 == null) return;
            var label2 = PromptForLabel("输入终止点标");
            if (label2 == null) return;

            startPoint = CreatePoint(startPos, label1, startSnap);
            endPoint = CreatePoint(endPos, label2, endSnap);
        }
        else if (startPoint == null)
        {
            var label = PromptForLabel("输入起始点标");
            if (label == null) return;
            startPoint = CreatePoint(startPos, label, startSnap);
        }
        else if (endPoint == null)
        {
            var label = PromptForLabel("输入终止点标");
            if (label == null) return;
            endPoint = CreatePoint(endPos, label, endSnap);
        }

        if (startPoint == null || endPoint == null) return;
        if (ReferenceEquals(startPoint, endPoint)) return;
        if ((startPoint.Position - endPoint.Position).Length < 1e-6) return;

        var segment = new GeoSegment(startPoint, endPoint) { Style = DefaultSegmentStyle };
        AddObject(segment);
    }

    // ===== Perpendicular工具 =====

    private void HandlePerpendicularTool(Point pos)
    {
        // 第一步：点击基准线段
        if (_toolBaseSegment == null)
        {
            var seg = FindSegmentAt(pos, 8);
            if (seg != null)
            {
                _toolBaseSegment = seg;
                _toolClickPoints.Clear();
            }
            return;
        }

        // 第二步和第三步：收集两个点
        var snapPoint = FindPointAt(pos, 10);
        Point actualPos = snapPoint?.Position ?? pos;
        _toolClickPoints.Add(actualPos);
        if (snapPoint != null)
        {
            // 记录已有点
        }

        if (_toolClickPoints.Count >= 2)
        {
            // 创建垂线段
            CreatePerpendicularSegment();
            _toolBaseSegment = null;
            _toolClickPoints.Clear();
        }
    }

    private void CreatePerpendicularSegment()
    {
        var baseSeg = _toolBaseSegment!;
        var baseDir = baseSeg.Direction;
        var perpDir = new Vector(-baseDir.Y, baseDir.X);
        perpDir.Normalize();

        Point p1 = _toolClickPoints[0];
        Point p2 = _toolClickPoints[1];

        // 判断点是否在基准线段端点上
        bool p1OnBase = baseSeg.Start.Position == p1 || baseSeg.End.Position == p1;
        bool p2OnBase = baseSeg.Start.Position == p2 || baseSeg.End.Position == p2;

        // 将点投影到基准线段的垂线上
        Point foot1 = ProjectPointToLine(p1, baseSeg.Start.Position, perpDir);
        Point foot2 = ProjectPointToLine(p2, baseSeg.Start.Position, perpDir);

        // 确定垂足位置（在基准线上）
        Point footOnBase1 = ProjectPointToLine(p1, baseSeg.Start.Position, baseDir);
        Point footOnBase2 = ProjectPointToLine(p2, baseSeg.Start.Position, baseDir);

        // 智能判断：如果一个点在基准线段端点上
        GeoPoint? segStart = null, segEnd = null;
        Point startActual, endActual;

        if (p1OnBase && !p2OnBase)
        {
            // p1在基准线上，从p1向p2方向做垂线
            startActual = p1;
            // 计算p2在垂线方向上的投影
            var d = p2 - p1;
            double projection = d.DotProduct(perpDir);
            endActual = p1 + perpDir * projection;
        }
        else if (p2OnBase && !p1OnBase)
        {
            startActual = p2;
            var d = p1 - p2;
            double projection = d.DotProduct(perpDir);
            endActual = p2 + perpDir * projection;
        }
        else if (!p1OnBase && !p2OnBase)
        {
            // 两个点都不在基准线上，自动找最近的两个垂足
            // 找p1在基准线上的垂足
            Point foot1OnBase = ClosestPointOnSegment(p1, baseSeg.Start.Position, baseSeg.End.Position);
            startActual = foot1OnBase;
            // p2向垂线方向延伸
            var d = p2 - foot1OnBase;
            double projection = d.DotProduct(perpDir);
            // 如果projection接近0，用p2到基准线的垂足
            if (Math.Abs(projection) < 5)
            {
                endActual = ClosestPointOnSegment(p2, baseSeg.Start.Position, baseSeg.End.Position);
                // 用p2的实际位置
                endActual = p2;
                // 重新计算startActual为p2在基准线上的垂足
                startActual = ClosestPointOnSegment(p2, baseSeg.Start.Position, baseSeg.End.Position);
            }
            else
            {
                endActual = foot1OnBase + perpDir * projection;
            }
        }
        else
        {
            // 两个点都在基准线上
            startActual = p1;
            endActual = p2;
        }

        // 创建点和线段
        segStart = FindOrCreatePoint(startActual, "起始");
        segEnd = FindOrCreatePoint(endActual, "终止");

        var perpSeg = new GeoSegment(segStart, segEnd)
        {
            IsPerpendicular = true,
            BaseSegmentId = baseSeg.Id,
        };
        AddObject(perpSeg);
    }

    // ===== Parallel工具 =====

    private void HandleParallelTool(Point pos)
    {
        if (_toolBaseSegment == null)
        {
            var seg = FindSegmentAt(pos, 8);
            if (seg != null)
            {
                _toolBaseSegment = seg;
                _toolClickPoints.Clear();
            }
            return;
        }

        var snapPoint = FindPointAt(pos, 10);
        Point actualPos = snapPoint?.Position ?? pos;
        _toolClickPoints.Add(actualPos);

        if (_toolClickPoints.Count >= 2)
        {
            CreateParallelSegment();
            _toolBaseSegment = null;
            _toolClickPoints.Clear();
        }
    }

    private void CreateParallelSegment()
    {
        var baseSeg = _toolBaseSegment!;
        var baseDir = baseSeg.Direction;
        baseDir.Normalize();

        Point p1 = _toolClickPoints[0];
        Point p2 = _toolClickPoints[1];

        // 平行线：两个点确定一条与基准线段平行的线
        // 将p2投影到通过p1且与baseDir平行的线上
        var d = p2 - p1;
        double projection = d.DotProduct(baseDir);
        Point adjustedP2 = p1 + baseDir * projection;

        var segStart = FindOrCreatePoint(p1, "起始");
        var segEnd = FindOrCreatePoint(adjustedP2, "终止");

        var parSeg = new GeoSegment(segStart, segEnd)
        {
            IsParallel = true,
            BaseSegmentId = baseSeg.Id,
        };
        AddObject(parSeg);
    }

    // ===== Circle工具 =====

    private void HandleCircleTool(Point pos)
    {
        var snap = ResolveSnap(pos, 10);

        if (_toolClickPoints.Count == 0)
        {
            // 点击圆心（可吸附到已有点 / 线段 / 圆上）
            var center = snap?.ExistingPoint;
            if (center == null)
            {
                string? label = PromptForLabel("输入圆心点标");
                if (label == null) return;
                center = CreatePoint(snap?.Position ?? pos, label, snap);
            }

            center.IsCircleCenter = true;
            _toolClickPoints.Add(center.Position);
            _tempCircleCenter = center;
        }
        else if (_toolClickPoints.Count == 1)
        {
            var center = _tempCircleCenter!;
            var radiusPos = snap?.Position ?? pos;

            // 半径为 0 的圆无法渲染，也不该留下孤立的圆上点
            if ((radiusPos - center.Position).Length < 1e-6) return;

            var radiusPoint = snap?.ExistingPoint;
            if (radiusPoint != null && ReferenceEquals(radiusPoint, center)) return;

            if (radiusPoint == null)
            {
                string? label = PromptForLabel("输入圆上点的点标");
                if (label == null)
                {
                    _toolClickPoints.Clear();
                    _tempCircleCenter = null;
                    return;
                }
                radiusPoint = CreatePoint(radiusPos, label, snap);
            }

            AddObject(new GeoCircle(center, radiusPoint));

            _toolClickPoints.Clear();
            _tempCircleCenter = null;
        }
    }

    private GeoPoint? _tempCircleCenter;

    /// <summary>
    /// 椭圆工具：3次点击
    /// 1. 圆心
    /// 2. X方向半轴点（确定 rx）
    /// 3. Y方向半轴点（确定 ry）
    /// </summary>
    private void HandleEllipseTool(Point pos)
    {
        var snap = ResolveSnap(pos, 10);

        if (_toolClickPoints.Count == 0)
        {
            // 点击圆心（可吸附）
            var center = snap?.ExistingPoint;
            if (center == null)
            {
                string? label = PromptForLabel("输入椭圆中心点标");
                if (label == null) return;
                center = CreatePoint(snap?.Position ?? pos, label, snap);
            }

            center.IsCircleCenter = true;
            _toolClickPoints.Add(center.Position);
            _tempEllipseCenter = center;
        }
        else if (_toolClickPoints.Count == 1)
        {
            var center = _tempEllipseCenter!;
            var rxPos = snap?.Position ?? pos;

            if ((rxPos - center.Position).Length < 1e-6) return;

            var rxPoint = snap?.ExistingPoint;
            if (rxPoint != null && ReferenceEquals(rxPoint, center)) return;

            if (rxPoint == null)
            {
                string? label = PromptForLabel("输入X方向半轴端点标");
                if (label == null)
                {
                    _toolClickPoints.Clear();
                    _tempEllipseCenter = null;
                    return;
                }
                rxPoint = CreatePoint(rxPos, label, snap);
            }

            _toolClickPoints.Add(rxPoint.Position);
            _tempEllipseRxPoint = rxPoint;
        }
        else if (_toolClickPoints.Count == 2)
        {
            var center = _tempEllipseCenter!;
            var rxPoint = _tempEllipseRxPoint!;
            var ryPos = snap?.Position ?? pos;
            var ryPoint = snap?.ExistingPoint;

            if (ryPoint != null)
            {
                if (ReferenceEquals(ryPoint, center) || ReferenceEquals(ryPoint, rxPoint)) return;
                ryPos = ryPoint.Position;
            }

            // Y 方向半轴长度为 0 时椭圆退化成线段，不允许
            if (Math.Abs(ryPos.Y - center.Position.Y) < 1e-6) return;

            if (ryPoint == null)
            {
                string? label = PromptForLabel("输入Y方向半轴端点标");
                if (label == null)
                {
                    _toolClickPoints.Clear();
                    _tempEllipseCenter = null;
                    _tempEllipseRxPoint = null;
                    return;
                }
                ryPoint = CreatePoint(ryPos, label, snap);
            }

            AddObject(new GeoEllipse(center, rxPoint, ryPoint));

            _toolClickPoints.Clear();
            _tempEllipseCenter = null;
            _tempEllipseRxPoint = null;
        }
    }

    private GeoPoint? _tempEllipseCenter;
    private GeoPoint? _tempEllipseRxPoint;

    // ===== Angle / AngleMark工具 =====

    private void HandleAngleTool(Point pos, bool isAngleValue)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null)
        {
            // 没有点，不能标注角度
            return;
        }
        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 3)
        {
            // 三个点：第一个点、顶点、第二个点
            var p1 = _tempAnglePoints[0];
            var vertex = _tempAnglePoints[1];
            var p2 = _tempAnglePoints[2];

            string? text = "";
            if (isAngleValue)
            {
                text = PromptForLabel("输入角度值（如89°）");
                if (text == null)
                {
                    _toolClickPoints.Clear();
                    _tempAnglePoints = null;
                    return;
                }
            }
            else
            {
                text = PromptForLabel("输入角标（如∠1）");
                if (text == null)
                {
                    _toolClickPoints.Clear();
                    _tempAnglePoints = null;
                    return;
                }
            }

            var angle = new GeoAngle(vertex, p1, p2, text, isAngleValue);
            AddObject(angle);

            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    private List<GeoPoint>? _tempAnglePoints;

    // ===== PerpMark工具 =====

    private void HandlePerpMarkTool(Point pos)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null) return;

        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 3)
        {
            var p1 = _tempAnglePoints[0];
            var vertex = _tempAnglePoints[1];
            var p2 = _tempAnglePoints[2];

            var mark = new GeoPerpMark(vertex, p1, p2);
            AddObject(mark);

            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    // ===== Vector工具（向量：两点，带箭头）=====

    private void HandleVectorTool(Point pos)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null) return;

        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 2)
        {
            var p1 = _tempAnglePoints[0];
            var p2 = _tempAnglePoints[1];
            AddObject(new GeoVector(p1, p2) { Style = DefaultSegmentStyle });
            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    // ===== Ray工具（射线：两点，延伸带箭头）=====

    private void HandleRayTool(Point pos)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null) return;

        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 2)
        {
            var p1 = _tempAnglePoints[0];
            var p2 = _tempAnglePoints[1];
            AddObject(new GeoRay(p1, p2) { Style = DefaultSegmentStyle });
            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    // ===== EqualMark工具（相等标记：两点间线段中点画等长记号）=====

    private void HandleEqualMarkTool(Point pos)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null) return;

        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 2)
        {
            var p1 = _tempAnglePoints[0];
            var p2 = _tempAnglePoints[1];
            int count = 1;
            if (!AutoLabel)
            {
                var input = PromptForLabel("输入标记道数(1~3，默认1)");
                if (input == null) { _toolClickPoints.Clear(); _tempAnglePoints = null; return; }
                if (int.TryParse(input, out int n)) count = Math.Clamp(n, 1, 3);
            }
            AddObject(new GeoEqualMark(p1, p2, count));
            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    // ===== ParallelMark工具（平行符号：两点间线段中点画平行箭头）=====

    private void HandleParallelMarkTool(Point pos)
    {
        var snapPoint = FindPointAt(pos, 12);
        if (snapPoint == null) return;

        _toolClickPoints.Add(snapPoint.Position);
        _tempAnglePoints ??= new List<GeoPoint>();
        _tempAnglePoints.Add(snapPoint);

        if (_toolClickPoints.Count >= 2)
        {
            var p1 = _tempAnglePoints[0];
            var p2 = _tempAnglePoints[1];
            int count = 1;
            if (!AutoLabel)
            {
                var input = PromptForLabel("输入箭头数(1~2，默认1)");
                if (input == null) { _toolClickPoints.Clear(); _tempAnglePoints = null; return; }
                if (int.TryParse(input, out int n)) count = Math.Clamp(n, 1, 2);
            }
            AddObject(new GeoParallelMark(p1, p2, count));
            _toolClickPoints.Clear();
            _tempAnglePoints = null;
        }
    }

    // ===== 双击编辑 =====

    private void HandleDoubleClick(Point pos)
    {
        // 查找点标（扩大容差，包含标签区域）
        var point = FindPointAt(pos, 20);
        if (point != null)
        {
            var title = string.IsNullOrEmpty(point.Label) ? "设置点标" : "编辑点标";
            var newLabel = PromptForLabel(title, point.Label, forceDialog: true);
            if (newLabel != null)
                point.Label = newLabel;
            return;
        }

        // 查找角度/角标
        var angle = Objects.OfType<GeoAngle>().FirstOrDefault(a => a.HitTest(pos, 10));
        if (angle != null)
        {
            var newText = PromptForLabel(angle.IsAngleValue ? "编辑角度值" : "编辑角标", angle.Text, forceDialog: true);
            if (newText != null)
                angle.Text = newText;
            return;
        }
    }

    // ===== 辅助方法 =====

    private GeoPoint? FindPointAt(Point pos, double tolerance)
    {
        return Points.FirstOrDefault(p => (p.Position - pos).Length <= tolerance);
    }

    private GeoSegment? FindSegmentAt(Point pos, double tolerance)
    {
        return Segments.FirstOrDefault(s => s.HitTest(pos, tolerance));
    }

    /// <summary>
    /// 当前一个像素对应多少模型单位。屏幕坐标模式下为 1；
    /// 数学坐标模式下由坐标系的缩放反推，保证吸附半径在屏幕上恒为固定像素。
    /// </summary>
    private double ModelUnitsPerPixel =>
        UseMathCoords && Coord.Scale > 0 ? 1.0 / Coord.Scale : 1.0;

    /// <summary>
    /// 解析光标处的吸附结果。
    ///
    /// <para>吸附开关关闭时仍会复用近距离的已有点（容差 <paramref name="fallbackPointTolerance"/>）——
    /// 否则每条线都会在顶点旁再生成一个重合点，拖动时图形会散架。</para>
    /// </summary>
    private GeoSnapResult? ResolveSnap(Point pos, double fallbackPointTolerance = 8)
    {
        if (SnapEnabled)
            return _snapEngine.Snap(Objects, pos, ModelUnitsPerPixel);

        var point = FindPointAt(pos, fallbackPointTolerance);
        if (point == null) return null;

        return new GeoSnapResult
        {
            Kind = GeoSnapKind.Point,
            Position = point.Position,
            ExistingPoint = point,
            Hint = string.IsNullOrEmpty(point.Label) ? "已有点" : $"点 {point.Label}",
        };
    }

    /// <summary>创建点，并按吸附结果建立附着关系。</summary>
    private GeoPoint CreatePoint(Point pos, string label, GeoSnapResult? snap)
    {
        var point = new GeoPoint(pos, label);
        ApplySnapAttachment(point, snap);
        AddObject(point);
        return point;
    }

    private static void ApplySnapAttachment(GeoPoint point, GeoSnapResult? snap)
    {
        if (snap == null || snap.Kind == GeoSnapKind.None) return;

        point.Position = snap.Position;

        if (snap.Target == null || !GeoAttachment2D.IsAttachable(snap.Kind)) return;

        point.IsInterpolated = true;
        point.AttachedObjectId = snap.Target.Id;
        point.AttachedParameter = snap.Parameter;
    }

    private static Point ProjectPointToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double t = (p - a).DotProduct(ab) / ab.LengthSquared;
        t = Math.Clamp(t, 0, 1);
        return a + t * ab;
    }

    private static Point ClosestPointOnSegment(Point p, Point a, Point b)
    {
        return ProjectPointToSegment(p, a, b);
    }

    private static Point ProjectPointToLine(Point p, Point linePoint, Vector lineDir)
    {
        lineDir.Normalize();
        double t = (p - linePoint).DotProduct(lineDir);
        return linePoint + lineDir * t;
    }

    private GeoPoint FindOrCreatePoint(Point pos, string promptLabel)
    {
        var existing = FindPointAt(pos, 5);
        if (existing != null) return existing;

        string label = AutoLabel ? GetNextAutoLabel() : (PromptForLabel($"输入{promptLabel}点标") ?? "");
        var pt = new GeoPoint(pos, label);
        AddObject(pt);
        return pt;
    }

    private string GetNextAutoLabel()
    {
        if (_autoLabelIndex < 26)
        {
            return ((char)('A' + _autoLabelIndex)).ToString();
        }
        int cycle = _autoLabelIndex / 26;
        int letter = _autoLabelIndex % 26;
        return ((char)('A' + letter)).ToString() + cycle;
    }

    private string? PromptForLabel(string title, string defaultValue = "", bool forceDialog = false)
    {
        if (AutoLabel && !forceDialog) return GetNextAutoLabel();

        var dlg = new LabelInputDialog(title, defaultValue)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() == true)
            return dlg.LabelText;
        return null;
    }

    /// <summary>
    /// 取消当前工具进行到一半的操作（切换工具、按 Esc 时调用）。
    ///
    /// <para>不清空的话，切到别的工具后松开鼠标仍会走"完成线段"的分支，
    /// 出现"换了工具却突然多出一条线"的怪异行为。</para>
    /// </summary>
    public void ResetToolState()
    {
        _toolClickPoints.Clear();
        _toolBaseSegment = null;
        _tempAnglePoints = null;
        _segmentStart = null;
        _segmentStartSnap = null;
        _segmentStartPoint = null;
        _isDrawingSegment = false;
        _tempCircleCenter = null;
        _tempEllipseCenter = null;
        _tempEllipseRxPoint = null;
        _snapResult = null;
    }

    /// <summary>
    /// 清空所有几何对象
    /// </summary>
    public void Clear()
    {
        Objects.Clear();
        ResetToolState();
        _selectedObjects.Clear();
        _isBoxSelecting = false;
        _autoLabelIndex = 0;
        Redraw();
    }

    /// <summary>
    /// 删除最后一个对象
    /// </summary>
    public void Undo()
    {
        if (Objects.Count > 0)
        {
            Objects.RemoveAt(Objects.Count - 1);
            GeoAttachment2D.RefreshAttachedPoints(Objects);
            Redraw();
        }
    }

    /// <summary>
    /// 导出为DrawingImage - 根据实际内容边界框裁剪，透明背景
    /// 使用DrawingGroup.ClipGeometry + Transform 确保Bounds正确
    /// </summary>
    public DrawingImage ExportToDrawing()
    {
        return ExportToDrawing(ForegroundBrush);
    }

    /// <summary>
    /// 用指定的前景色导出DrawingImage（用于亮色模式导出：黑色线条）
    ///
    /// 会做一次"显示缩放补偿"：文档中的几何图片会按固定规则缩放显示，
    /// 若图很大则显示时被缩小，点标/角标文字与线宽会一起变小。
    /// 这里先测量内容尺寸、按实际显示尺寸反推补偿系数，再用补偿后的字号/线宽重新渲染，
    /// 使不同大小的几何图在文档里拥有一致的点标大小与线宽。
    /// </summary>
    public DrawingImage ExportToDrawing(Brush foregroundBrush)
    {
        var origBrush = ForegroundBrush;
        var origScale = _contentScale;
        ForegroundBrush = foregroundBrush;

        try
        {
            // 1. 先按原始尺寸渲染一次，用于测量内容边界
            _contentScale = 1.0;
            var probe = RenderContentDrawing();

            var bounds = probe.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                var empty = new DrawingGroup();
                using (var dc = empty.Open())
                {
                    dc.DrawRectangle(null, new Pen(foregroundBrush, 1), new Rect(0, 0, 100, 80));
                }
                return new DrawingImage(empty);
            }

            // 2. 按"文档中的实际显示尺寸"反推补偿系数
            const double pad = 12;
            double probeClipW = bounds.Width + pad * 2;
            double probeClipH = bounds.Height + pad * 2;
            var (displayWidth, _) = GetDisplaySize(probeClipW, probeClipH);
            _contentScale = probeClipW / Math.Max(displayWidth, 1);

            // 3. 用补偿后的字号/线宽重新渲染
            var content = RenderContentDrawing();

            // 4. 裁剪矩形取两次渲染的并集，避免字号放大后标签被裁掉
            var probeClip = new Rect(bounds.X - pad, bounds.Y - pad, probeClipW, probeClipH);
            var clipRect = Rect.Union(probeClip, Inflate(content.Bounds, pad));

            // 并集可能因几何数据异常退化为空/非有限值，此时回退到测量矩形，
            // 否则 Translate/Clip 会带上 NaN，整张图就什么都画不出来。
            if (!IsUsableRect(clipRect))
                clipRect = probeClip;

            var resultDg = new DrawingGroup();
            resultDg.Transform = new TranslateTransform(-clipRect.X, -clipRect.Y);
            // 注意：ClipGeometry 使用的是**内容坐标系**（与上面的 Transform 同一坐标系）。
            // 这里必须传原内容坐标下的 clipRect；若写成 (0,0,W,H)，
            // 会把所有位于负坐标的内容（坐标系居中/原点偏移的情形）整片裁掉，表现为空白。
            resultDg.ClipGeometry = new RectangleGeometry(clipRect);

            using (var dc2 = resultDg.Open())
            {
                dc2.DrawDrawing(content);
            }

            return new DrawingImage(resultDg);
        }
        finally
        {
            ForegroundBrush = origBrush;
            _contentScale = origScale;
        }
    }

    /// <summary>
    /// 绘制坐标系、函数与几何对象。
    ///
    /// <para>这是图元化之后的**唯一渲染路径**：先收集图元（与平台无关），
    /// 再交给 WPF 后端绘制。实时重绘与导出绘图组都调用它，
    /// 因此"屏幕上看到的"与"导出到文档的"必然一致 ——
    /// 此前这段逻辑在两处各写一遍，是二者的潜在分歧点。</para>
    /// </summary>
    private void PaintScene(DrawingContext dc)
    {
        // 上下文与图元列表只建一次：同一帧内所有元素共用，绘制顺序与迁移前一致
        var ctx = CreateRenderContext2D();
        var primitives = new List<MathPaperGenerator.Core.GeoPrimitive2D>();

        Coord.Collect(ctx, primitives);

        foreach (var func in Functions)
            func.Collect(ctx, primitives);

        foreach (var obj in Objects)
            obj.Collect(ctx, primitives);

        if (primitives.Count > 0) GeoPainter2D.Paint(dc, primitives, this);
    }

    /// <summary>把坐标系 / 函数 / 几何对象渲染到一个 DrawingGroup（使用当前 _contentScale）。</summary>
    private DrawingGroup RenderContentDrawing()
    {
        var dg = new DrawingGroup();
        using (var dc = dg.Open())
        {
            if (Coord.AutoFit && RenderSize.Width > 0 && RenderSize.Height > 0)
                Coord.AutoFitToCanvas(RenderSize.Width, RenderSize.Height);

            PaintScene(dc);
        }
        return dg;
    }

    private static Rect Inflate(Rect r, double pad)
    {
        if (r.IsEmpty) return Rect.Empty;
        return new Rect(r.X - pad, r.Y - pad, r.Width + pad * 2, r.Height + pad * 2);
    }

    /// <summary>矩形是否为可用的有限正值矩形（用于防御 NaN / 空矩形导致的整图空白）。</summary>
    private static bool IsUsableRect(Rect r)
    {
        return !r.IsEmpty
            && double.IsFinite(r.X) && double.IsFinite(r.Y)
            && double.IsFinite(r.Width) && double.IsFinite(r.Height)
            && r.Width > 0 && r.Height > 0;
    }

    /// <summary>
    /// 几何图片在文档中占用的显示尺寸规则（单一来源）。
    /// <see cref="Editor.GeoImageContainer"/> 与导出补偿计算必须共用同一套规则，
    /// 否则两处不一致就会出现"图画得越大、点标越小"。
    /// </summary>
    public static (double Width, double Height) GetDisplaySize(double contentWidth, double contentHeight) =>
        // 规则已搬到内核（手机端也要用同一套），这里转调以保持**单一来源**。
        // 数值与行为逐字未变，调用点无需改动。
        MathPaperGenerator.GeometryEditor.GeometryDisplaySize.Compute(contentWidth, contentHeight);

    /// <summary>
    /// 将所有几何对象的坐标从数学坐标转换为屏幕坐标（用于编辑器加载脚本导入的数据）
    /// </summary>
    public static void ConvertMathToScreen(List<GeoObject> objects, CoordinateSystem coord)
    {
        var converted = new HashSet<GeoPoint>();
        foreach (var obj in objects)
        {
            switch (obj)
            {
                case GeoPoint pt:
                    ConvertPointMathToScreen(pt, coord, converted);
                    break;
                case GeoSegment seg:
                    ConvertPointMathToScreen(seg.Start, coord, converted);
                    ConvertPointMathToScreen(seg.End, coord, converted);
                    break;
                case GeoCircle circle:
                    ConvertPointMathToScreen(circle.Center, coord, converted);
                    ConvertPointMathToScreen(circle.RadiusPoint, coord, converted);
                    break;
                case GeoAngle angle:
                    ConvertPointMathToScreen(angle.Vertex, coord, converted);
                    ConvertPointMathToScreen(angle.Point1, coord, converted);
                    ConvertPointMathToScreen(angle.Point2, coord, converted);
                    break;
                case GeoPerpMark perp:
                    ConvertPointMathToScreen(perp.Vertex, coord, converted);
                    ConvertPointMathToScreen(perp.Point1, coord, converted);
                    ConvertPointMathToScreen(perp.Point2, coord, converted);
                    break;
            }
        }
    }

    private static void ConvertPointMathToScreen(GeoPoint pt, CoordinateSystem coord, HashSet<GeoPoint> converted)
    {
        if (converted.Contains(pt)) return;
        pt.Position = coord.ToScreen(pt.Position.X, pt.Position.Y);
        converted.Add(pt);
    }

    /// <summary>
    /// 获取导出图像的建议宽度（根据内容边界框比例）
    /// </summary>
    public double GetExportSuggestedWidth()
    {
        var dg = RenderContentDrawing();
        var bounds = dg.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return 250;

        // 与 GeoImageContainer 的显示规则保持一致
        return GetDisplaySize(bounds.Width + 24, bounds.Height + 24).Width;
    }
}
