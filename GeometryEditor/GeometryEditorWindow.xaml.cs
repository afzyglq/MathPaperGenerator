using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Editor;

namespace MathPaperGenerator.GeometryEditor;

public partial class GeometryEditorWindow : Window
{
    public DrawingImage? ResultImage { get; private set; }
    public double ResultWidth { get; private set; } = 500;

    private ToggleButton? _currentToolBtn;

    public GeometryEditorWindow()
    {
        InitializeComponent();
        Loaded += GeometryEditorWindow_Loaded;
        // 关闭时停止画布内部的动画定时器，避免窗口关闭后仍持续空转
        Closed += (_, _) => Canvas.Dispose();
    }

    private void GeometryEditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 默认选择移动工具
        ToolMove.IsChecked = true;
        _currentToolBtn = ToolMove;
        Canvas.CurrentTool = GeoTool.Move;

        // 初始化坐标系原点在画布中心
        Canvas.Coord.Origin = new MathPaperGenerator.Core.Point(Canvas.ActualWidth / 2, Canvas.ActualHeight / 2);
        Canvas.Redraw();

        // 监听工具栏开关
        TglSnap.Checked += (s, e) => Canvas.SnapEnabled = true;
        TglSnap.Unchecked += (s, e) => Canvas.SnapEnabled = false;
        TglParallelPerpFix.Checked += (s, e) => Canvas.ParallelPerpFixed = true;
        TglParallelPerpFix.Unchecked += (s, e) => Canvas.ParallelPerpFixed = false;
        TglAutoLabel.Checked += (s, e) => Canvas.AutoLabel = true;
        TglAutoLabel.Unchecked += (s, e) => Canvas.AutoLabel = false;

        // 线型选择变更 → 同步默认线型
        CmbSegmentStyle.SelectionChanged += (s, e) =>
        {
            Canvas.DefaultSegmentStyle = GetSelectedLineStyle();
        };
    }

    /// <summary>
    /// 获取当前ComboBox选择的线型
    /// </summary>
    private LineStyle GetSelectedLineStyle()
    {
        if (CmbSegmentStyle.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            return tag switch
            {
                "Dashed" => LineStyle.Dashed,
                "Dotted" => LineStyle.Dotted,
                _ => LineStyle.Solid
            };
        }
        return LineStyle.Solid;
    }

    /// <summary>
    /// 将当前线型应用到选中的线段
    /// </summary>
    private void BtnApplyStyle_Click(object sender, RoutedEventArgs e)
    {
        var style = GetSelectedLineStyle();
        var selected = Canvas.GetSelectedObjects().OfType<GeoSegment>().ToList();
        if (selected.Count == 0)
        {
            System.Windows.MessageBox.Show("请先用选择工具选中一个或多个线段", "提示");
            return;
        }
        foreach (var seg in selected)
            seg.Style = style;
        Canvas.Redraw();
    }

    // ===== 工具选择 =====

    private void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn)
        {
            // 取消其他工具的选中状态
            foreach (var child in FindAllToggleButtons(this))
            {
                if (child != btn && IsGeoToolButton(child))
                    child.IsChecked = false;
            }

            _currentToolBtn = btn;
            // 切换工具时取消上一次未完成的操作（避免松开鼠标后突然补出一条线/一个圆）
            Canvas.ResetToolState();
            Canvas.CurrentTool = btn.Name switch
            {
                "ToolMove" => GeoTool.Move,
                "ToolSelect" => GeoTool.Select,
                "ToolPoint" => GeoTool.Point,
                "ToolSegment" => GeoTool.Segment,
                "ToolPerp" => GeoTool.Perpendicular,
                "ToolParallel" => GeoTool.Parallel,
                "ToolCircle" => GeoTool.Circle,
                "ToolEllipse" => GeoTool.Ellipse,
                "ToolAngle" => GeoTool.Angle,
                "ToolAngleMark" => GeoTool.AngleMark,
                "ToolPerpMark" => GeoTool.PerpMark,
                "ToolVector" => GeoTool.Vector,
                "ToolRay" => GeoTool.Ray,
                "ToolEqualMark" => GeoTool.EqualMark,
                "ToolParallelMark" => GeoTool.ParallelMark,
                _ => GeoTool.Move,
            };
            UpdateToolUsage(btn.Name);
            Canvas.Focus();
            Canvas.Redraw();
        }
    }

    /// <summary>
    /// 点击工具后，在右下角"使用方法"区显示该工具的操作说明
    /// </summary>
    private void UpdateToolUsage(string toolName)
    {
        TxtToolUsage.Text = toolName switch
        {
            "ToolMove" => "【移动】拖动已有点/元素可移动其位置。点击空白处取消选中。",
            "ToolSelect" => "【选择】点击单个元素选中，或按住左键在空白处拖出矩形框选多个元素。选中后：Delete 删除，右键删除；选中线段后可在下方更改线型。",
            "ToolPoint" => "【描点】点击创建点（可输入名称）。开启“吸附”后可落在已有点、线段、圆、交点或中点上；落在已有点上会直接复用，不再新建。",
            "ToolSegment" => "【线段】依次点击两个位置（可落在已有点/线/圆上），连接成线段。线型由下方“线段线型”决定。",
            "ToolPerp" => "【垂线段】点击一个点和一条线段/直线，生成过该点且垂直于已知线的线段。",
            "ToolParallel" => "【平行线】点击一个点和一条线段/直线，生成过该点且与已知线平行的线段。",
            "ToolCircle" => "【圆】依次点击圆心与圆上一点；开启“吸附”后可落在已有点、线段或其它圆上。",
            "ToolEllipse" => "【椭圆】依次点击三个位置：圆心 → X方向半轴端点（确定水平半径） → Y方向半轴端点（确定垂直半径）。",
            "ToolAngle" => "【标注角度】依次点击三个点：点1—顶点—点2，在顶点处绘制角弧（默认标注度数）。",
            "ToolAngleMark" => "【标注角标】依次点击三个点：点1—顶点—点2，在顶点处绘制小弧线角标（不标度数）。",
            "ToolPerpMark" => "【垂直符号】依次点击三个点：点1—顶点—点2，在顶点处绘制直角符号 □。",
            "ToolVector" => "【向量】依次点击两个点：起点—终点，生成带箭头的有向线段（终点处有箭头）。开启“自动标注”可省略标签输入。",
            "ToolRay" => "【射线】依次点击两个点：起点—经过点，生成从起点出发、经第二点延伸到画布边界、末端带箭头的射线。",
            "ToolEqualMark" => "【相等标记】依次点击两个点，在两点连线中点处绘制等长记号（1~3 道短横线）。关闭“自动标注”时会提示输入道数。",
            "ToolParallelMark" => "【平行符号】依次点击两个点，在两点连线中点处绘制平行箭头（1~2 个“>”符号）。关闭“自动标注”时会提示输入箭头数。",
            _ => "点击上方任意工具按钮，此处将显示该工具的操作方法。",
        };
    }

    private bool IsGeoToolButton(ToggleButton btn)
    {
        return btn.Name.StartsWith("Tool");
    }

    private IEnumerable<ToggleButton> FindAllToggleButtons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ToggleButton tb)
                yield return tb;
            foreach (var descendant in FindAllToggleButtons(child))
                yield return descendant;
        }
    }

    // ===== 坐标系设置 =====

    private void Coord_Changed(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;

        Canvas.Coord.Enabled = ChkEnableCoord.IsChecked == true;
        // AutoFit开启时不使用手动Scale，由画布自动计算
        if (double.TryParse(TxtXMin.Text, out double xmin))
            Canvas.Coord.XMin = xmin;
        if (double.TryParse(TxtXMax.Text, out double xmax))
            Canvas.Coord.XMax = xmax;
        if (double.TryParse(TxtYMin.Text, out double ymin))
            Canvas.Coord.YMin = ymin;
        if (double.TryParse(TxtYMax.Text, out double ymax))
            Canvas.Coord.YMax = ymax;
        if (double.TryParse(TxtTickInterval.Text, out double tickInt))
            Canvas.Coord.TickInterval = tickInt;

        Canvas.Coord.ShowAllTicks = ChkShowAllTicks.IsChecked == true;
        Canvas.Coord.ShowTickLabels = ChkShowTickLabels.IsChecked == true;
        Canvas.Coord.ShowGrid = ChkShowGrid.IsChecked == true;

        Canvas.Redraw();
    }

    // ===== 函数管理 =====

    private void BtnAddFunc_Click(object sender, RoutedEventArgs e)
    {
        var equation = TxtFuncExpr.Text.Trim();
        if (string.IsNullOrEmpty(equation)) return;

        // 确保包含等号
        if (!equation.Contains('='))
        {
            // 自动补 y= 前缀（向后兼容旧版只输入表达式的用户）
            equation = "y=" + equation;
        }

        double xmin = double.TryParse(TxtFuncXMin.Text, out double x1) ? x1 : double.NegativeInfinity;
        double xmax = double.TryParse(TxtFuncXMax.Text, out double x2) ? x2 : double.PositiveInfinity;

        LineStyle style = LineStyle.Solid;
        if (CmbFuncStyle.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            style = tag switch
            {
                "Dashed" => LineStyle.Dashed,
                "Dotted" => LineStyle.Dotted,
                _ => LineStyle.Solid,
            };
        }

        var func = new FunctionDef
        {
            Equation = equation,
            XMin = xmin,
            XMax = xmax,
            Style = style,
            Visible = true,
        };

        Canvas.Functions.Add(func);
        RefreshFuncList();
        Canvas.Redraw();
    }

    private void BtnDelFunc_Click(object sender, RoutedEventArgs e)
    {
        if (FuncList.SelectedIndex >= 0 && FuncList.SelectedIndex < Canvas.Functions.Count)
        {
            Canvas.Functions.RemoveAt(FuncList.SelectedIndex);
            RefreshFuncList();
            Canvas.Redraw();
        }
    }

    private void FuncExpr_Changed(object sender, TextChangedEventArgs e)
    {
        // 实时预览可在此添加
    }

    private void RefreshFuncList()
    {
        FuncList.Items.Clear();
        foreach (var func in Canvas.Functions)
        {
            // 显示等式：优先 Equation，其次 Expression（旧数据）
            string displayEq;
            if (!string.IsNullOrEmpty(func.Equation))
                displayEq = func.Equation;
            else if (!string.IsNullOrEmpty(func.Expression))
                displayEq = "y=" + func.Expression;
            else
                displayEq = "(空)";

            string rangeStr;
            if (double.IsInfinity(func.XMin) && double.IsInfinity(func.XMax))
                rangeStr = "(默认范围)";
            else if (double.IsInfinity(func.XMin))
                rangeStr = $"(-∞, {func.XMax:F1}]";
            else if (double.IsInfinity(func.XMax))
                rangeStr = $"[{func.XMin:F1}, +∞)";
            else
                rangeStr = $"[{func.XMin:F1}, {func.XMax:F1}]";

            string styleStr = func.Style switch
            {
                LineStyle.Dashed => "[虚线]",
                LineStyle.Dotted => "[点线]",
                _ => "[实线]",
            };

            string typeStr = func.IsImplicit ? "[隐]" : "[显]";

            var item = new ListBoxItem
            {
                Content = $"{typeStr} {displayEq}  {rangeStr}  {styleStr}",
                Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            };
            FuncList.Items.Add(item);
        }
    }

    // ===== 顶部操作 =====

    private void BtnUndo_Click(object sender, RoutedEventArgs e)
    {
        Canvas.Undo();
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show("确定清空所有几何对象？", "确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result == MessageBoxResult.Yes)
        {
            Canvas.Clear();
        }
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        // 导出画布内容为DrawingImage
        ResultImage = Canvas.ExportToDrawing();
        ResultWidth = Canvas.GetExportSuggestedWidth();
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    /// <summary>
    /// 获取当前编辑数据快照（用于双击重新编辑）
    /// </summary>
    public GeometryEditData GetEditData()
    {
        return new GeometryEditData
        {
            Objects = Canvas.Objects.ToList(),
            Coord = Canvas.Coord,
            Functions = Canvas.Functions.ToList(),
            UseMathCoords = Canvas.UseMathCoords,
        };
    }

    /// <summary>
    /// 加载已有编辑数据（用于双击重新编辑）
    /// </summary>
    public void LoadEditData(GeometryEditData data)
    {
        Canvas.Objects.Clear();
        foreach (var obj in data.Objects)
            Canvas.Objects.Add(obj);
        Canvas.Coord = data.Coord;
        Canvas.Functions.Clear();
        foreach (var func in data.Functions)
            Canvas.Functions.Add(func);

        if (data.UseMathCoords)
        {
            // 脚本导入的数据是数学坐标，转换为屏幕坐标供编辑器使用
            Canvas.Coord.AutoFit = false; // 固定Origin/Scale，保持坐标轴与对象对齐
            GeometryCanvas.ConvertMathToScreen(data.Objects, Canvas.Coord);
            data.UseMathCoords = false; // 标记已转换，防止重复转换
        }
        Canvas.UseMathCoords = false; // 编辑器始终使用屏幕坐标

        RefreshFuncList();
        Canvas.Redraw();
    }
}
