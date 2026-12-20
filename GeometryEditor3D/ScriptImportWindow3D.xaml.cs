using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>
/// 3D 脚本导入窗口：输入 3D 脚本 → 实时预览 → 插入文档。
///
/// <para><b>为什么要防抖</b>：实时预览在每次输入后都要重新解析并构建曲面，
/// 而隐函数的等值面提取是几万次表达式求值。若每次按键都立刻重建，
/// 输入会明显卡顿。这里等用户停手约 350ms 再重建——
/// 配合 <see cref="Scene3DBuilder"/> 的结果缓存，重复内容不会重复计算。</para>
///
/// <para><b>对外契约与 2D 的脚本窗口保持一致</b>（<c>ResultImage</c> / <c>ResultWidth</c> /
/// <c>EditData</c>），因此插入链路不需要为 3D 分叉。</para>
/// </summary>
public partial class ScriptImportWindow3D : Window
{
    /// <summary>渲染用的离屏视口尺寸（与 2D 的文档脚本块保持一致，便于观感统一）。</summary>
    private static readonly Size RenderViewport = new(700, 500);

    /// <summary>
    /// 线条颜色：预览区与文档在编辑器里都是深色底，因此用浅色。
    ///
    /// <para>打印 / PDF 导出时由 <c>DocumentRenderScope</c> 用黑色重新渲染，
    /// 与 2D 几何图走的是同一条路径，无需在这里区分。</para>
    /// </summary>
    private static readonly Color LineColor = Color.FromRgb(0xE8, 0xE8, 0xE8);

    private readonly DispatcherTimer _debounce;

    /// <summary>
    /// 界面是否已完成初始化。
    ///
    /// <para>与 3D 编辑器窗口同样的理由：XAML 里给控件写初始值时赋值会**立即**触发
    /// <c>TextChanged</c>，而此刻 <c>InitializeComponent()</c> 还未返回、<see cref="_debounce"/>
    /// 也还没赋值（它在本构造函数里于 <c>InitializeComponent</c> 之后才创建）。
    /// 目前 <c>TxtScript</c> 没有初始文本所以不会触发，但这属于"碰巧安全"——加上守卫才对。</para>
    /// </summary>
    private bool _uiReady;

    private Scene3D? _scene;

    public DrawingImage? ResultImage { get; private set; }

    public double ResultWidth { get; private set; } = 400;

    /// <summary>插入文档时携带的编辑数据（含 3D 负载）。</summary>
    public GeometryEditData? EditData { get; private set; }

    public ScriptImportWindow3D()
    {
        InitializeComponent();

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _uiReady = true;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Preview();
        };

        Loaded += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(TxtScript.Text))
                TxtScript.Text = SampleScript;

            TxtScript.Focus();
        };

        // 定时器被 Dispatcher 强引用，窗口关闭必须停掉
        Closed += (_, _) => _debounce.Stop();
    }

    private const string SampleScript = """
// 立体几何脚本示例
// 一行一条指令，分号分隔，// 为注释
range x[-4,4] y[-4,4] z[-3,4]
grid off

P A(0,0,0)
P B(3,0,0)
P C(3,3,0)
P D(0,3,0)
P P1(1.5,1.5,3.5)

// 底面四边形与侧棱
poly A-B-C-D
S A-P1
S B-P1

// 半径 2 的球（球心在原点）
sphere A 2

// 二次曲面 z = (x^2+y^2)/4
f z=(x^2+y^2)/4 [-3,3] [-3,3]

// 参数曲线：螺旋线
curve (x=2*cos(t), y=2*sin(t), z=t/2) [0,6.28]
""";

    private void TxtScript_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;

        // 每次输入都重启计时，停手后才真正重建
        _debounce.Stop();
        _debounce.Start();
    }

    private void BtnSample_Click(object sender, RoutedEventArgs e)
    {
        TxtScript.Text = SampleScript;
        Preview();
    }

    private void BtnPreview_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        Preview();
    }

    /// <summary>解析 → 构建 → 渲染，并把错误与提示显示出来。</summary>
    private void Preview()
    {
        MessageList.Items.Clear();

        var parser = new GeoScriptParser3D();
        var (objects, coord, functions, errors) = parser.Parse(TxtScript.Text);

        var built = Scene3DBuilder.Build(objects, coord, functions);

        // 错误用醒目的颜色，提示用次要色——用户需要一眼分清"画不出来"和"画出来了但有省略"
        foreach (var error in errors)
            AddMessage($"✕ {error}", isError: true);

        foreach (var note in built.Notes)
            AddMessage($"! {note}", isError: false);

        _scene = built.Scene;

        if (!built.HasObjects)
        {
            PreviewImage.Source = null;
            BtnInsert.IsEnabled = false;
            SetStatus(errors.Count > 0 ? $"解析出 {errors.Count} 个问题，没有可插入的图形" : "没有可显示的图形");
            return;
        }

        // 与文档显示用同一套规则推导尺寸，避免 3D 图在文档里明显比 2D 图大小不一
        var image = ScenePainter3D.RenderToImage(built.Scene, LineColor, RenderViewport);

        if (image.Drawing is not DrawingGroup group || group.Bounds.IsEmpty)
        {
            PreviewImage.Source = null;
            BtnInsert.IsEnabled = false;

            AddMessage("✕ 图形没有可显示的内容：请检查坐标范围与图形位置是否相差过大", isError: true);
            SetStatus("没有可显示的图形");
            return;
        }

        ResultImage = image;

        var bounds = group.Bounds;
        ResultWidth = GeometryCanvas.GetDisplaySize(bounds.Width, bounds.Height).Width;

        PreviewImage.Source = image;
        BtnInsert.IsEnabled = true;

        var objectCount = built.Scene.Objects.Count;
        AddMessage($"✓ 已生成 {objectCount} 个图形对象"
                   + (functions.Count > 0 ? $"（含 {functions.Count} 个函数/曲面）" : string.Empty),
            isError: false);

        SetStatus($"预览已更新：{objectCount} 个对象"
                  + (errors.Count > 0 ? $"，{errors.Count} 个问题" : string.Empty));
    }

    private void AddMessage(string text, bool isError)
    {
        var brush = isError
            ? new SolidColorBrush(Color.FromRgb(0xE8, 0x6C, 0x6C))
            : (Brush)Application.Current.FindResource("TextSecondaryBrush");

        MessageList.Items.Add(new ListBoxItem
        {
            Content = text,
            Foreground = brush,
            FontSize = 12,
        });
    }

    private void BtnInsert_Click(object sender, RoutedEventArgs e)
    {
        if (ResultImage == null || _scene == null)
        {
            SetStatus("请先预览出可插入的图形");
            return;
        }

        EditData = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = _scene.ToJson(),
        };

        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void SetStatus(string message) => TxtStatus.Text = message;
}
