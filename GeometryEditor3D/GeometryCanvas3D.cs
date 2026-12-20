using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using MathPaperGenerator.Services;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>3D 视口的作图工具。</summary>
public enum GeometryTool3D
{
    Select,
    Point,
    Segment,
    Line,
    Ray,
    Vector,
    Polygon,
    Circle,
    Sphere,
    Cylinder,
    Cone,
}

/// <summary>
/// 3D 交互视口（UE 风格手势 + 放置 + 选中 + 变换手柄 + 吸附 + 撤销重做）。
///
/// <para><b>手势约定</b>（与 UE 保持一致，用户不必重新学）：</para>
/// <list type="bullet">
/// <item>右键拖动 = 飞行（转向）；同时按住 <c>WASD</c> 位移、<c>Q/E</c> 升降；飞行时滚轮调速</item>
/// <item><c>Alt</c> + 左键拖动 = 环绕当前支点</item>
/// <item>中键拖动 = 平移视口</item>
/// <item>滚轮 = 缩放；<c>Ctrl</c> + 滚轮 = 飞行速度</item>
/// </list>
///
/// <para><b>为什么落点必须走工作平面</b>：屏幕上的一个像素对应的是一整条世界空间射线，
/// 不是唯一的一个点。必须先在射线与"当前工作平面"的交点处落点，用户才有一个确定的位置。
/// 这也是为什么工具栏上"工作平面"和"网格吸附"是并列的常驻状态——
/// 它们是同一个决定的组成部分：射线交到哪个平面、落在平面的什么位置。</para>
///
/// <para><b>已知限制（会显示在视口提示区，不藏着）</b>：受矢量绘制方式所限，
/// 空间线段不做通用隐藏线消除，线会穿透前方的面显示；球/圆柱等凸体能正确剔除背面。</para>
/// </summary>
public class GeometryCanvas3D : FrameworkElement, IDisposable
{
    /// <summary>撤销栈深度。存的是场景 JSON，比存差异实现简单且不会漏类型。</summary>
    private const int MaxUndoDepth = 64;

    /// <summary>每像素对应的"飞行位移"（像素）。让移动速度随视角远近自动适配。 */
    private const double FlyPixelsPerTick = 14;

    /// <summary>拾取容差（像素）。</summary>
    public double PickTolerance { get; set; } = 10;

    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _mainVisual;
    private readonly Typeface _typeface = new("Microsoft YaHei UI");

    private DispatcherTimer? _timer;
    private bool _disposed;
    private double _pixelsPerDip = 1.0;

    // ===== 数据 =====

    /// <summary>场景（图元集合 + 相机 + 坐标系）。相机随场景保存，重开工程视角不变。</summary>
    public Scene3D Scene { get; } = new();

    /// <summary>吸附设置。</summary>
    public SnapSettings Snap { get; } = new();

    /// <summary>变换手柄。</summary>
    public TransformGizmo Gizmo { get; } = new();

    /// <summary>
    /// 多视图中的一个视图槽。
    ///
    /// <para>四个视图**共享同一份场景数据**（同一个 <see cref="Scene3D"/>），
    /// 区别只在于相机：因此任一视图里编辑，其余视图下一帧就会同步显示，
    /// 不需要任何"同步"代码。</para>
    /// </summary>
    private sealed class ViewSlot
    {
        public required ViewPreset Preset { get; init; }

        /// <summary>该视图的相机。透视视图直接引用 <see cref="Scene3D.Camera"/>，以便与单视图、存盘保持一致。</summary>
        public required Camera3D Camera { get; init; }

        public required string Label { get; init; }

        /// <summary>该视图在画布中的矩形（多视图布局计算得出）。</summary>
        public Rect Rect { get; set; }

        public bool IsOrthographic => Camera.IsOrthographic;
    }

    private readonly List<ViewSlot> _views = new();
    private bool _isMultiView;
    private ViewSlot? _activeView;

    /// <summary>
    /// 是否为"透视 + 顶 + 前 + 侧"四视图布局。
    ///
    /// <para>正交视图无透视畸变，用于按坐标严谨作图：在正交视图里，
    /// 屏幕上的等长位移对应世界空间中的等长位移，可以直接照坐标描点；
    /// 而透视视图里同样的位移在不同深度代表不同的实际长度。</para>
    /// </summary>
    public bool IsMultiView
    {
        get => _isMultiView;
        set
        {
            if (_isMultiView == value) return;

            _isMultiView = value;

            if (value)
                BuildViews();
            else
                _views.Clear();

            _activeView = null;
            ClearPending();
            UpdateHint();
            Redraw();
        }
    }

    /// <summary>当前处于活动状态的视图（多视图下即光标所在或最后交互的视图）。</summary>
    public ViewPreset? ActiveViewPreset => _isMultiView ? (_activeView ?? _views.FirstOrDefault())?.Preset : null;

    /// <summary>多视图下各视图的相机（顺序：透视、顶、前、侧）；单视图时为空。</summary>
    public IReadOnlyList<Camera3D> ViewCameras => _views.Select(v => v.Camera).ToList();

    /// <summary>多视图下各视图在画布中的矩形（顺序同上，均为画布坐标）；单视图时为空。</summary>
    public IReadOnlyList<Rect> ViewRects => _views.Select(v => v.Rect).ToList();

    /// <summary>
    /// 建立四个视图。透视视图直接引用场景相机，因此从单视图切过来时当前视角被保留；
    /// 三个正交视图按预设重新生成（它们是"标准视角"，用户改了也能一键切回）。
    /// </summary>
    private void BuildViews()
    {
        _views.Clear();

        _views.Add(new ViewSlot
        {
            Preset = ViewPreset.Perspective,
            Camera = Scene.Camera,
            Label = "透视",
        });

        foreach (var preset in new[] { ViewPreset.Top, ViewPreset.Front, ViewPreset.Side })
        {
            // 从当前透视相机克隆再套预设：这样正交格的取景尺度是按用户**当前**的
            // 缩放比例换算出来的，四个格子的观感一致。
            // 若直接 new 一个再强行 IsOrthographic = true，就会跳过换算、
            // 用默认取景高度，结果是"切到四视图后图形大小突变甚至显示不全"。
            var camera = Scene.Camera.Clone();
            camera.ApplyPreset(preset);

            _views.Add(new ViewSlot
            {
                Preset = preset,
                Camera = camera,
                Label = preset switch
                {
                    ViewPreset.Top => "顶视 (XOY)",
                    ViewPreset.Front => "前视 (XOZ)",
                    _ => "侧视 (YOZ)",
                },
            });
        }

        LayoutViews();
    }

    /// <summary>
    /// 按 2×2 布局四个视图。
    ///
    /// <para>画布太小时退回单视图：四个格子各只剩几十像素的话，
    /// 既看不清也点不准，还不如让用户专心用一个视图。</para>
    /// </summary>
    private void LayoutViews()
    {
        if (_views.Count == 0) return;

        var width = RenderSize.Width;
        var height = RenderSize.Height;

        if (width < MultiViewMinSide || height < MultiViewMinSide)
        {
            // 退化：占满整个画布（此时只有第一个视图可用）
            _views[0].Rect = new Rect(0, 0, width, height);

            for (var i = 1; i < _views.Count; i++)
                _views[i].Rect = Rect.Empty;

            return;
        }

        var halfWidth = width / 2;
        var halfHeight = height / 2;

        _views[0].Rect = new Rect(0, 0, halfWidth, halfHeight);
        _views[1].Rect = new Rect(halfWidth, 0, halfWidth, halfHeight);
        _views[2].Rect = new Rect(0, halfHeight, halfWidth, halfHeight);
        _views[3].Rect = new Rect(halfWidth, halfHeight, halfWidth, halfHeight);
    }

    /// <summary>小于这个边长时多视图退化为单视图。</summary>
    private const double MultiViewMinSide = 260;

    /// <summary>找出包含指定画布点的视图（用于把交互路由到正确的那一个）。</summary>
    private ViewSlot? FindViewAt(Point canvasPoint)
    {
        foreach (var view in _views)
        {
            if (!view.Rect.IsEmpty && view.Rect.Contains(canvasPoint))
                return view;
        }

        return null;
    }

    /// <summary>
    /// 切换工作平面，并通知界面（下拉框）与用户。
    ///
    /// <para>不静默切换：工作平面决定了"点落在哪个面上"，无声改动会让用户
    /// 以为图形出了偏差。</para>
    /// </summary>
    private void ApplyWorkPlane(WorkPlane plane, bool announce)
    {
        if (Snap.WorkPlane == plane) return;

        Snap.WorkPlane = plane;
        WorkPlaneChanged?.Invoke(this, EventArgs.Empty);

        if (announce)
            Notify($"工作平面已切换到 {SnapSettings.PlaneDisplayName(plane)}（与当前视图匹配）");
    }

    /// <summary>
    /// 当前视角在该工作平面上求不出交点时，自动换到一个可用的平面。
    ///
    /// <para>没有这一步，用户在三视图里会遇到"点不下去"而完全不知道原因，
    /// 只会以为是软件坏了。</para>
    /// </summary>
    private void EnsureWorkPlaneUsable(Camera3D camera)
    {
        if (Projection3D.IsWorkPlaneUsable(camera, Snap.WorkPlane)) return;

        ApplyWorkPlane(Projection3D.SuggestWorkPlane(camera), announce: true);
    }

    /// <summary>多视图下当前生效的相机（没有活动视图时取第一个）。</summary>
    private Camera3D ActiveCamera =>
        _isMultiView && _views.Count > 0
            ? (_activeView ?? _views[0]).Camera
            : Scene.Camera;

    /// <summary>
    /// 把画布坐标解析为"交互目标"：局部坐标 + 该视图的相机与视口。
    ///
    /// <para>所有手势、拾取与手柄拖动都必须经过这里：多视图下画布坐标与视图内坐标差一个平移，
    /// 直接用画布坐标会让点击落在错误的位置（表现为"点这里，图形在那里出现"）。</para>
    /// </summary>
    private (Point Local, Camera3D Camera, Size Viewport, ViewSlot? Slot) ResolveInteraction(
        Point canvasPoint)
    {
        if (!_isMultiView || _views.Count == 0)
            return (canvasPoint, Scene.Camera, RenderSize, null);

        var slot = FindViewAt(canvasPoint) ?? _activeView ?? _views[0];

        // 记下最后交互的视图：键盘操作（WASD）需要知道该驱动哪个相机
        if (!ReferenceEquals(slot, _activeView))
        {
            _activeView = slot;

            // 切到正交视图时工作平面必须跟着换：前视图沿 +Y 看，若仍是 XOY 平面，
            // 射线完全躺在平面内，既点不下去也选不了纵向位置（三视图不可用的根因）。
            // 透视视图保留用户自己的选择，不强行干预。
            if (slot.IsOrthographic)
                ApplyWorkPlane(Projection3D.SuggestWorkPlane(slot.Camera), announce: true);
        }
        else
        {
            _activeView = slot;
        }

        if (slot.Rect.IsEmpty)
            return (canvasPoint, slot.Camera, RenderSize, slot);

        return (new Point(canvasPoint.X - slot.Rect.X, canvasPoint.Y - slot.Rect.Y),
            slot.Camera, slot.Rect.Size, slot);
    }

    /// <summary>视口背景色（比窗口背景略深，形成"视口"的边界感）。</summary>
    public Color BackgroundColor { get; set; } = Color.FromRgb(0x1A, 0x1A, 0x1C);

    /// <summary>前景色（几何图形与坐标系）。</summary>
    public Color ForegroundColor { get; set; } = Color.FromRgb(0xE8, 0xE8, 0xE8);

    // ===== 交互状态 =====

    private GeometryTool3D _activeTool = GeometryTool3D.Select;

    /// <summary>当前工具。切换工具会清空未完成的创建。</summary>
    public GeometryTool3D ActiveTool
    {
        get => _activeTool;
        set
        {
            if (_activeTool == value) return;

            _activeTool = value;
            ClearPending();
            UpdateHint();
            Redraw();
            ToolChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private GeoObject3D? _selectedObject;

    /// <summary>当前选中的对象（选中后出现变换手柄）。</summary>
    public GeoObject3D? SelectedObject
    {
        get => _selectedObject;
        private set
        {
            if (ReferenceEquals(_selectedObject, value)) return;

            _selectedObject = value;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            Redraw();
        }
    }

    /// <summary>
    /// 从外部设置选中对象（对象列表与视口选中必须指向同一状态，否则两处会各显示一个"选中项"）。
    /// </summary>
    public void SelectObject(GeoObject3D? obj) => SelectedObject = obj;

    /// <summary>创建多段图元时已落下的点。</summary>
    private readonly List<GeoPoint3D> _pendingPoints = new();

    /// <summary>光标当前吸附到的已有点（没有则为 null）。</summary>
    private GeoPoint3D? _snappedPoint;

    /// <summary>吸附到已有点的屏幕容差（像素）。</summary>
    /// <remarks>
    /// 比拾取容差（<see cref="PickTolerance"/> = 10）略大：这里的目的是"想连到这个点"，
    /// 宁可多吸一点也不要让用户为了对准而反复微调。
    /// </remarks>
    public double SnapToPointTolerance { get; set; } = 14;

    /// <summary>
    /// 创建预览与吸附提示的颜色。
    ///
    /// <para>与平面几何的蓝色预览线同属"临时反馈"，不是图形内容——
    /// 不会被导出，也不会进入文档。图形本身始终保持单色。</para>
    /// </remarks>
    private static readonly MathPaperGenerator.Core.Color PreviewColor = MathPaperGenerator.Core.Color.FromRgb(0xC6, 0x78, 0xDD);

    /// <summary>选中手柄的最大数量：网格曲面有几千个定义点，全画出来会糊成一片。</summary>
    private const int MaxSelectionHandles = 24;

    /// <summary>当前鼠标对应的世界落点（吸附后）。</summary>
    private Point3D _cursorWorld;
    private bool _hasCursorWorld;

    private enum DragMode
    {
        None,
        Fly,
        Orbit,
        Pan,
        Gizmo,
    }

    private DragMode _dragMode = DragMode.None;
    private Point _lastMouse;
    private GizmoDragSession? _gizmoSession;

    /// <summary>
    /// 按下时确定的拖动上下文（相机 / 视口 / 视图槽）。
    ///
    /// <para>拖动全程必须固定用**按下那一刻**的视图：多视图下若每次移动都重新解析光标所在视图，
    /// 光标越过格子边界时相机与视口会瞬间切换 —— 表现为视角突然跳变、手柄错位。</para>
    /// </summary>
    private Camera3D? _dragCamera;
    private Size _dragViewport;
    private ViewSlot? _dragSlot;

    /// <summary>把画布坐标换算到本次拖动所属视图的局部坐标。</summary>
    private Point ToDragLocal(Point canvasPoint) =>
        _dragSlot is { Rect.IsEmpty: false }
            ? new Point(canvasPoint.X - _dragSlot.Rect.X, canvasPoint.Y - _dragSlot.Rect.Y)
            : canvasPoint;

    /// <summary>拖动开始前的场景快照，用于"拖了但没动"时不污染撤销栈。</summary>
    private string? _dragUndoSnapshot;

    /// <summary>拖动中的实时回显值（显示在视口底部）。</summary>
    private string _dragEcho = string.Empty;

    private readonly HashSet<Key> _pressedKeys = new();
    private bool _speedAdjusting;

    private readonly List<string> _undoStack = new();
    private readonly List<string> _redoStack = new();

    // ===== 事件 =====

    /// <summary>场景内容发生变化（供窗口刷新对象列表、数值面板与"确定"按钮可用性）。</summary>
    public event EventHandler? SceneChanged;

    /// <summary>选中对象变化。</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>工具变化。</summary>
    public event EventHandler? ToolChanged;

    /// <summary>需要在状态栏显示一句话（不弹窗）。</summary>
    public event EventHandler<string>? StatusChanged;

    /// <summary>工作平面被自动切换时触发（供界面同步工作平面下拉框）。</summary>
    public event EventHandler? WorkPlaneChanged;

    /// <summary>视口内的即时提示（工具用法、限制说明、拖动回显）。</summary>
    public string HintText { get; private set; } = string.Empty;

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>创建交互式视口。</summary>
    /// <remarks>
    /// 必须保留一个**真正的**无参构造函数：XAML 中的
    /// <c>&lt;GeometryCanvas3D x:Name="..."/&gt;</c> 要求类型具备无参构造，
    /// 而"带默认值的参数"不算——那样会在标记编译阶段报 MC3054。
    /// </remarks>
    public GeometryCanvas3D()
    {
        _visuals = new VisualCollection(this);
        _mainVisual = new DrawingVisual();
        _visuals.Add(_mainVisual);

        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;

        Scene.Coord.Enabled = true;
        Scene.Coord.ShowGridXY = true;

        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseUp += OnMouseUp;
        MouseWheel += OnMouseWheel;
        MouseLeave += OnMouseLeave;
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        LostKeyboardFocus += (_, _) => ReleaseAllKeys();
        SizeChanged += (_, _) => Redraw();

        Loaded += (_, _) =>
        {
            UpdateHint();
            _ = Focus();
        };
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    /// <summary>停止定时器。视口较长期存活，但工程窗口关闭时必须释放，避免定时器连同控件一起被 Dispatcher 持有。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            StopTimer();
        }
        catch (Exception ex)
        {
            AppLog.Warn("3D 视口定时器释放失败", ex);
        }
    }

    // ===== 对外操作 =====

    /// <summary>用脚本解析结果装载场景（保留当前相机视角）。</summary>
    public void LoadFrom(IEnumerable<GeoObject3D> objects, CoordinateSystem3D? coord)
    {
        BeginChange();

        Scene.Objects.Clear();

        if (objects != null)
        {
            foreach (var obj in objects)
            {
                if (GeoObject3D.IsRenderable(obj))
                    Scene.Objects.Add(obj);
            }
        }

        // 坐标系同样用副本：脚本解析结果会被回写与再次解析，直接共享会让两处互相污染
        if (coord != null)
            Scene.Coord = coord.Clone();

        SelectedObject = null;
        ClearPending();
        ZoomToFit();

        EndChange("已载入 3D 场景");
    }

    /// <summary>整体载入一个场景（含相机视角），用于双击重新编辑。</summary>
    public void LoadScene(Scene3D scene)
    {
        if (scene == null) return;

        BeginChange();

        // 深拷贝：传进来的场景来自工程数据，编辑器里后续的拖动不能改到它
        Scene.CopyFrom(scene.DeepClone());

        SelectedObject = null;
        ClearPending();
        EndChange("已载入 3D 场景");
    }

    /// <summary>
    /// 批量加入图元（供窗口"添加函数/曲面"用）。
    ///
    /// <para>刻意做成批量而不是逐个调用：一次添加应产生**一条**撤销记录，
    /// 否则用户要按好几次 Ctrl+Z 才能退回添加之前的状态。</para>
    /// </summary>
    public void AddObjects(IEnumerable<GeoObject3D> objects, string? status = null)
    {
        if (objects == null) return;

        var candidates = new List<GeoObject3D>();

        foreach (var obj in objects)
        {
            // 反序列化或表达式异常都可能产出残缺对象，不过滤会在渲染遍历时抛异常
            if (GeoObject3D.IsRenderable(obj))
                candidates.Add(obj);
        }

        if (candidates.Count == 0) return;

        BeginChange();

        foreach (var obj in candidates)
            Scene.Objects.Add(obj);

        SelectedObject = candidates[^1];

        EndChange(status ?? $"已添加 {candidates.Count} 个图元");
    }

    /// <summary>移除指定图元（供窗口"删除选中的函数/曲面"用）。</summary>
    public bool RemoveObject(GeoObject3D obj, string? status = null)
    {
        if (obj == null || !Scene.Objects.Contains(obj)) return false;

        BeginChange();
        Scene.Objects.Remove(obj);

        if (ReferenceEquals(SelectedObject, obj))
            SelectedObject = null;

        EndChange(status ?? "已删除图元");
        return true;
    }

    /// <summary>清空场景（保留相机与坐标系设置）。</summary>
    public void ClearObjects()
    {
        if (Scene.Objects.Count == 0) return;

        BeginChange();
        Scene.Objects.Clear();
        SelectedObject = null;
        ClearPending();
        EndChange("已清空 3D 场景");
    }

    /// <summary>删除选中对象。被其它对象引用的点会一并删除引用它的对象，避免留下残缺数据。</summary>
    public void DeleteSelected()
    {
        var target = SelectedObject;
        if (target == null) return;

        BeginChange();

        Scene.Objects.Remove(target);

        // 点被删掉后，引用它的线段/多边形就残缺了——渲染会被 IsRenderable 拦住而"神秘消失"，
        // 用户只会觉得图形丢了。这里连同这些对象一起删除，让结果与直觉一致。
        if (target is GeoPoint3D point)
        {
            var orphans = Scene.Objects.Where(o => References(o, point)).ToList();
            foreach (var orphan in orphans)
                Scene.Objects.Remove(orphan);

            if (orphans.Count > 0)
                Notify($"同时删除了 {orphans.Count} 个引用该点的图元");
        }

        SelectedObject = null;
        EndChange("已删除选中对象");
    }

    /// <summary>切换选中对象的可见性。</summary>
    public void ToggleSelectedVisibility()
    {
        var target = SelectedObject;
        if (target == null) return;

        BeginChange();
        target.IsVisible = !target.IsVisible;
        EndChange(target.IsVisible ? "已设为可见" : "已设为隐藏");
    }

    /// <summary>
    /// 把视角对准场景（无内容时回到默认视角）。
    ///
    /// <para>转发到 <see cref="Scene3DFraming"/>，与"脚本 → 场景"的自动取景共用同一套策略：
    /// 两者都**优先按声明的坐标范围**取景（与平面几何"用坐标系统划定范围"一致），
    /// 坐标系关闭时才退回图形包围盒。分开写两套的话，同一次导入在编辑器和文档里
    /// 会呈现不同大小。</para>
    /// </summary>
    public void ZoomToFit()
    {
        var aspect = RenderSize.Height > 1e-6 ? RenderSize.Width / RenderSize.Height : 1;

        if (!Scene3DFraming.TryGetFramingSphere(Scene, out var center, out var radius))
        {
            // 空场景：回到一个能看住原点的默认尺度
            Scene3DFraming.FitCamera(Scene.Camera, new Point3D(0, 0, 0), 6, aspect);

            for (var i = 1; i < _views.Count; i++)
                Scene3DFraming.FitCamera(_views[i].Camera, new Point3D(0, 0, 0), 6, aspect);

            Redraw();
            return;
        }

        Scene3DFraming.FitCamera(Scene.Camera, center, radius, aspect);

        // 多视图下每个视图各有自己的相机，必须逐个适配；
        // 只改 Scene.Camera 的话只有透视那一格会变，其余三格纹丝不动
        for (var i = 1; i < _views.Count; i++)
            Scene3DFraming.FitCamera(_views[i].Camera, center, radius, aspect);

        Redraw();
    }

    /// <summary>取选中对象的锚点坐标（数值面板显示用）。</summary>
    public bool TryGetSelectedPosition(out Point3D position)
    {
        position = default;
        return SelectedObject != null && TryGetAnchor(SelectedObject, out position);
    }

    /// <summary>把选中对象整体平移到指定锚点（数值面板键入精确值时用）。</summary>
    public bool SetSelectedPosition(Point3D position)
    {
        if (SelectedObject == null) return false;
        if (!TryGetAnchor(SelectedObject, out var current)) return false;

        var delta = position - current;
        if (delta.LengthSquared < 1e-18) return true;   // 键入值与现值相同：不产生撤销记录

        BeginChange();
        MoveAnchor(SelectedObject, delta);
        EndChange($"已移动到 ({SnapSettings.Format(position.X)}, {SnapSettings.Format(position.Y)}, {SnapSettings.Format(position.Z)})");
        return true;
    }

    /// <summary>导出为矢量图片（嵌入文档与 PDF 用）。</summary>
    public DrawingImage ExportToImage(Color foreground, Size size) =>
        ScenePainter3D.RenderToImage(Scene, foreground, size);

    /// <summary>场景中全部图形的世界空间包围盒（取各对象的定义点；空场景返回 false）。</summary>
    /// <remarks>转发到 <see cref="Scene3D.TryGetBounds"/>，避免"定义点"逻辑出现第二份实现。</remarks>
    public bool TryGetSceneBounds(out Point3D min, out Point3D max) =>
        Scene.TryGetBounds(out min, out max);

    // ===== 撤销 / 重做 =====

    /// <summary>在修改前压入快照。</summary>
    private void BeginChange()
    {
        _undoStack.Add(Scene.ToJson());

        if (_undoStack.Count > MaxUndoDepth)
            _undoStack.RemoveAt(0);

        _redoStack.Clear();
    }

    /// <summary>修改完成后统一收尾：通知外部、重绘、给一句话反馈。</summary>
    private void EndChange(string? status = null)
    {
        UpdateHint();
        Redraw();
        SceneChanged?.Invoke(this, EventArgs.Empty);

        if (!string.IsNullOrEmpty(status))
            Notify(status!);
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;

        _redoStack.Add(Scene.ToJson());

        var snapshot = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        RestoreFromSnapshot(snapshot, "已撤销");
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;

        _undoStack.Add(Scene.ToJson());

        var snapshot = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);

        RestoreFromSnapshot(snapshot, "已重做");
    }

    private void RestoreFromSnapshot(string snapshot, string status)
    {
        var restored = Scene3D.FromJson(snapshot);

        if (restored == null)
        {
            // 快照损坏属于开发期问题，但用户手上运行：留痕 + 提示，不让撤销功能把场景清空
            AppLog.Warn("3D 撤销快照无法还原，已跳过本次操作");
            Notify("撤销失败：快照无法还原");
            return;
        }

        Scene.CopyFrom(restored);

        // 选中对象在还原后是**新实例**，旧引用会悬空
        SelectedObject = null;
        ClearPending();
        EndChange(status);
    }

    // ===== 相机手势 =====

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _ = Focus();

        var position = e.GetPosition(this);
        _lastMouse = position;

        var target = ResolveInteraction(position);

        // 固定本次拖动的上下文（见 _dragCamera 的说明）
        _dragCamera = target.Camera;
        _dragViewport = target.Viewport;
        _dragSlot = target.Slot;

        if (e.ChangedButton == MouseButton.Right)
        {
            if (target.Camera.IsOrthographic)
            {
                Notify("正交视图不支持飞行：飞行会改变视线方向，从而破坏它与坐标轴的对应关系。请用中键平移与滚轮缩放");
                return;
            }

            _dragMode = DragMode.Fly;
            CaptureMouse();
            return;
        }

        if (e.ChangedButton == MouseButton.Middle)
        {
            _dragMode = DragMode.Pan;
            CaptureMouse();
            return;
        }

        if (e.ChangedButton != MouseButton.Left) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            if (target.Camera.IsOrthographic)
            {
                Notify("正交视图不支持环绕（环绕会破坏正交视图用于按坐标作图的前提）。请用中键平移与滚轮缩放");
                return;
            }

            _dragMode = DragMode.Orbit;
            CaptureMouse();
            return;
        }

        // 先给变换手柄优先权：手柄画在对象上方，点在手柄上时用户想拖的是手柄而不是重选对象
        var origin = TryGetSelectedAnchor();
        if (origin.HasValue)
        {
            var session = Gizmo.TryBeginDrag(target.Local.ToCore(), origin.Value,
                CreateContextFor(target.Camera, target.Viewport));

            if (session != null)
            {
                _gizmoSession = session;
                _dragMode = DragMode.Gizmo;
                _dragUndoSnapshot = Scene.ToJson();
                CaptureMouse();
                return;
            }
        }

        if (ActiveTool == GeometryTool3D.Select)
        {
            SelectedObject = TryPickObject(target.Local, out var picked, target.Viewport, target.Camera)
                ? picked
                : null;

            return;
        }

        HandleToolClick(target.Local, target.Viewport, target.Camera);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var position = e.GetPosition(this);
        var delta = position - _lastMouse;
        _lastMouse = position;

        if (_dragMode == DragMode.None)
        {
            var target = ResolveInteraction(position);

            UpdateCursorWorld(target.Local, target.Viewport, target.Camera);
            UpdateHover(target.Local, target.Viewport, target.Camera);
            return;
        }

        // 拖动中一律使用按下时固定的相机与视口，避免光标越界引发跳变
        var camera = _dragCamera ?? Scene.Camera;
        var viewport = _dragCamera != null ? _dragViewport : RenderSize;

        switch (_dragMode)
        {
            // 符号约定（曾经两者都写反了，表现为"上下左右全反"）：
            //
            // 水平：Yaw 增大等同于"向左转"（绕 +Z 逆时针）。向右拖鼠标应向右转，
            //       因此 Yaw 必须**减小** → 取 -delta.X。
            // 飞行：屏幕坐标 Y 向下，鼠标上移时 delta.Y < 0；"抬头看"要求视线抬高，
            //       而 Forward.Z = -sin(Pitch)，所以 Pitch 必须**减小** → 取 +delta.Y。
            // 环绕：绕支点转，鼠标上移是"把相机抬高"（俯视更多），Pitch 应**增大**
            //       → 取 -delta.Y。这与飞行的垂直方向恰好相反，但两个手势各自
            //       都符合通行操作习惯（UE 的视角控制 / Blender 的转盘式环绕）。
            case DragMode.Fly:
                camera.Fly(-delta.X * 0.35, delta.Y * 0.35);
                Redraw();
                break;

            case DragMode.Orbit:
                camera.Orbit(-delta.X * 0.40, -delta.Y * 0.40);
                Redraw();
                break;

            case DragMode.Pan:
                camera.PanPixels(delta.X, delta.Y, viewport.Height);
                Redraw();
                break;

            case DragMode.Gizmo:
                UpdateGizmoDrag(ToDragLocal(position), viewport, camera);
                break;
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode == DragMode.Gizmo && _gizmoSession != null)
        {
            var changed = _gizmoSession.HasChanged;

            // 拖了但没实际改动（例如轴与视线近平行，或吸附后落回原位）不压撤销栈，
            // 否则用户会在撤销时遇到一堆"点了没反应"的空记录
            if (!changed && _dragUndoSnapshot != null)
                DiscardLastUndoIfUnchanged(_dragUndoSnapshot);

            _gizmoSession = null;
            _dragUndoSnapshot = null;
            _dragEcho = string.Empty;

            if (changed)
                EndChange();
            else
                Redraw();
        }

        _dragMode = DragMode.None;

        if (IsMouseCaptured)
            ReleaseMouseCapture();
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            _hasCursorWorld = false;
            Gizmo.HoverAxis = GizmoAxis.None;
            Redraw();
        }
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var steps = e.Delta / 120.0;
        var target = ResolveInteraction(e.GetPosition(this));

        if (_dragMode == DragMode.Fly || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // 飞行速度按倍数增减，并把结果夹在可用区间：太快会"一步飞出场景"，太慢则形同没动
            var factor = Math.Pow(1.25, steps);
            Scene.Camera.MoveSpeed = Math.Clamp(Scene.Camera.MoveSpeed * factor, 0.05, 500);

            _speedAdjusting = true;
            UpdateHint();
            Redraw();

            Notify($"飞行速度 {Scene.Camera.MoveSpeed.ToString("0.##", CultureInfo.InvariantCulture)}");
            return;
        }

        target.Camera.Zoom(steps);
        UpdateCursorWorld(target.Local, target.Viewport, target.Camera);
        Redraw();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_pendingPoints.Count > 0)
            {
                ClearPending();
                EndChange("已取消当前创建");
            }
            else if (SelectedObject != null)
            {
                SelectedObject = null;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && _pendingPoints.Count >= 3 && ActiveTool == GeometryTool3D.Polygon)
        {
            FinishPolygon();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete && SelectedObject != null)
        {
            DeleteSelected();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.Z:
                    Undo();
                    e.Handled = true;
                    return;

                case Key.Y:
                    Redo();
                    e.Handled = true;
                    return;

                case Key.D1:
                case Key.NumPad1:
                    Gizmo.Mode = GizmoMode.Translate;
                    UpdateHint();
                    Redraw();
                    e.Handled = true;
                    return;

                case Key.D2:
                case Key.NumPad2:
                    Gizmo.Mode = GizmoMode.Rotate;
                    UpdateHint();
                    Redraw();
                    e.Handled = true;
                    return;

                case Key.D3:
                case Key.NumPad3:
                    Gizmo.Mode = GizmoMode.Scale;
                    UpdateHint();
                    Redraw();
                    e.Handled = true;
                    return;
            }
        }

        if (IsMovementKey(e.Key) && _pressedKeys.Add(e.Key))
        {
            StartTimer();
            e.Handled = true;
        }
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (IsMovementKey(e.Key))
            _pressedKeys.Remove(e.Key);
    }

    private void ReleaseAllKeys()
    {
        _pressedKeys.Clear();
        StopTimer();
    }

    private static bool IsMovementKey(Key key) => key switch
    {
        Key.W or Key.A or Key.S or Key.D or Key.Q or Key.E => true,
        _ => false,
    };

    /// <summary>
    /// 只在确有按键时启动心跳。
    ///
    /// 与 2D 画布同样刻意避免"定时器常驻空转"：DispatcherTimer 被 Dispatcher 强引用，
    /// 让它一直跑就是在白占 UI 线程。
    /// </summary>
    private void StartTimer()
    {
        if (_disposed) return;

        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            _timer.Tick += OnTimerTick;
        }

        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer == null) return;

        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _timer = null;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            StopTimer();
            return;
        }

        if (_pressedKeys.Count == 0)
        {
            StopTimer();
            return;
        }

        // 速度随视角远近自动缩放：拉远时同样的按键应该移动得更远，
        // 否则远处的场景"怎么按都不动"。
        // 多视图下按**活动视图**的尺度算：各视图的缩放比例通常不同，
        // 用画布整体高度会让正交视图里的移动速度快得离谱
        var camera = ActiveCamera;
        var viewportHeight = _isMultiView && _activeView != null && !_activeView.Rect.IsEmpty
            ? _activeView.Rect.Height
            : ActualHeight;

        var step = camera.WorldUnitsPerPixel(viewportHeight) * FlyPixelsPerTick;

        var forward = 0.0;
        var right = 0.0;
        var up = 0.0;

        if (_pressedKeys.Contains(Key.W)) forward += step;
        if (_pressedKeys.Contains(Key.S)) forward -= step;
        if (_pressedKeys.Contains(Key.D)) right += step;
        if (_pressedKeys.Contains(Key.A)) right -= step;
        if (_pressedKeys.Contains(Key.E)) up += step;
        if (_pressedKeys.Contains(Key.Q)) up -= step;

        camera.MoveLocal(forward, right, up);
        Redraw();
    }

    // ===== 光标与悬停 =====

    private void UpdateCursorWorld(Point local, Size viewport, Camera3D camera)
    {
        // 当前视角在工作平面上没有可用交点时先换一个，否则预览与落点都会失灵
        EnsureWorkPlaneUsable(camera);

        // 先试吸附到已有点：命中时直接采用那个点的坐标，
        // 于是预览线会"吸"在点上，用户看得见自己将要连的是哪一个点
        _snappedPoint = FindSnapPoint(local, viewport, camera);

        if (_snappedPoint != null)
        {
            _cursorWorld = _snappedPoint.Position;
            _hasCursorWorld = true;
            Redraw();
            return;
        }

        if (Projection3D.TryPickWorkPlane(camera, viewport.ToCore(), local.ToCore(), Snap.WorkPlane,
                Snap.WorkPlaneOffset, out var hit))
        {
            _cursorWorld = Snap.SnapPosition(hit);
            _hasCursorWorld = true;
        }
        else
        {
            _hasCursorWorld = false;
        }

        Redraw();
    }

    /// <summary>
    /// 取指定画布坐标处可供吸附的已有点（没有则为 null）。
    ///
    /// <para>公开出来是因为"点击会连到哪个点"是交互的核心契约，
    /// 需要能被直接验证，而不是只能靠人眼看。</para>
    /// </summary>
    public GeoPoint3D? FindSnapPointAt(Point canvasPoint)
    {
        var target = ResolveInteraction(canvasPoint);
        return FindSnapPoint(target.Local, target.Viewport, target.Camera);
    }

    /// <summary>
    /// 找出光标附近可供吸附的已有点（屏幕空间最近的一个）。
    ///
    /// <para><b>为什么必须有点吸附</b>：不吸附的话，每画一条线段都会新建两个点 ——
    /// 正方体 12 条棱会变成 24 个互不相干的点，之后拖动某个顶点时棱不会跟着动，
    /// 图形立刻就散了。这正是平面几何里"丝滑连线"的关键，立体几何同样需要。</para>
    /// </summary>
    private GeoPoint3D? FindSnapPoint(Point local, Size viewport, Camera3D camera)
    {
        GeoPoint3D? best = null;
        var bestDistance = SnapToPointTolerance;

        foreach (var point in Scene.RenderableObjects().OfType<GeoPoint3D>())
        {
            // 在相机背后的点不参与吸附（否则会"吸"到看不见的地方）
            if (!Projection3D.TryWorldToScreen(camera, viewport.ToCore(), point.Position, out var screen,
                    out _))
                continue;

            var distance = TransformGizmo.Distance(local.ToCore(), screen);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = point;
            }
        }

        return best;
    }

    /// <summary>
    /// 取落点对应的点对象：优先**复用**吸附到的已有点，否则在工作平面上新建一个。
    ///
    /// <para>复用带来的是引用共享：线段与它两端的点是同一个对象，
    /// 因此之后拖动顶点，挂在它上面的所有线段会一起动 —— 与平面几何的语义一致。</para>
    /// </summary>
    private GeoPoint3D ResolveOrCreatePoint(Point3D world) =>
        _snappedPoint ?? AddPoint(world, registerChange: false);

    private void UpdateHover(Point local, Size viewport, Camera3D camera)
    {
        var origin = TryGetSelectedAnchor();
        if (!origin.HasValue)
        {
            if (Gizmo.HoverAxis != GizmoAxis.None)
            {
                Gizmo.HoverAxis = GizmoAxis.None;
                Redraw();
            }

            return;
        }

        var axis = Gizmo.HitTest(local.ToCore(), origin.Value, CreateContextFor(camera, viewport));

        if (axis != Gizmo.HoverAxis)
        {
            Gizmo.HoverAxis = axis;
            Redraw();
        }
    }

    // ===== 工具状态机 =====

    private void HandleToolClick(Point local, Size viewport, Camera3D camera)
    {
        EnsureWorkPlaneUsable(camera);

        if (!Projection3D.TryPickWorkPlane(camera, viewport.ToCore(), local.ToCore(), Snap.WorkPlane,
                Snap.WorkPlaneOffset, out var hit))
        {
            Notify("此处无法落点（射线与工作平面几乎平行），请换个视角或工作平面");
            return;
        }

        var world = Snap.SnapPosition(hit);

        switch (ActiveTool)
        {
            case GeometryTool3D.Point:
                BeginChange();
                var point = AddPoint(world);
                EndChange($"已添加点 {point.Label}");
                break;

            case GeometryTool3D.Segment:
            case GeometryTool3D.Line:
            case GeometryTool3D.Ray:
            case GeometryTool3D.Vector:
                HandleTwoPointTool(world);
                break;

            case GeometryTool3D.Polygon:
                BeginChange();
                _pendingPoints.Add(ResolveOrCreatePoint(world));
                // 多边形数量不定，撤销快照在每次加点时更新
                EndChange($"多边形已有 {_pendingPoints.Count} 个顶点（回车闭合）");
                break;

            case GeometryTool3D.Circle:
                HandleCircleClick(world);
                break;

            case GeometryTool3D.Sphere:
                HandleSphereClick(world);
                break;

            case GeometryTool3D.Cylinder:
                HandleCylinderClick(world);
                break;

            case GeometryTool3D.Cone:
                HandleConeClick(world);
                break;
        }
    }

    private void HandleTwoPointTool(Point3D world)
    {
        BeginChange();

        _pendingPoints.Add(ResolveOrCreatePoint(world));

        if (_pendingPoints.Count < 2)
        {
            EndChange($"{ToolDisplayName(ActiveTool)}：已定起点，请点击终点");
            return;
        }

        var start = _pendingPoints[0];
        var end = _pendingPoints[1];

        GeoObject3D created = ActiveTool switch
        {
            GeometryTool3D.Line => new GeoLine3D { Start = start, End = end },
            GeometryTool3D.Ray => new GeoRay3D { Start = start, End = end },
            GeometryTool3D.Vector => new GeoVector3D { Start = start, End = end },
            _ => new GeoSegment3D { Start = start, End = end },
        };

        Scene.Objects.Add(created);
        _pendingPoints.Clear();
        SelectedObject = created;

        EndChange($"已创建{ToolDisplayName(ActiveTool)}");
    }

    /// <summary>圆：第一次点击是圆心，第二次点击到圆心的距离是半径（半径在该点所在的工作平面内）。</summary>
    private void HandleCircleClick(Point3D world)
    {
        if (_pendingPoints.Count == 0)
        {
            BeginChange();
            _pendingPoints.Add(ResolveOrCreatePoint(world));
            EndChange("圆：已定圆心，请点击圆上一点确定半径");
            return;
        }

        var center = _pendingPoints[0];
        var radius = (world - center.Position).Length;

        if (radius < 1e-6)
        {
            Notify("半径为零，请点击离圆心更远的位置");
            return;
        }

        var circle = new GeoCircle3D
        {
            Center = center.Position,
            Normal = Projection3D.GetPlaneNormal(Snap.WorkPlane),
            Radius = radius,
        };

        Scene.Objects.Add(circle);
        _pendingPoints.Clear();
        SelectedObject = circle;

        EndChange($"已创建圆（半径 {SnapSettings.Format(radius)}）");
    }

    private void HandleSphereClick(Point3D world)
    {
        if (_pendingPoints.Count == 0)
        {
            BeginChange();
            _pendingPoints.Add(ResolveOrCreatePoint(world));
            EndChange("球：已定球心，请点击球面上一点确定半径");
            return;
        }

        var center = _pendingPoints[0];
        var radius = (world - center.Position).Length;

        if (radius < 1e-6)
        {
            Notify("半径为零，请点击离球心更远的位置");
            return;
        }

        var sphere = new GeoSphere3D { Center = center.Position, Radius = radius };

        Scene.Objects.Add(sphere);
        _pendingPoints.Clear();
        SelectedObject = sphere;

        EndChange($"已创建球（半径 {SnapSettings.Format(radius)}）");
    }

    /// <summary>圆柱：底面圆心 → 半径点 → 高度点（第三次点击的高度取沿轴向的投影）。</summary>
    private void HandleCylinderClick(Point3D world)
    {
        switch (_pendingPoints.Count)
        {
            case 0:
                BeginChange();
                _pendingPoints.Add(ResolveOrCreatePoint(world));
                EndChange("圆柱：已定底面圆心，请点击底面圆上一点");
                return;

            case 1:
            {
                var radius = (world - _pendingPoints[0].Position).Length;
                if (radius < 1e-6)
                {
                    Notify("半径为零，请点击离底面圆心更远的位置");
                    return;
                }

                _pendingPoints.Add(ResolveOrCreatePoint(world));
                EndChange($"圆柱：半径 {SnapSettings.Format(radius)}，请点击确定高");
                return;
            }

            default:
            {
                var baseCenter = _pendingPoints[0].Position;
                var rimPoint = _pendingPoints[1].Position;
                var radius = (rimPoint - baseCenter).Length;

                var axis = Projection3D.GetPlaneNormal(Snap.WorkPlane);
                var height = Math.Abs(Vector3D.DotProduct(world - baseCenter, axis));

                if (height < 1e-6)
                {
                    Notify("高为零，请点击离底面更远的位置");
                    return;
                }

                var cylinder = new GeoCylinder3D
                {
                    BaseCenter = baseCenter,
                    Radius = radius,
                    Height = height,
                    Axis = axis,
                };

                Scene.Objects.Add(cylinder);
                _pendingPoints.Clear();
                SelectedObject = cylinder;

                EndChange($"已创建圆柱（半径 {SnapSettings.Format(radius)}、高 {SnapSettings.Format(height)}）");
                return;
            }
        }
    }

    /// <summary>圆锥：底面圆心 → 半径点 → 顶点。</summary>
    private void HandleConeClick(Point3D world)
    {
        switch (_pendingPoints.Count)
        {
            case 0:
                BeginChange();
                _pendingPoints.Add(ResolveOrCreatePoint(world));
                EndChange("圆锥：已定底面圆心，请点击底面圆上一点");
                return;

            case 1:
            {
                var radius = (world - _pendingPoints[0].Position).Length;
                if (radius < 1e-6)
                {
                    Notify("半径为零，请点击离底面圆心更远的位置");
                    return;
                }

                _pendingPoints.Add(ResolveOrCreatePoint(world));
                EndChange($"圆锥：半径 {SnapSettings.Format(radius)}，请点击顶点");
                return;
            }

            default:
            {
                var baseCenter = _pendingPoints[0].Position;
                var rimPoint = _pendingPoints[1].Position;
                var radius = (rimPoint - baseCenter).Length;

                if ((world - baseCenter).Length < 1e-6)
                {
                    Notify("顶点与底面圆心重合，请点击别处");
                    return;
                }

                var cone = new GeoCone3D
                {
                    BaseCenter = baseCenter,
                    Radius = radius,
                    Apex = world,
                };

                Scene.Objects.Add(cone);
                _pendingPoints.Clear();
                SelectedObject = cone;

                EndChange($"已创建圆锥（半径 {SnapSettings.Format(radius)}）");
                return;
            }
        }
    }

    private void FinishPolygon()
    {
        if (_pendingPoints.Count < 3) return;

        var polygon = new GeoPolygon3D();
        polygon.Points.AddRange(_pendingPoints);

        BeginChange();
        Scene.Objects.Add(polygon);
        _pendingPoints.Clear();
        SelectedObject = polygon;

        EndChange($"已创建多边形（{polygon.Points.Count} 个顶点）");
    }

    /// <summary>新增一个具名点并加入场景。</summary>
    private GeoPoint3D AddPoint(Point3D position, bool registerChange = true)
    {
        if (registerChange) BeginChange();

        var point = new GeoPoint3D
        {
            Position = position,
            Label = NextPointName(),
        };

        Scene.Objects.Add(point);
        return point;
    }

    private void ClearPending() => _pendingPoints.Clear();

    /// <summary>
    /// 生成下一个点标签：A…Z、A1…Z1、A2…
    /// 与 2D 的习惯一致（用户看到点叫 A、B、C 才是熟悉的数学记号）。
    /// </summary>
    private string NextPointName()
    {
        var used = new HashSet<string>(
            Scene.Objects.OfType<GeoPoint3D>()
                .Select(p => p.Label)
                .Where(l => !string.IsNullOrEmpty(l))!,
            StringComparer.Ordinal);

        for (var round = 0; round < 1000; round++)
        {
            for (var i = 0; i < 26; i++)
            {
                var name = round == 0
                    ? ((char)('A' + i)).ToString()
                    : $"{(char)('A' + i)}{round}";

                if (!used.Contains(name)) return name;
            }
        }

        return $"P{used.Count + 1}";
    }

    // ===== 拾取 =====

    /// <summary>屏幕拾取对象。</summary>
    /// <param name="screenPoint">视口**局部**坐标（多视图下需先减去所在视图的左上角）。</param>
    /// <param name="viewport">所属视图的尺寸；省略时取整个画布（单视图）。</param>
    /// <param name="camera">所属视图的相机；省略时取场景相机（单视图）。</param>
    public bool TryPickObject(Point screenPoint, out GeoObject3D? picked,
        Size? viewport = null, Camera3D? camera = null)
    {
        picked = null;

        var ctx = CreateContextFor(camera ?? Scene.Camera, viewport ?? RenderSize);
        var bestPriority = double.MaxValue;

        foreach (var obj in Scene.RenderableObjects())
        {
            var primitives = new List<ScenePrimitive3D>();
            obj.Collect(ctx, primitives);

            var priority = PickPriority(primitives, ctx, screenPoint);

            if (priority <= PickTolerance && priority < bestPriority)
            {
                bestPriority = priority;
                picked = obj;
            }
        }

        return picked != null;
    }

    /// <summary>
    /// 计算点击到对象的距离，并带上"类型偏好"。
    ///
    /// 点比线优先（点很小、却常常正好压在线或面的中间，不加偏好就永远选不中点），
    /// 面则必须明显更近才肯选中（否则一个半透明曲面会把它后面的所有东西都挡住不让选）。
    /// </summary>
    private static double PickPriority(IEnumerable<ScenePrimitive3D> primitives, RenderContext3D ctx,
        Point screen)
    {
        var best = double.MaxValue;

        foreach (var primitive in primitives)
        {
            switch (primitive)
            {
                case MarkerPrimitive3D marker:
                {
                    if (Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, marker.Center,
                            out var center, out _))
                    {
                        var distance = TransformGizmo.Distance(screen.ToCore(), center)
                                       - marker.RadiusPixels - 6;

                        best = Math.Min(best, distance);
                    }

                    break;
                }

                case LinePrimitive3D line:
                {
                    var runs = ProjectRuns(line.Points, line.Closed, ctx, out _);

                    foreach (var run in runs)
                        best = Math.Min(best, TransformGizmo.DistanceToPolyline(screen.ToCore(), run, false));

                    break;
                }

                case FacePrimitive3D face:
                {
                    var runs = ProjectRuns(face.Vertices, true, ctx, out var centroidReached);

                    foreach (var run in runs)
                        best = Math.Min(best, TransformGizmo.DistanceToPolyline(screen.ToCore(), run, true));

                    if (centroidReached) best = Math.Min(best, best + 20);

                    break;
                }
            }
        }

        return best;
    }

    /// <summary>把世界折线投影成若干屏幕折线（跨越相机背后的部分被切开）。</summary>
    private static List<MathPaperGenerator.Core.Point[]> ProjectRuns(Point3D[] points, bool closed, RenderContext3D ctx,
        out bool allVisible)
    {
        var runs = new List<MathPaperGenerator.Core.Point[]>();
        var current = new List<MathPaperGenerator.Core.Point>();
        allVisible = true;

        var count = closed ? points.Length + 1 : points.Length;

        for (var i = 0; i < count; i++)
        {
            var world = points[i % points.Length];

            if (Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, world, out var screen, out _))
            {
                current.Add(screen);
            }
            else
            {
                allVisible = false;

                if (current.Count >= 2)
                    runs.Add(current.ToArray());

                current = new List<MathPaperGenerator.Core.Point>();
            }
        }

        if (current.Count >= 2)
            runs.Add(current.ToArray());

        return runs;
    }

    private static bool References(GeoObject3D obj, GeoPoint3D point) => obj switch
    {
        GeoSegment3D segment => ReferenceEquals(segment.Start, point) || ReferenceEquals(segment.End, point),
        GeoPolygon3D polygon => polygon.Points.Exists(p => ReferenceEquals(p, point)),
        _ => false,
    };

    // ===== 变换手柄拖动 =====

    private void UpdateGizmoDrag(Point local, Size viewport, Camera3D camera)
    {
        var session = _gizmoSession;
        var target = SelectedObject;

        if (session == null || target == null) return;

        if (!Gizmo.TryUpdate(session, local.ToCore(), CreateContextFor(camera, viewport), Snap, out var update))
        {
            // 轴几乎正对视线时不做更新（否则会乱跳）。不能只是"拖了没反应"——
            // 那样用户只会以为手柄坏了，这里明确说明原因和替代手段。
            if (session.Mode == GizmoMode.Translate)
            {
                _dragEcho = "该轴几乎正对视线，拖动会严重失真；请转动视角，或用右侧数值面板直接输入坐标";
                Redraw();
            }

            return;
        }

        switch (session.Mode)
        {
            case GizmoMode.Translate:
                MoveAnchor(target, update.Translation);
                _dragEcho = $"Δ = {SnapSettings.Format(update.DisplayValue)}";
                break;

            case GizmoMode.Rotate:
                RotateAround(target, session.Origin, session.AxisDirection, update.AngleDegrees);
                _dragEcho = $"∠ = {SnapSettings.Format(update.DisplayValue)}°";
                break;

            case GizmoMode.Scale:
                ScaleAround(target, session.Origin, update.ScaleFactor);
                _dragEcho = $"× = {SnapSettings.Format(update.DisplayValue)}";
                break;
        }

        Redraw();
    }

    /// <summary>拖动没产生实际改动时，把压入的撤销快照丢掉。</summary>
    private void DiscardLastUndoIfUnchanged(string snapshot)
    {
        if (_undoStack.Count == 0) return;
        if (_undoStack[^1] != snapshot) return;

        _undoStack.RemoveAt(_undoStack.Count - 1);
    }

    /// <summary>整体平移对象。</summary>
    private static void MoveAnchor(GeoObject3D obj, Vector3D delta)
    {
        switch (obj)
        {
            case GeoPoint3D point:
                point.Position += delta;
                break;

            case GeoSegment3D segment:
                segment.Start.Position += delta;
                segment.End.Position += delta;
                break;

            case GeoPolygon3D polygon:
                foreach (var p in polygon.Points)
                    p.Position += delta;
                break;

            case GeoCircle3D circle:
                circle.Center += delta;
                break;

            case GeoSphere3D sphere:
                sphere.Center += delta;
                break;

            case GeoCylinder3D cylinder:
                cylinder.BaseCenter += delta;
                break;

            case GeoCone3D cone:
                cone.BaseCenter += delta;
                cone.Apex += delta;
                break;

            case GeoMesh3D mesh:
                for (var i = 0; i < mesh.Vertices.Count; i++)
                    mesh.Vertices[i] += delta;
                break;

            case GeoCurve3D curve:
                for (var i = 0; i < curve.Points.Count; i++)
                    curve.Points[i] += delta;
                break;
        }
    }

    /// <summary>绕指定轴旋转对象（绕拖动开始时的对象位置转，避免旋转中心随拖动漂移）。</summary>
    private static void RotateAround(GeoObject3D obj, Point3D pivot, Vector3D axis, double degrees)
    {
        if (axis.LengthSquared < 1e-18) return;

        var rotation = new System.Windows.Media.Media3D.Matrix3D();
        rotation.Rotate(new Quaternion(axis.ToWpf(), degrees));

        void Apply(ref Point3D p) => p = pivot + rotation.Transform((p - pivot).ToWpf()).ToCore();

        switch (obj)
        {
            case GeoPoint3D point:
            {
                var p = point.Position;
                Apply(ref p);
                point.Position = p;
                break;
            }

            case GeoSegment3D segment:
            {
                var a = segment.Start.Position;
                var b = segment.End.Position;
                Apply(ref a);
                Apply(ref b);
                segment.Start.Position = a;
                segment.End.Position = b;
                break;
            }

            case GeoPolygon3D polygon:
                foreach (var p in polygon.Points)
                {
                    var value = p.Position;
                    Apply(ref value);
                    p.Position = value;
                }

                break;

            case GeoCircle3D circle:
            {
                var c = circle.Center;
                Apply(ref c);
                circle.Center = c;
                circle.Normal = rotation.Transform(circle.Normal.ToWpf()).ToCore();
                break;
            }

            case GeoSphere3D sphere:
            {
                var c = sphere.Center;
                Apply(ref c);
                sphere.Center = c;
                break;
            }

            case GeoCylinder3D cylinder:
            {
                var c = cylinder.BaseCenter;
                Apply(ref c);
                cylinder.BaseCenter = c;
                cylinder.Axis = rotation.Transform(cylinder.Axis.ToWpf()).ToCore();
                break;
            }

            case GeoCone3D cone:
            {
                var c = cone.BaseCenter;
                var a = cone.Apex;
                Apply(ref c);
                Apply(ref a);
                cone.BaseCenter = c;
                cone.Apex = a;
                break;
            }

            case GeoMesh3D mesh:
                for (var i = 0; i < mesh.Vertices.Count; i++)
                {
                    var v = mesh.Vertices[i];
                    Apply(ref v);
                    mesh.Vertices[i] = v;
                }

                break;

            case GeoCurve3D curve:
                for (var i = 0; i < curve.Points.Count; i++)
                {
                    var v = curve.Points[i];
                    Apply(ref v);
                    curve.Points[i] = v;
                }

                break;
        }
    }

    /// <summary>以支点为中心整体缩放（系数按增量施加，因此拖动过程是连续的）。</summary>
    private static void ScaleAround(GeoObject3D obj, Point3D pivot, double factor)
    {
        if (!double.IsFinite(factor) || Math.Abs(factor) < 1e-6) return;

        Point3D Scale(Point3D p) => pivot + (p - pivot) * factor;

        switch (obj)
        {
            case GeoPoint3D point:
                point.Position = Scale(point.Position);
                break;

            case GeoSegment3D segment:
                segment.Start.Position = Scale(segment.Start.Position);
                segment.End.Position = Scale(segment.End.Position);
                break;

            case GeoPolygon3D polygon:
                foreach (var p in polygon.Points)
                    p.Position = Scale(p.Position);

                break;

            case GeoCircle3D circle:
                circle.Center = Scale(circle.Center);
                circle.Radius *= factor;
                break;

            case GeoSphere3D sphere:
                sphere.Center = Scale(sphere.Center);
                sphere.Radius *= factor;
                break;

            case GeoCylinder3D cylinder:
                cylinder.BaseCenter = Scale(cylinder.BaseCenter);
                cylinder.Radius *= factor;
                cylinder.Height *= factor;
                break;

            case GeoCone3D cone:
                cone.BaseCenter = Scale(cone.BaseCenter);
                cone.Apex = Scale(cone.Apex);
                cone.Radius *= factor;
                break;

            case GeoMesh3D mesh:
                for (var i = 0; i < mesh.Vertices.Count; i++)
                    mesh.Vertices[i] = Scale(mesh.Vertices[i]);

                break;

            case GeoCurve3D curve:
                for (var i = 0; i < curve.Points.Count; i++)
                    curve.Points[i] = Scale(curve.Points[i]);

                break;
        }
    }

    private Point3D? TryGetSelectedAnchor() =>
        SelectedObject != null && TryGetAnchor(SelectedObject, out var anchor) ? anchor : null;

    /// <summary>取对象的"锚点"：手柄挂在这里，数值面板显示它。</summary>
    private static bool TryGetAnchor(GeoObject3D obj, out Point3D anchor)
    {
        anchor = default;
        var points = new List<Point3D>();
        GeoObject3D.CollectDefiningPoints(obj, points);

        if (points.Count == 0) return false;

        double x = 0, y = 0, z = 0;
        foreach (var p in points)
        {
            x += p.X;
            y += p.Y;
            z += p.Z;
        }

        anchor = new Point3D(x / points.Count, y / points.Count, z / points.Count);
        return true;
    }

    // 收集"定义点"的实现已下沉到模型层（GeoObject3D.CollectDefiningPoints）：
    // 自动取景需要在没有界面的情况下算包围盒，而"每种图元各自由哪些点定义"
    // 本就属于模型知识。这里不再保留副本，调用点会自动解析到模型层那份。

    // ===== 渲染 =====

    private RenderContext3D CreateContext() => CreateContextFor(Scene.Camera, RenderSize);

    /// <summary>按指定相机与视口创建上下文（多视图下每个视图各有自己的一份）。</summary>
    private RenderContext3D CreateContextFor(Camera3D camera, Size viewport) =>
        new(camera, viewport.ToCore(), Scene.Coord, ForegroundColor.ToCore());

    public void Redraw()
    {
        if (_disposed) return;

        try
        {
            _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        }
        catch
        {
            // 控件尚未挂到视觉树时取不到 DPI，用默认值即可
        }

        var width = RenderSize.Width;
        var height = RenderSize.Height;

        using var dc = _mainVisual.RenderOpen();

        dc.DrawRectangle(new SolidColorBrush(BackgroundColor), null, new Rect(0, 0, width, height));

        if (width <= 1 || height <= 1) return;

        if (_isMultiView && _views.Count > 0)
            RedrawMultiView(dc);
        else
            RedrawSingleView(dc);

        // 坐标轴指示器只在单视图里画：多视图下它会压在左上角那个视图上，
        // 而每个视图的相机还各不相同，一个指示器反而会误导
        if (!_isMultiView)
            DrawAxisIndicator(dc);

        if (width > 200 && height > 120)
            DrawHint(dc);
    }

    private void RedrawSingleView(DrawingContext dc)
    {
        var ctx = CreateContextFor(Scene.Camera, RenderSize);

        // 1. 场景本体（坐标系 + 深度排序后的几何）
        ScenePainter3D.Render(dc, Scene, ForegroundColor, RenderSize);

        // 2. 选中高亮：把选中对象重新发射一遍并改成高亮色，画在最上层。
        //    不直接改对象的 OverrideColor —— 那会把界面状态写进用户数据里
        DrawSelection(dc, ctx);

        // 3. 创建中的预览与吸附提示
        DrawPreview(dc, ctx);
        DrawSnapIndicator(dc, ctx);

        // 4. 变换手柄
        DrawGizmo(dc, ctx);
    }

    /// <summary>
    /// 四视图渲染：每个视图各自「裁剪到自己的格子 → 平移到该格子的左上角 → 用自己的相机渲染」。
    ///
    /// <para>用 <c>PushClip</c> / <c>PushTransform</c> 而不是给投影加一个"视口偏移"参数，
    /// 是为了让投影保持"输出以视口左上角为原点"这一条简单契约 ——
    /// 拾取用的是同一套投影，契约越简单，落点越不容易和绘制对不上。</para>
    /// </summary>
    private void RedrawMultiView(DrawingContext dc)
    {
        LayoutViews();

        foreach (var view in _views)
        {
            if (view.Rect.IsEmpty) continue;

            var ctx = CreateContextFor(view.Camera, view.Rect.Size);

            dc.PushClip(new RectangleGeometry(view.Rect));
            dc.PushTransform(new TranslateTransform(view.Rect.X, view.Rect.Y));

            ScenePainter3D.Render(dc, Scene, ForegroundColor, view.Rect.Size, view.Camera);

            // 选中高亮与手柄只在活动视图里画：四个视图都画手柄，
            // 用户会分不清该拖哪一个（而且拖哪一个的换算也不同）
            if (_activeView == null || ReferenceEquals(view, _activeView))
            {
                DrawSelection(dc, ctx);
                DrawPreview(dc, ctx);
                DrawSnapIndicator(dc, ctx);
                DrawGizmo(dc, ctx);
            }

            dc.Pop();
            dc.Pop();

            DrawViewFrame(dc, view);
        }
    }

    /// <summary>视图边框与标题（标注视角与投影方式）。</summary>
    private void DrawViewFrame(DrawingContext dc, ViewSlot view)
    {
        var isActive = ReferenceEquals(view, _activeView);
        var frameColor = isActive ? Color.FromRgb(0x5A, 0xA8, 0xFF) : Color.FromRgb(0x3A, 0x3A, 0x40);

        dc.DrawRectangle(null, new Pen(new SolidColorBrush(frameColor), isActive ? 1.6 : 1.0),
            Rect.Inflate(view.Rect, -1, -1));

        var text = FormatText($"{view.Label} · {(view.IsOrthographic ? "正交" : "透视")}", 11,
            new SolidColorBrush(isActive ? frameColor : Color.FromRgb(0x9A, 0x9A, 0xA4)));

        dc.DrawText(text, new Point(view.Rect.X + 8, view.Rect.Y + 6));
    }

    /// <summary>
    /// 选中反馈。
    ///
    /// <para><b>刻意不改变对象自身的颜色</b>，与平面几何的做法一致：选中只用
    /// "更粗的线 + 端点方块"表示。此前是把整条对象涂成高亮黄色，
    /// 用户会以为自己在画彩色线条 —— 而导出到文档里又是单色，两边看起来像两回事。</para>
    /// </summary>
    private void DrawSelection(DrawingContext dc, RenderContext3D ctx)
    {
        var target = SelectedObject;
        if (target == null) return;

        var primitives = new List<ScenePrimitive3D>();
        target.Collect(ctx, primitives);

        foreach (var primitive in primitives)
        {
            if (primitive is LinePrimitive3D line)
                line.Thickness = Math.Max(line.Thickness + 0.9, 2.1);
        }

        ScenePainter3D.RenderPrimitives(dc, primitives, ctx);

        DrawSelectionHandles(dc, ctx, target);
    }

    /// <summary>
    /// 选中手柄：在对象的定义点上画小方块。
    /// 与平面几何"选中点时画一个大圈"是同一个意思，只是立体几何用方块更易与图形区分。
    /// </summary>
    private void DrawSelectionHandles(DrawingContext dc, RenderContext3D ctx, GeoObject3D target)
    {
        var anchors = new List<Point3D>();
        GeoObject3D.CollectDefiningPoints(target, anchors);

        // 网格/曲线的定义点可能有几千个，全画出来会糊成一片；
        // 这种对象只用加粗的线表示选中即可
        if (anchors.Count == 0 || anchors.Count > MaxSelectionHandles) return;

        var brush = new SolidColorBrush(ctx.Foreground.ToWpf());
        brush.Freeze();

        const double half = 4;

        foreach (var anchor in anchors)
        {
            if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, anchor, out var screen, out _))
                continue;

            dc.DrawRectangle(brush, null,
                new Rect(screen.X - half, screen.Y - half, half * 2, half * 2));
        }
    }

    /// <summary>
    /// 吸附提示：光标吸到已有点上时，在该点外围画一个方框，明确"要连的是这一个点"。
    ///
    /// <para>没有这个反馈，用户无法判断当前是"要新建一个点"还是"要连到已有点"——
    /// 而这两者的结果差别很大（后者才享有引用共享）。</para>
    /// </summary>
    private void DrawSnapIndicator(DrawingContext dc, RenderContext3D ctx)
    {
        var snapped = _snappedPoint;
        if (snapped == null) return;

        if (!Projection3D.TryWorldToScreen(ctx.Camera, ctx.Viewport, snapped.Position, out var screen,
                out _))
            return;

        const double half = 7;

        var pen = new Pen(new SolidColorBrush(PreviewColor.ToWpf()), 1.6);
        pen.Freeze();

        dc.DrawRectangle(null, pen, new Rect(screen.X - half, screen.Y - half, half * 2, half * 2));
    }

    private void DrawPreview(DrawingContext dc, RenderContext3D ctx)
    {
        if (_pendingPoints.Count == 0 || !_hasCursorWorld) return;

        var previewColor = PreviewColor;
        var primitives = new List<ScenePrimitive3D>();

        var last = _pendingPoints[^1].Position;

        // 已有的边先画出来，用户才能看到多边形正在成形的样子
        if (_pendingPoints.Count >= 2)
        {
            var path = new List<Point3D>();
            foreach (var p in _pendingPoints)
                path.Add(p.Position);

            primitives.Add(new LinePrimitive3D
            {
                Points = path.ToArray(),
                Color = previewColor,
                Thickness = 1.6,
                DepthCue = false,
            });
        }

        primitives.Add(new LinePrimitive3D
        {
            Points = new[] { last, _cursorWorld },
            Color = previewColor,
            Thickness = 1.6,
            Style = GeoStrokeStyle.Dashed,
            DepthCue = false,
        });

        primitives.Add(new MarkerPrimitive3D
        {
            Center = _cursorWorld,
            RadiusPixels = 4,
            Color = previewColor,
        });

        ScenePainter3D.RenderPrimitives(dc, primitives, ctx);
    }

    private void DrawGizmo(DrawingContext dc, RenderContext3D ctx)
    {
        var origin = TryGetSelectedAnchor();
        if (!origin.HasValue) return;

        if (Gizmo.Mode == GizmoMode.Rotate)
        {
            foreach (var (axis, points) in Gizmo.BuildScreenRings(origin.Value, ctx))
            {
                var color = axis == Gizmo.HoverAxis ? TransformGizmo.HighlightColor
                    : TransformGizmo.AxisColor(axis);

                var pen = new Pen(new SolidColorBrush(color.ToWpf()), axis == Gizmo.HoverAxis ? 2.4 : 1.6);

                for (var i = 0; i < points.Length; i++)
                {
                    var a = points[i];
                    var b = points[(i + 1) % points.Length];
                    dc.DrawLine(pen, a.ToWpf(), b.ToWpf());
                }
            }

            return;
        }

        foreach (var axisLine in Gizmo.BuildScreenAxes(origin.Value, ctx))
        {
            var highlighted = axisLine.Axis == Gizmo.HoverAxis;
            var color = highlighted ? TransformGizmo.HighlightColor
                : TransformGizmo.AxisColor(axisLine.Axis);

            var brush = new SolidColorBrush(color.ToWpf());
            var pen = new Pen(brush, highlighted ? 3.0 : 2.0);

            dc.DrawLine(pen, axisLine.Origin.ToWpf(), axisLine.Tip.ToWpf());

            if (Gizmo.Mode == GizmoMode.Scale)
            {
                const double half = 4.5;
                dc.DrawRectangle(brush, null, new Rect(
                    axisLine.Tip.X - half, axisLine.Tip.Y - half, half * 2, half * 2));
            }
            else
            {
                DrawArrowHead(dc, brush, axisLine.Origin.ToWpf(), axisLine.Tip.ToWpf());
            }
        }
    }

    private static void DrawArrowHead(DrawingContext dc, Brush brush, Point from, Point tip)
    {
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);

        if (length < 1e-6) return;

        var ux = dx / length;
        var uy = dy / length;

        const double head = 9;
        const double halfWidth = 4;

        var backX = tip.X - ux * head;
        var backY = tip.Y - uy * head;

        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            gc.BeginFigure(tip, true, true);
            gc.LineTo(new Point(backX - uy * halfWidth, backY + ux * halfWidth), true, false);
            gc.LineTo(new Point(backX + uy * halfWidth, backY - ux * halfWidth), true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    /// <summary>
    /// 左上角的坐标轴指示器：把三条世界轴投影到当前相机的"右/上"基上。
    ///
    /// 不做透视缩放——指示器表达的是**方向**，不是距离。这样它在任何视角下都稳定可读。
    /// </summary>
    private void DrawAxisIndicator(DrawingContext dc)
    {
        const double centerX = 52;
        const double centerY = 52;
        const double length = 30;

        var camera = Scene.Camera;
        var origin = new Point(centerX, centerY);

        var axes = new (string Name, Vector3D Direction, Color Color)[]
        {
            ("X", new Vector3D(1, 0, 0), Color.FromRgb(0xF0, 0x62, 0x62)),
            ("Y", new Vector3D(0, 1, 0), Color.FromRgb(0x7C, 0xD8, 0x5A)),
            ("Z", new Vector3D(0, 0, 1), Color.FromRgb(0x5A, 0xA8, 0xFF)),
        };

        foreach (var (name, direction, color) in axes)
        {
            // 屏幕 y 向下，而相机 Up 对应屏幕上方，因此纵向分量要取负
            var sx = Vector3D.DotProduct(direction, camera.Right) * length;
            var sy = -Vector3D.DotProduct(direction, camera.Up) * length;

            var tip = new Point(centerX + sx, centerY + sy);

            var brush = new SolidColorBrush(color);
            dc.DrawLine(new Pen(brush, 1.8), origin, tip);

            var text = FormatText(name, 11, brush);
            dc.DrawText(text, new Point(tip.X + sx * 0.12 - 3, tip.Y + sy * 0.12 - 8));
        }

        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)), 1),
            origin, 3, 3);
    }

    private void DrawHint(DrawingContext dc)
    {
        var lines = new List<string>();

        if (!string.IsNullOrEmpty(_dragEcho))
            lines.Add(_dragEcho);
        else if (!string.IsNullOrEmpty(HintText))
            lines.Add(HintText);

        if (_speedAdjusting)
            lines.Add($"飞行速度 {Scene.Camera.MoveSpeed.ToString("0.##", CultureInfo.InvariantCulture)}（Ctrl+滚轮调整）");

        if (lines.Count == 0) return;

        var brush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xD0));
        var y = RenderSize.Height - 30;

        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var text = FormatText(lines[i], 12, brush);
            dc.DrawText(text, new Point(12, y));
            y -= 17;
        }
    }

    private FormattedText FormatText(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _typeface, size, brush,
            _pixelsPerDip);

    // ===== 提示与通知 =====

    private void UpdateHint()
    {
        if (_pendingPoints.Count > 0)
        {
            HintText = ActiveTool switch
            {
                GeometryTool3D.Polygon => $"多边形：{_pendingPoints.Count} 个顶点，回车闭合，Esc 取消",
                GeometryTool3D.Circle or GeometryTool3D.Sphere => $"{ToolDisplayName(ActiveTool)}：请点击确定半径",
                GeometryTool3D.Cylinder or GeometryTool3D.Cone => $"{ToolDisplayName(ActiveTool)}：已 {_pendingPoints.Count} 步，请继续点击",
                _ => $"{ToolDisplayName(ActiveTool)}：请点击终点",
            };

            return;
        }

        var prefix = _isMultiView
            ? $"[四视图 · 活动：{ActiveViewPreset switch
            {
                ViewPreset.Top => "顶视",
                ViewPreset.Front => "前视",
                ViewPreset.Side => "侧视",
                _ => "透视",
            }}] "
            : string.Empty;

        HintText = ActiveTool == GeometryTool3D.Select
            ? prefix + "选择：点击对象可选中，拖动三轴手柄可精确移动（Ctrl+1/2/3 切换平移/旋转/缩放）；"
              + "线段不遮挡面（不做隐藏线消除）是已知限制"
            : prefix + $"{ToolDisplayName(ActiveTool)}：在工作平面上点击落点（{Snap.Describe()}）；"
              + "靠近已有点会自动吸附并复用它，因此相邻图元共享同一个点";
    }

    private void Notify(string message)
    {
        UpdateHint();
        StatusChanged?.Invoke(this, message);
    }

    /// <summary>工具的中文名（工具栏、提示、状态栏共用，避免多处写法不一致）。</summary>
    public static string ToolDisplayName(GeometryTool3D tool) => tool switch
    {
        GeometryTool3D.Select => "选择",
        GeometryTool3D.Point => "点",
        GeometryTool3D.Segment => "线段",
        GeometryTool3D.Line => "直线",
        GeometryTool3D.Ray => "射线",
        GeometryTool3D.Vector => "向量",
        GeometryTool3D.Polygon => "多边形",
        GeometryTool3D.Circle => "圆",
        GeometryTool3D.Sphere => "球",
        GeometryTool3D.Cylinder => "圆柱",
        GeometryTool3D.Cone => "圆锥",
        _ => "未知",
    };
}
