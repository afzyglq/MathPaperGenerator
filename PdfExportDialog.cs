using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MathPaperGenerator;

/// <summary>
/// PDF导出选项对话框：选择亮色/暗色模式和页面大小
/// </summary>
public class PdfExportDialog : Window
{
    public bool LightMode { get; private set; } = true;
    public string PageSize { get; private set; } = "A4";

    private RadioButton _lightRadio;
    private RadioButton _darkRadio;
    private ComboBox _pageSizeCombo;
    private readonly Border _preview;

    public PdfExportDialog()
    {
        Title = "导出PDF选项";
        Width = 460;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = FindResource("BackgroundBrush") as Brush;
        ResizeMode = ResizeMode.NoResize;

        // 使用Grid让按钮固定在底部
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Margin = new Thickness(20);

        var panel = new StackPanel();
        Grid.SetRow(panel, 0);

        // 标题
        panel.Children.Add(new TextBlock
        {
            Text = "导出PDF",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = FindResource("TextBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 16),
        });

        // 主题模式选择
        panel.Children.Add(new TextBlock
        {
            Text = "主题模式",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 6),
        });

        _lightRadio = new RadioButton
        {
            Content = "亮色模式（白底黑字，节省打印油墨）(推荐)",
            FontSize = 13,
            Foreground = FindResource("TextBrush") as Brush,
            Margin = new Thickness(0, 4, 0, 4),
            IsChecked = true,
            GroupName = "Theme",
        };
        _lightRadio.Checked += (s, e) => UpdatePreview();
        panel.Children.Add(_lightRadio);

        _darkRadio = new RadioButton
        {
            Content = "暗色模式（保持编辑原样，黑底白字）",
            FontSize = 13,
            Foreground = FindResource("TextBrush") as Brush,
            Margin = new Thickness(0, 4, 0, 4),
            GroupName = "Theme",
        };
        _darkRadio.Checked += (s, e) => UpdatePreview();
        panel.Children.Add(_darkRadio);

        // 预览
        panel.Children.Add(new TextBlock
        {
            Text = "预览",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 16, 0, 6),
        });

        _preview = new Border
        {
            Height = 80,
            Margin = new Thickness(0, 0, 0, 16),
            BorderBrush = FindResource("BorderBrush") as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
        };
        panel.Children.Add(_preview);

        // 页面大小
        panel.Children.Add(new TextBlock
        {
            Text = "页面大小",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 6),
        });

        _pageSizeCombo = new ComboBox
        {
            Width = 180,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 16),
        };
        _pageSizeCombo.Items.Add(new ComboBoxItem { Content = "A4 (210×297mm)", Tag = "A4", IsSelected = true });
        _pageSizeCombo.Items.Add(new ComboBoxItem { Content = "Letter (8.5×11in)", Tag = "Letter" });
        panel.Children.Add(_pageSizeCombo);

        grid.Children.Add(panel);

        // 按钮面板 - 固定在底部
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        Grid.SetRow(btnPanel, 1);

        var okBtn = new Button
        {
            Content = "导出",
            Style = FindResource("PrimaryButton") as Style,
            Padding = new Thickness(28, 8, 28, 8),
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 13,
            MinWidth = 80,
        };
        okBtn.Click += (s, e) =>
        {
            LightMode = _lightRadio.IsChecked == true;
            if (_pageSizeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                PageSize = tag;
            DialogResult = true;
        };
        btnPanel.Children.Add(okBtn);

        var cancelBtn = new Button
        {
            Content = "取消",
            Style = FindResource("ToolButton") as Style,
            Padding = new Thickness(28, 8, 28, 8),
            FontSize = 13,
            MinWidth = 80,
        };
        cancelBtn.Click += (s, e) => DialogResult = false;
        btnPanel.Children.Add(cancelBtn);
        grid.Children.Add(btnPanel);

        Content = grid;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        bool isLight = _lightRadio?.IsChecked == true;
        var bg = isLight ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
        var fg = isLight ? Brushes.Black : new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

        _preview.Background = bg;

        var text = new TextBlock
        {
            Text = "y = ax² + bx + c\n\n数学试卷示例文本",
            FontSize = 14,
            Foreground = fg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _preview.Child = text;
    }
}
