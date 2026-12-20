using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 3D 几何编辑器窗口。
///
/// <para><b>对外契约与 2D 编辑器保持一致</b>（<see cref="ResultImage"/> + <see cref="ResultWidth"/>
/// + <see cref="GetEditData"/> + <see cref="LoadEditData"/>），这样它能直接接入既有的
/// 插入链路，而插入链路本身不需要为 3D 分叉。</para>
///
/// <para><b>导出配色用黑色</b>：3D 视口是深色底，但最终要去的是白底试卷。
/// 若沿用视口前景色（浅灰），插进文档后几乎看不见。</para>
/// </summary>
public partial class GeometryEditor3DWindow : Window
{
    /// <summary>导出 3D 图时使用的离屏视口尺寸（决定取景范围，与矢量输出无关）。</summary>
    private static readonly Size ExportViewport = new(900, 640);

    /// <summary>结果矢量图（黑色前景，可直接嵌入文档）。</summary>
    public DrawingImage? ResultImage { get; private set; }

    /// <summary>文档中的建议显示宽度。</summary>
    public double ResultWidth { get; private set; } = 500;

    private ToggleButton? _currentToolButton;

    /// <summary>双向同步控件时置位，避免 TextChanged/SelectionChanged 互相触发的重入。</summary>
    private bool _syncing;

    /// <summary>
    /// 界面是否已完成初始化。
    ///
    /// <para><b>这个标志挡掉的是一类固定陷阱</b>：XAML 里给控件写初始值
    /// （<c>SelectedIndex="0"</c>、<c>Text="1"</c>）时，赋值会**立即**触发
    /// <c>SelectionChanged</c> / <c>TextChanged</c> —— 而此刻 <c>InitializeComponent()</c> 还没返回。
    /// XAML 解析器是按**文档顺序**逐个赋值具名字段的，因此排在后面的控件（本窗口的 <c>Canvas</c>
    /// 是 DockPanel 的最后一个子元素、状态栏也在其后）此时仍是 <c>null</c>。
    /// 处理器只要碰到它们，窗口就会在**刚打开时**抛 NullReferenceException。</para>
    ///
    /// <para>它曾真实发生过：<c>CmbPlane</c> 的 <c>SelectedIndex="0"</c> 在初始化期间回调，
    /// 第 234 行的 <c>Canvas.Snap</c> 直接空引用，表现为"点 3D 按钮就崩"。
    /// 同样的地雷还有 4 处（两个步长输入框各有两份），只是排在后面尚未被触发。</para>
    ///
    /// <para>真正的初始同步由 <see cref="OnLoaded"/> 里的 <see cref="SyncControlsFromModel"/> 显式完成，
    /// 因此挡掉初始化期间的回调不会丢任何状态。</para>
    /// </summary>
    private bool _uiReady;

    public GeometryEditor3DWindow()
    {
        InitializeComponent();

        // 必须放在 InitializeComponent 之后：在它返回之前，XAML 触发的事件回调
        // 看到的具名字段可能还是 null（见 _uiReady 的说明）
        _uiReady = true;

        Canvas.SceneChanged += (_, _) =>
        {
            // 先剔除已经不在场景里的函数（清空、撤销、重做都会让它们消失），
            // 否则列表会留下已经删掉的条目，用户点"删除"时删了个空气
            PruneFunctions();
            RefreshObjectList();
            RefreshFuncList();
        };
        Canvas.SelectionChanged += (_, _) => RefreshSelection();
        Canvas.StatusChanged += (_, message) => SetStatus(message);
        Canvas.ToolChanged += (_, _) => UpdateStatusHint();

        // 视口切到正交视图时会自动换工作平面，下拉框必须跟着走，
        // 否则界面显示的平面与实际生效的不是同一个
        Canvas.WorkPlaneChanged += (_, _) =>
        {
            _syncing = true;

            CmbPlane.SelectedIndex = Canvas.Snap.WorkPlane switch
            {
                WorkPlane.XZ => 1,
                WorkPlane.YZ => 2,
                _ => 0,
            };

            _syncing = false;

            UpdateStatusHint();
        };

        Loaded += OnLoaded;

        // 视口持有 16ms 定时器（仅在按键时启动）；窗口关闭必须释放，
        // 否则 DispatcherTimer 会连同控件一起被 Dispatcher 长期持有
        Closed += (_, _) => Canvas.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _currentToolButton = ToolSelect;

        SyncControlsFromModel();
        RefreshObjectList();
        RefreshFuncList();
        RefreshSelection();
        UpdateStatusHint();

        Canvas.Redraw();
        _ = Canvas.Focus();
    }

    /// <summary>把模型（吸附设置、坐标系）的当前值同步到控件，避免两侧初始值不一致。</summary>
    private void SyncControlsFromModel()
    {
        _syncing = true;

        TxtSnapStep.Text = SnapSettings.Format(Canvas.Snap.PositionStep);
        TxtSnapStep2.Text = TxtSnapStep.Text;
        TxtAngleStep.Text = SnapSettings.Format(Canvas.Snap.AngleStepDegrees);
        TxtAngleStep2.Text = TxtAngleStep.Text;

        TglSnap.IsChecked = Canvas.Snap.PositionSnapEnabled;
        TglAngleSnap.IsChecked = Canvas.Snap.AngleSnapEnabled;
        ChkSnapScale.IsChecked = Canvas.Snap.ScaleSnapEnabled;

        var coord = Canvas.Scene.Coord;
        TxtXMin.Text = SnapSettings.Format(coord.XMin);
        TxtXMax.Text = SnapSettings.Format(coord.XMax);
        TxtYMin.Text = SnapSettings.Format(coord.YMin);
        TxtYMax.Text = SnapSettings.Format(coord.YMax);
        TxtZMin.Text = SnapSettings.Format(coord.ZMin);
        TxtZMax.Text = SnapSettings.Format(coord.ZMax);
        TxtTickInterval.Text = SnapSettings.Format(coord.TickInterval);

        ChkEnableCoord.IsChecked = coord.Enabled;
        ChkShowAxes.IsChecked = coord.ShowAxes;
        ChkGridXY.IsChecked = coord.ShowGridXY;
        ChkGridXZ.IsChecked = coord.ShowGridXZ;
        ChkGridYZ.IsChecked = coord.ShowGridYZ;
        ChkTickLabels.IsChecked = coord.ShowTickLabels;
        ChkShowAllTicks.IsChecked = coord.ShowAllTicks;

        TglOrtho.IsChecked = Canvas.Scene.Camera.IsOrthographic;

        _syncing = false;
    }

    // ===== 工具与手柄 =====

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button) return;

        foreach (var other in new[]
                 {
                     ToolSelect, ToolPoint, ToolSegment, ToolLine, ToolRay, ToolVector,
                     ToolPolygon, ToolCircle, ToolSphere, ToolCylinder, ToolCone,
                 })
        {
            other.IsChecked = ReferenceEquals(other, button);
        }

        _currentToolButton = button;
        Canvas.ActiveTool = ToolFromName(button.Name);

        SetStatus($"当前工具：{GeometryCanvas3D.ToolDisplayName(Canvas.ActiveTool)}");
        _ = Canvas.Focus();
    }

    private static GeometryTool3D ToolFromName(string name) => name switch
    {
        "ToolPoint" => GeometryTool3D.Point,
        "ToolSegment" => GeometryTool3D.Segment,
        "ToolLine" => GeometryTool3D.Line,
        "ToolRay" => GeometryTool3D.Ray,
        "ToolVector" => GeometryTool3D.Vector,
        "ToolPolygon" => GeometryTool3D.Polygon,
        "ToolCircle" => GeometryTool3D.Circle,
        "ToolSphere" => GeometryTool3D.Sphere,
        "ToolCylinder" => GeometryTool3D.Cylinder,
        "ToolCone" => GeometryTool3D.Cone,
        _ => GeometryTool3D.Select,
    };

    private void GizmoMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button) return;

        GizmoTranslate.IsChecked = ReferenceEquals(button, GizmoTranslate);
        GizmoRotate.IsChecked = ReferenceEquals(button, GizmoRotate);
        GizmoScale.IsChecked = ReferenceEquals(button, GizmoScale);

        Canvas.Gizmo.Mode = ReferenceEquals(button, GizmoRotate) ? GizmoMode.Rotate
            : ReferenceEquals(button, GizmoScale) ? GizmoMode.Scale
            : GizmoMode.Translate;

        SetStatus($"变换手柄：{Canvas.Gizmo.Mode switch
        {
            GizmoMode.Rotate => "旋转",
            GizmoMode.Scale => "缩放",
            _ => "平移",
        }}");

        Canvas.Redraw();
        _ = Canvas.Focus();
    }

    // ===== 视角 =====

    private void BtnViewPersp_Click(object sender, RoutedEventArgs e) => ApplyPreset(ViewPreset.Perspective);

    private void BtnViewTop_Click(object sender, RoutedEventArgs e) => ApplyPreset(ViewPreset.Top);

    private void BtnViewFront_Click(object sender, RoutedEventArgs e) => ApplyPreset(ViewPreset.Front);

    private void BtnViewSide_Click(object sender, RoutedEventArgs e) => ApplyPreset(ViewPreset.Side);

    private void ApplyPreset(ViewPreset preset)
    {
        Canvas.Scene.Camera.ApplyPreset(preset);

        _syncing = true;
        TglOrtho.IsChecked = Canvas.Scene.Camera.IsOrthographic;
        _syncing = false;

        Canvas.Redraw();
        SetStatus($"已切换到{preset switch
        {
            ViewPreset.Top => "顶视图",
            ViewPreset.Front => "前视图",
            ViewPreset.Side => "侧视图",
            _ => "透视图",
        }}");
    }

    private void TglOrtho_Click(object sender, RoutedEventArgs e)
    {
        // Click 只在用户操作时触发，理论上不会在初始化期间回调；
        // 但同一控件一旦改成 Checked="..." 绑定就会，因此统一加上这道守卫
        if (!_uiReady) return;

        // 走 SetOrthographic 而不是直接赋值：它会同时换算取景尺度，
        // 否则切换模式时画面会突然放大/缩小（表现为"图形显示不全"）
        Canvas.Scene.Camera.SetOrthographic(TglOrtho.IsChecked == true);
        Canvas.Redraw();

        SetStatus(Canvas.Scene.Camera.IsOrthographic
            ? "正交投影：无透视畸变，适合按坐标严谨作图"
            : "透视投影：更接近肉眼观感");
    }

    /// <summary>
    /// 切换四视图布局。
    ///
    /// <para>多视图下"预设视角"与"正交"按钮会被禁用：它们作用于**单个**视图，
    /// 而四视图里每个视图的视角是固定的（透视 + 顶 + 前 + 侧）。
    /// 若不禁用，用户点"顶"会期待整个画布变成顶视，实际却毫无变化。</para>
    /// </summary>
    private void TglMultiView_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;

        Canvas.IsMultiView = TglMultiView.IsChecked == true;

        BtnViewPersp.IsEnabled = !Canvas.IsMultiView;
        BtnViewTop.IsEnabled = !Canvas.IsMultiView;
        BtnViewFront.IsEnabled = !Canvas.IsMultiView;
        BtnViewSide.IsEnabled = !Canvas.IsMultiView;
        TglOrtho.IsEnabled = !Canvas.IsMultiView;

        UpdateStatusHint();

        SetStatus(Canvas.IsMultiView
            ? "四视图：透视 + 顶 + 前 + 侧并列共享同一场景，任一视图内编辑其余视图同步刷新；"
              + "正交视图不支持环绕与飞行（会破坏它与坐标轴的对应关系）"
            : "已切换回单视图");

        Canvas.Redraw();
        _ = Canvas.Focus();
    }

    // ===== 吸附与工作平面 =====

    private void CmbPlane_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 初始化期间 XAML 的 SelectedIndex="0" 就会回调到这里，此时 Canvas 还是 null
        if (!_uiReady || _syncing) return;
        if (CmbPlane.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;

        Canvas.Snap.WorkPlane = tag switch
        {
            "XZ" => WorkPlane.XZ,
            "YZ" => WorkPlane.YZ,
            _ => WorkPlane.XY,
        };

        UpdateStatusHint();
        SetStatus($"工作平面：{SnapSettings.PlaneDisplayName(Canvas.Snap.WorkPlane)}");
        Canvas.Redraw();
    }

    private void Snap_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;

        Canvas.Snap.PositionSnapEnabled = TglSnap.IsChecked == true;
        Canvas.Snap.AngleSnapEnabled = TglAngleSnap.IsChecked == true;

        UpdateStatusHint();
        Canvas.Redraw();
    }

    private void SnapExtra_Click(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;

        Canvas.Snap.ScaleSnapEnabled = ChkSnapScale.IsChecked == true;
        UpdateStatusHint();
    }

    /// <summary>工具栏上的两个步长输入框。</summary>
    private void SnapStep_Changed(object sender, TextChangedEventArgs e)
    {
        // XAML 里的 Text="1" 会在初始化期间回调到这里，此时 Canvas 还是 null
        if (!_uiReady || _syncing) return;

        ApplySnapSteps(TxtSnapStep.Text, TxtAngleStep.Text);
    }

    /// <summary>右侧面板上的两个步长输入框。</summary>
    private void SnapStep2_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady || _syncing) return;

        ApplySnapSteps(TxtSnapStep2.Text, TxtAngleStep2.Text);
    }

    /// <summary>
    /// 应用步长值，并把另一处输入框同步过去。
    ///
    /// 工具栏与面板各有一份输入框（贴近用户当前视线的位置），必须保持同步，
    /// 否则"我明明改了步长"和"实际吸附没变"会同时成立。
    /// </summary>
    private void ApplySnapSteps(string positionText, string angleText)
    {
        var position = ParsePositive(positionText, Canvas.Snap.PositionStep);
        var angle = ParsePositive(angleText, Canvas.Snap.AngleStepDegrees);

        Canvas.Snap.PositionStep = position;
        Canvas.Snap.AngleStepDegrees = angle;

        _syncing = true;

        var positionFormatted = SnapSettings.Format(position);
        var angleFormatted = SnapSettings.Format(angle);

        TxtSnapStep.Text = positionFormatted;
        TxtSnapStep2.Text = positionFormatted;
        TxtAngleStep.Text = angleFormatted;
        TxtAngleStep2.Text = angleFormatted;

        _syncing = false;

        UpdateStatusHint();
        Canvas.Redraw();
    }

    /// <summary>解析正数输入；非法值回退到当前值（不弹窗，输入过程中会频繁触发）。</summary>
    private static double ParsePositive(string text, double fallback)
    {
        if (!double.TryParse(text, out var value)) return fallback;
        if (!double.IsFinite(value) || value <= 0) return fallback;

        return value;
    }

    // ===== 坐标系 =====

    private void Coord_Changed(object sender, RoutedEventArgs e)
    {
        // 原先只靠 "Canvas == null" 侥幸挡住初始化期间的回调，
        // 但那只在 Canvas 恰好排在所有输入控件之后时才成立 —— 依赖声明顺序的防御不可靠
        if (!_uiReady || _syncing) return;

        var coord = Canvas.Scene.Coord;

        coord.XMin = ParseOr(TxtXMin.Text, coord.XMin);
        coord.XMax = ParseOr(TxtXMax.Text, coord.XMax);
        coord.YMin = ParseOr(TxtYMin.Text, coord.YMin);
        coord.YMax = ParseOr(TxtYMax.Text, coord.YMax);
        coord.ZMin = ParseOr(TxtZMin.Text, coord.ZMin);
        coord.ZMax = ParseOr(TxtZMax.Text, coord.ZMax);
        coord.TickInterval = ParsePositive(TxtTickInterval.Text, coord.TickInterval);

        coord.Enabled = ChkEnableCoord.IsChecked == true;
        coord.ShowAxes = ChkShowAxes.IsChecked == true;
        coord.ShowGridXY = ChkGridXY.IsChecked == true;
        coord.ShowGridXZ = ChkGridXZ.IsChecked == true;
        coord.ShowGridYZ = ChkGridYZ.IsChecked == true;
        coord.ShowTickLabels = ChkTickLabels.IsChecked == true;
        coord.ShowAllTicks = ChkShowAllTicks.IsChecked == true;

        Canvas.Redraw();
    }

    private static double ParseOr(string text, double fallback) =>
        double.TryParse(text, out var value) && double.IsFinite(value) ? value : fallback;

    // ===== 对象列表与选中 =====

    private void RefreshObjectList()
    {
        _syncing = true;

        var selected = Canvas.SelectedObject;
        ObjectList.Items.Clear();

        foreach (var obj in Canvas.Scene.Objects)
        {
            var item = new ListBoxItem
            {
                Content = DescribeObject(obj),
                Tag = obj,
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
                Opacity = obj.IsVisible ? 1.0 : 0.45,
            };

            ObjectList.Items.Add(item);

            if (ReferenceEquals(obj, selected))
                ObjectList.SelectedItem = item;
        }

        _syncing = false;
    }

    private void ObjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 第 6 处同型地雷（由 XamlInitializationSafetyTests 揪出）：
        // 这个处理器同样直接访问 Canvas，而 SelectionChanged 属于初始化期可触发的事件。
        if (!_uiReady || _syncing) return;

        if (ObjectList.SelectedItem is ListBoxItem { Tag: GeoObject3D obj })
            Canvas.SelectObject(obj);
    }

    private void RefreshSelection()
    {
        _syncing = true;

        var selected = Canvas.SelectedObject;

        if (selected == null)
        {
            TxtPosX.Text = string.Empty;
            TxtPosY.Text = string.Empty;
            TxtPosZ.Text = string.Empty;
            TxtSelInfo.Text = "未选中对象";
            BtnApplyPos.IsEnabled = false;
        }
        else
        {
            if (Canvas.TryGetSelectedPosition(out var position))
            {
                TxtPosX.Text = SnapSettings.Format(position.X);
                TxtPosY.Text = SnapSettings.Format(position.Y);
                TxtPosZ.Text = SnapSettings.Format(position.Z);
            }

            TxtSelInfo.Text = $"{DescribeObject(selected)}（拖动手柄或键入坐标）";
            BtnApplyPos.IsEnabled = true;
        }

        _syncing = false;

        // 列表高亮跟随视口选中（两个入口指向同一个选中状态）
        foreach (ListBoxItem item in ObjectList.Items)
        {
            if (ReferenceEquals(item.Tag, selected))
            {
                ObjectList.SelectedItem = item;
                break;
            }
        }
    }

    private void BtnApplyPos_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.SelectedObject == null)
        {
            SetStatus("请先在视口中选中一个对象");
            return;
        }

        if (!TryParsePoint(TxtPosX.Text, TxtPosY.Text, TxtPosZ.Text, out var position))
        {
            SetStatus("坐标需要三个有效数字（X、Y、Z）");
            return;
        }

        Canvas.SetSelectedPosition(position);
    }

    private static bool TryParsePoint(string x, string y, string z, out Point3D point)
    {
        point = default;

        if (!double.TryParse(x, out var px) ||
            !double.TryParse(y, out var py) ||
            !double.TryParse(z, out var pz))
            return false;

        if (!double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(pz))
            return false;

        point = new Point3D(px, py, pz);
        return true;
    }

    /// <summary>对象在列表里的显示名。</summary>
    private static string DescribeObject(GeoObject3D obj)
    {
        static string Name(GeoObject3D o) => string.IsNullOrEmpty(o.Label) ? "?" : o.Label!;

        return obj switch
        {
            GeoPoint3D p =>
                $"点 {Name(p)} ({SnapSettings.Format(p.Position.X)}, {SnapSettings.Format(p.Position.Y)}, {SnapSettings.Format(p.Position.Z)})",
            GeoVector3D v => $"向量 {Name(v.Start)}-{Name(v.End)}",
            GeoLine3D l => $"直线 {Name(l.Start)}-{Name(l.End)}",
            GeoRay3D r => $"射线 {Name(r.Start)}-{Name(r.End)}",
            GeoSegment3D s => $"线段 {Name(s.Start)}-{Name(s.End)}",
            GeoPolygon3D poly => $"多边形（{poly.Points.Count} 个顶点）",
            GeoCircle3D c => $"圆（半径 {SnapSettings.Format(c.Radius)}）",
            GeoSphere3D sp => $"球（半径 {SnapSettings.Format(sp.Radius)}）",
            GeoCylinder3D cy =>
                $"圆柱（半径 {SnapSettings.Format(cy.Radius)}、高 {SnapSettings.Format(cy.Height)}）",
            GeoCone3D co => $"圆锥（半径 {SnapSettings.Format(co.Radius)}）",
            GeoMesh3D mesh => $"网格曲面（{mesh.Vertices.Count} 顶点 / {mesh.Indices.Count / 3} 面）",
            GeoCurve3D curve => $"曲线（{curve.Points.Count} 点）",
            _ => obj.GetType().Name,
        };
    }

    // ===== 函数与曲面 =====

    /// <summary>
    /// 已添加的函数/曲面：函数定义 + 构建出的场景对象。
    ///
    /// <para>记下构建结果是必要的：删除时要精确移除场景里对应的那个网格/曲线，
    /// 而函数定义本身只是"要画什么"，并不持有绘制结果。</para>
    /// </summary>
    private readonly List<(FuncDef3D Def, GeoObject3D? Built)> _functions = new();

    /// <summary>
    /// 添加函数或曲面。
    ///
    /// <para>直接复用 3D 脚本解析器，而不是在界面层再写一套表达式解析：
    /// 面板与脚本两条入口必须能画出完全一样的东西，共用解析器是唯一能保证这一点的做法
    /// （多写一套就一定会慢慢分叉）。</para>
    /// </summary>
    private void BtnAddFunc3D_Click(object sender, RoutedEventArgs e)
    {
        var script = TxtFuncInput.Text.Trim();

        if (script.Length == 0)
        {
            SetStatus("请先输入一行 3D 脚本，例如 f z=x^2+y^2");
            return;
        }

        var parser = new GeoScriptParser3D();
        var (objects, coord, functions, errors) = parser.Parse(script);

        if (errors.Count > 0)
        {
            // 只报第一条：用户输入的是一行，第一条通常就是根因
            SetStatus($"解析失败：{errors[0]}");
            return;
        }

        if (functions.Count == 0 && objects.Count == 0)
        {
            SetStatus("这一行没有产生任何图形，请检查表达式");
            return;
        }

        var built = Scene3DBuilder.Build(objects, coord, functions);

        if (!built.HasObjects)
        {
            SetStatus($"{built.Notes.FirstOrDefault() ?? "没有可绘制的图形"}");
            return;
        }

        var all = built.Scene.Objects.ToList();

        // 记录函数定义与其构建结果（构建结果排在传入对象之后，顺序与 Scene3DBuilder 一致）
        var builtFromFunctions = all.Skip(objects.Count).ToList();

        for (var i = 0; i < functions.Count; i++)
            _functions.Add((functions[i], i < builtFromFunctions.Count ? builtFromFunctions[i] : null));

        Canvas.AddObjects(all);

        // 曲面被跳过若干区域或达到面数上限这类"结果不完整"必须说出来
        if (built.Notes.Count > 0)
            SetStatus($"已添加 {all.Count} 个图形，但{built.Notes[0]}");
        else
            SetStatus($"已添加 {all.Count} 个图形");

        TxtFuncInput.Clear();
    }

    private void BtnDelFunc3D_Click(object sender, RoutedEventArgs e)
    {
        var index = FuncList.SelectedIndex;

        if (index < 0 || index >= _functions.Count)
        {
            SetStatus("请先在列表里选中要删除的函数或曲面");
            return;
        }

        var built = _functions[index].Built;
        _functions.RemoveAt(index);

        if (built != null)
        {
            // 场景变化会连带刷新列表，这里不必再手动刷一次
            Canvas.RemoveObject(built, "已删除函数/曲面");
        }
        else
        {
            RefreshFuncList();
        }
    }

    /// <summary>剔除已不在场景中的函数（清空 / 撤销 / 重做之后）。</summary>
    private void PruneFunctions() =>
        _functions.RemoveAll(f => f.Built != null && !Canvas.Scene.Objects.Contains(f.Built));

    private void RefreshFuncList()
    {
        FuncList.Items.Clear();

        foreach (var (def, _) in _functions)
        {
            FuncList.Items.Add(new ListBoxItem
            {
                Content = string.IsNullOrWhiteSpace(def.Raw) ? "(未命名)" : def.Raw,
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
                FontSize = 12,
            });
        }
    }

    // ===== 顶部操作 =====

    private void BtnUndo_Click(object sender, RoutedEventArgs e)
    {
        Canvas.Undo();
        RefreshObjectList();
    }

    private void BtnRedo_Click(object sender, RoutedEventArgs e)
    {
        Canvas.Redo();
        RefreshObjectList();
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.SelectedObject == null)
        {
            SetStatus("请先选中要删除的对象");
            return;
        }

        Canvas.DeleteSelected();
        RefreshObjectList();
    }

    private void BtnFit_Click(object sender, RoutedEventArgs e)
    {
        Canvas.ZoomToFit();
        SetStatus("已适配视图");
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.Scene.Objects.Count == 0) return;

        var answer = MessageBox.Show("确定清空所有 3D 图形？", "确认", MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        Canvas.ClearObjects();
        RefreshObjectList();
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (Canvas.Scene.Objects.Count == 0)
        {
            MessageBox.Show("场景中还没有任何图形。请先绘制，或用脚本导入。", "提示");
            return;
        }

        // 用编辑器前景色导出，而不是黑色：
        // 文档在屏幕上是深色主题，插入的图必须与视口里看到的一致（此前用黑色，
        // 结果插进文档后线条几乎看不见）。打印与 PDF 导出时会由 DocumentRenderScope
        // 统一重绘为黑色，与平面几何走的是同一条路径。
        var image = Canvas.ExportToImage(Canvas.ForegroundColor, ExportViewport);

        if (image.Drawing is not DrawingGroup group || group.Bounds.IsEmpty)
        {
            MessageBox.Show("图形没有可显示的内容，请检查坐标范围与图形位置是否相差过大。", "提示");
            return;
        }

        ResultImage = image;

        // 与 2D 复用同一套"文档显示尺寸"规则，避免 3D 图在文档里明显比 2D 图大小不一
        var bounds = group.Bounds;
        ResultWidth = GeometryCanvas.GetDisplaySize(bounds.Width, bounds.Height).Width;

        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    // ===== 对外契约 =====

    /// <summary>取当前场景（用于保存到工程与双击重新编辑）。</summary>
    public Scene3D GetScene() => Canvas.Scene;

    /// <summary>
    /// 获取编辑数据快照。与 2D 的 <c>GeometryEditorWindow.GetEditData</c> 同形，
    /// 额外带上维度标记与 3D 场景负载。
    /// </summary>
    public GeometryEditData GetEditData() => new()
    {
        Dimension = GeometryDimension.ThreeD,
        Scene3D = Canvas.Scene.ToJson(),
    };

    /// <summary>
    /// 加载编辑数据（双击重新编辑）。
    ///
    /// <para>维度不符时**明确拒绝**而不是勉强加载：把 2D 数据塞进 3D 场景只会得到一张空图，
    /// 用户会以为图丢了。</para>
    /// </summary>
    public void LoadEditData(GeometryEditData data)
    {
        if (data == null) return;

        if (data.Dimension != GeometryDimension.ThreeD)
        {
            SetStatus("这条数据是 2D 图形，请用 2D 几何编辑器打开");
            return;
        }

        var scene = Scene3D.FromJson(data.Scene3D);

        if (scene == null)
        {
            SetStatus("3D 场景数据无法解析，已保持空白场景");
            return;
        }

        Canvas.LoadScene(scene);

        SyncControlsFromModel();
        RefreshObjectList();
        RefreshSelection();
    }

    // ===== 状态栏 =====

    private void SetStatus(string message)
    {
        TxtStatus.Text = message;
        UpdateStatusHint();
    }

    /// <summary>右侧常驻的视角/吸附状态。</summary>
    private void UpdateStatusHint()
    {
        var mode = Canvas.IsMultiView
            ? "四视图"
            : $"单视图（{(Canvas.Scene.Camera.IsOrthographic ? "正交" : "透视")}）";

        TxtSnapState.Text = $"{mode} · {Canvas.Snap.Describe()}";
    }
}
