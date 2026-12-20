using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MathPaperGenerator.Services;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 内联LaTeX公式控件（Obsidian风格）：
/// 公式视图完全透明融入文本行，点击切换代码编辑模式。
/// 支持内联模式($...$)和显示模式($$...$$，更大字号)。
/// </summary>
public class FormulaInlineControl : Border
{
    private string _latex;
    private LatexRenderService _renderer;
    private bool _displayMode;
    private bool _showCode;
    private TextBlock _codeView;
    private Image _formulaView;
    /// <summary>渲染失败时的兜底视图（显示原始 LaTeX 文本）</summary>
    private TextBlock? _fallbackView;
    private Editor.RichTextBoxEx? _parentEditor;

    private static readonly Brush HoverBrush = new SolidColorBrush(Color.FromArgb(0x18, 0xC5, 0x86, 0xC0));
    private static readonly Brush CodeViewBrush = new SolidColorBrush(Color.FromArgb(0x50, 0xC5, 0x86, 0xC0));

    /// <summary>LaTeX 源码（可序列化，用于工程文件保存/加载）</summary>
    public string LatexText
    {
        get => _latex;
        set => _latex = value;
    }

    /// <summary>是否为显示模式（可序列化，用于工程文件保存/加载）</summary>
    public bool DisplayModeFlag
    {
        get => _displayMode;
        set => _displayMode = value;
    }

    public string Latex => _latex;
    public bool ShowCode => _showCode;
    public bool IsDisplayMode => _displayMode;

    /// <summary>无参构造函数（XamlReader.Parse 需要）</summary>
    public FormulaInlineControl()
    {
        _latex = "";
        _renderer = new LatexRenderService(16);
        _displayMode = false;
        _showCode = false;
        _codeView = new TextBlock();
        _formulaView = new Image { Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center };
        InitControl();
    }

    public FormulaInlineControl(string latex, LatexRenderService renderer, Editor.RichTextBoxEx? parentEditor = null, bool displayMode = false)
    {
        _latex = latex;
        _renderer = renderer;
        _parentEditor = parentEditor;
        _displayMode = displayMode;
        _showCode = false;

        // 代码视图
        var delim = displayMode ? "$$" : "$";
        _codeView = new TextBlock
        {
            Text = delim + latex + delim,
            Foreground = TryFindResource("FormulaBrush") as Brush ?? Brushes.Gold,
            FontFamily = new FontFamily("Consolas, Courier New"),
            FontSize = 14,
            Padding = new Thickness(2, 0, 2, 0),
        };

        // 公式视图 — 无边距、居中对齐，避免裁剪
        _formulaView = new Image
        {
            Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0),
            UseLayoutRounding = true,
        };
        InitControl();
        RenderFormula();
    }

    private void InitControl()
    {
        // 透明背景，无圆角，无内边距 — 公式直接融入文本
        Background = Brushes.Transparent;
        CornerRadius = new CornerRadius(0);
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        Cursor = Cursors.IBeam;
        SyncChild();

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
    }

    /// <summary>加载工程文件后重新渲染公式（_renderer 可能丢失）</summary>
    public void ReRender(LatexRenderService? renderer = null)
    {
        if (renderer != null)
            _renderer = renderer;

        // 重建代码视图
        var delim = _displayMode ? "$$" : "$";
        _codeView = new TextBlock
        {
            Text = delim + _latex + delim,
            Foreground = TryFindResource("FormulaBrush") as Brush ?? Brushes.Gold,
            FontFamily = new FontFamily("Consolas, Courier New"),
            FontSize = 14,
            Padding = new Thickness(2, 0, 2, 0),
        };

        RenderFormula();
    }

    private void RenderFormula()
    {
        try
        {
            // 显示模式用更大字号
            double fontSize = _displayMode ? _renderer.BaseFontSize * 1.4 : _renderer.BaseFontSize;
            var renderSvc = new LatexRenderService(fontSize);
            var img = renderSvc.RenderToImage(_latex);
            _formulaView.Source = img;
            _fallbackView = null;

            // 降级提示：公式里不支持的写法会被换成 [?] 占位（其余部分照常排版），
            // 悬停给出具体是哪一处。只标 [?] 不说原因的话，用户会以为是公式本身写错了。
            if (LatexRenderService.TryParse(_latex, out _, out _, out var repairs) && repairs.Count > 0)
            {
                _formulaView.ToolTip =
                    $"此公式有 {repairs.Count} 处写法不被渲染器支持：{string.Join("、", repairs)}\n"
                    + "已在公式中用 [?] 标出，请改用受支持的写法。";
            }
            else
            {
                _formulaView.ToolTip = null;
            }
        }
        catch
        {
            // 渲染失败时回退显示原始LaTeX文本，避免空白
            _formulaView.Source = null;
            _fallbackView = new TextBlock
            {
                Text = _latex,
                Foreground = TryFindResource("FormulaBrush") as Brush ?? Brushes.Gold,
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 14,
            };
        }

        SyncChild();
    }

    /// <summary>
    /// 让 Child 与当前状态保持一致（单一事实来源）。
    ///
    /// 原先 Child 由多个地方各自赋值（InitControl / RenderFormula / ToggleView / ReRender /
    /// RestoreAfterExport），一旦 _showCode 与 Child 失同步，就会出现
    /// "点击公式块没有反应（要点两下才切换）"的现象。统一走这里可彻底避免。
    /// </summary>
    private void SyncChild()
    {
        if (_showCode)
        {
            if (Child != _codeView) Child = _codeView;
            Background = CodeViewBrush;
            return;
        }

        Background = Brushes.Transparent;

        // 位图可用时显示公式；仅当渲染失败且存在兜底视图时才显示原始文本
        UIElement target = (_formulaView.Source == null && _fallbackView != null)
            ? _fallbackView
            : _formulaView;

        if (Child != target) Child = target;
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (!_showCode)
            Background = HoverBrush;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_showCode)
            Background = Brushes.Transparent;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            ToggleView();
            e.Handled = true;
        }
    }

    public void ToggleView()
    {
        _showCode = !_showCode;
        SyncChild();
    }

    /// <summary>
    /// 为PDF导出准备公式视图：用指定前景色重新渲染公式位图，
    /// 并在处于代码视图时临时切回公式视图。返回恢复所需状态。
    /// </summary>
    public (ImageSource? originalSource, bool wasCodeView) PrepareForExport(Brush? foreground)
    {
        var originalSource = _formulaView.Source;
        if (foreground != null)
        {
            try
            {
                double fontSize = _displayMode ? _renderer.BaseFontSize * 1.4 : _renderer.BaseFontSize;
                var tempRenderer = new LatexRenderService(fontSize, foreground);
                _formulaView.Source = tempRenderer.RenderToImage(_latex);
            }
            catch
            {
                // 渲染失败保留原图
            }
        }
        bool wasCodeView = _showCode;
        // 导出/打印时一律显示公式位图（避免把"代码视图"或兜底文本印出去）
        if (Child != _formulaView)
            Child = _formulaView;
        return (originalSource, wasCodeView);
    }

    /// <summary>
    /// 恢复PrepareForExport之前的公式视图状态
    /// </summary>
    public void RestoreAfterExport(ImageSource? originalSource, bool wasCodeView)
    {
        // 先恢复位图、再恢复 _showCode，最后统一同步 Child，
        // 保证不会留下"_showCode 与 Child 不一致"→"点击公式没反应"的隐患。
        _formulaView.Source = originalSource;
        _showCode = wasCodeView;
        SyncChild();
    }
}

/// <summary>
/// 用于在FlowDocument中承载FormulaInlineControl的Inline容器。
/// 内联公式以基线居中方式对齐文本；显示模式公式居中独占行。
/// </summary>
public class FormulaRun : InlineUIContainer
{
    public string Latex { get; }
    public bool IsDisplayMode { get; }

    /// <summary>无参构造函数（XamlReader.Parse 需要）</summary>
    public FormulaRun() : base()
    {
        Latex = "";
        IsDisplayMode = false;
    }

    public FormulaRun(string latex, LatexRenderService renderer, Editor.RichTextBoxEx? parentEditor = null, bool displayMode = false)
        : base(new FormulaInlineControl(latex, renderer, parentEditor, displayMode))
    {
        Latex = latex;
        IsDisplayMode = displayMode;
        // 基线居中：公式的垂直中心与文本基线对齐，让公式融入文本行
        BaselineAlignment = BaselineAlignment.Center;
    }

    public FormulaRun(string latex, LatexRenderService renderer, TextPointer insertionPosition, bool displayMode = false)
        : base(new FormulaInlineControl(latex, renderer, null, displayMode), insertionPosition)
    {
        Latex = latex;
        IsDisplayMode = displayMode;
        BaselineAlignment = BaselineAlignment.Center;
    }

    public FormulaInlineControl FormulaControl => (FormulaInlineControl)Child;
}
