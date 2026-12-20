using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 点标/角度文本输入对话框
/// </summary>
public class LabelInputDialog : Window
{
    public string LabelText { get; private set; } = "";
    private readonly TextBox _input;

    public LabelInputDialog(string title, string defaultValue = "")
    {
        Title = title;
        Width = 300;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = System.Windows.Media.Brushes.Transparent;

        var border = new Border
        {
            Background = (Brush)Application.Current.FindResource("SurfaceBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16),
        };

        var panel = new StackPanel();

        var label = new TextBlock
        {
            Text = title,
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8),
        };
        panel.Children.Add(label);

        _input = new TextBox
        {
            Text = defaultValue,
            FontSize = 16,
            Margin = new Thickness(0, 0, 0, 12),
            Padding = new Thickness(6, 4, 6, 4),
        };
        _input.SelectAll();
        _input.Focus();
        panel.Children.Add(_input);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var okBtn = new Button
        {
            Content = "确定",
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(20, 6, 20, 6),
            Margin = new Thickness(0, 0, 8, 0),
        };
        okBtn.Click += (s, e) =>
        {
            LabelText = _input.Text.Trim();
            DialogResult = true;
        };
        btnPanel.Children.Add(okBtn);

        var cancelBtn = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.FindResource("ToolButton"),
            Padding = new Thickness(20, 6, 20, 6),
        };
        cancelBtn.Click += (s, e) => { DialogResult = false; };
        btnPanel.Children.Add(cancelBtn);
        panel.Children.Add(btnPanel);

        border.Child = panel;
        Content = border;

        _input.Focus();
        _input.Select(_input.Text.Length, 0);
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            LabelText = _input.Text.Trim();
            DialogResult = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            DialogResult = false;
        }
        base.OnKeyDown(e);
    }
}
