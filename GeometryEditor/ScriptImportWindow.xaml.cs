using System.Windows;
using System.Windows.Media;
using MathPaperGenerator.Editor;

namespace MathPaperGenerator.GeometryEditor;

public partial class ScriptImportWindow : Window
{
    public DrawingImage? ResultImage { get; private set; }
    public double ResultWidth { get; private set; } = 400;
    public GeometryEditData? EditData { get; private set; }

    public ScriptImportWindow()
    {
        InitializeComponent();
        Loaded += ScriptImportWindow_Loaded;
        // 关闭时停止预览画布内部的动画定时器，避免窗口关闭后仍持续空转
        Closed += (_, _) => PreviewCanvas.Dispose();
    }

    private void ScriptImportWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 初始化预览画布
        PreviewCanvas.Coord.Enabled = true;
        PreviewCanvas.Coord.AutoFit = true;
        PreviewCanvas.UseMathCoords = true; // 脚本导入使用数学坐标
        PreviewCanvas.Redraw();
        // 预览初始脚本
        DoPreview();
    }

    private void BtnPreview_Click(object sender, RoutedEventArgs e)
    {
        DoPreview();
    }

    private void DoPreview()
    {
        var parser = new GeoScriptParser();
        var (objects, coord, functions, errors) = parser.Parse(TxtScript.Text);

        if (errors.Count > 0)
        {
            TxtStatus.Text = $"⚠ {errors.Count}个错误: {errors[0]}";
        }
        else
        {
            TxtStatus.Text = "✓ 语法正确";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55));
        }

        // 更新预览
        PreviewCanvas.Objects.Clear();
        foreach (var obj in objects)
            PreviewCanvas.Objects.Add(obj);
        PreviewCanvas.Functions.Clear();
        foreach (var func in functions)
            PreviewCanvas.Functions.Add(func);
        PreviewCanvas.Coord = coord;
        PreviewCanvas.Coord.AutoFit = true;
        PreviewCanvas.Redraw();
    }

    private void BtnInsert_Click(object sender, RoutedEventArgs e)
    {
        var parser = new GeoScriptParser();
        var (objects, coord, functions, errors) = parser.Parse(TxtScript.Text);

        if (errors.Count > 0)
        {
            TxtStatus.Text = $"⚠ 有{errors.Count}个错误，请先修复";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47));
            MessageBox.Show($"脚本有{errors.Count}个错误:\n\n{string.Join("\n", errors)}",
                "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (objects.Count == 0)
        {
            MessageBox.Show("脚本没有生成任何几何对象", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 在预览画布上导出
        PreviewCanvas.Objects.Clear();
        foreach (var obj in objects)
            PreviewCanvas.Objects.Add(obj);
        PreviewCanvas.Functions.Clear();
        foreach (var func in functions)
            PreviewCanvas.Functions.Add(func);
        PreviewCanvas.Coord = coord;
        PreviewCanvas.Coord.AutoFit = true;
        PreviewCanvas.Redraw();

        // 强制布局以获得正确的RenderSize
        PreviewCanvas.Measure(new Size(PreviewCanvas.ActualWidth, PreviewCanvas.ActualHeight));
        PreviewCanvas.Arrange(new Rect(0, 0, PreviewCanvas.ActualWidth, PreviewCanvas.ActualHeight));
        PreviewCanvas.UpdateLayout();
        PreviewCanvas.Redraw();

        ResultImage = PreviewCanvas.ExportToDrawing();
        ResultWidth = PreviewCanvas.GetExportSuggestedWidth();
        EditData = new GeometryEditData
        {
            Objects = objects.ToList(),
            Coord = coord,
            Functions = functions.ToList(),
            UseMathCoords = true,
        };

        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
