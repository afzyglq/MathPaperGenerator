using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfMath.Parsers;
using WpfMath.Rendering;
using XamlMath;

namespace MathPaperGenerator.Services;

/// <summary>
/// LaTeX 公式渲染器（WPF 端）：只负责"画"。
///
/// <para>规范化与**可见降级**已拆到平台无关的 <see cref="LatexNormalizer"/>（手机端共用）；
/// 这里只保留与 WpfMath 相关的部分：解析、渲染成位图与矢量图。</para>
///
/// <para>手机端对应物只需把 <see cref="TryParseWithWpfMath"/> 换成 AvaloniaMath 的解析器、
/// 渲染换成 Avalonia 的绘制后端 —— 其余（含全部实测出来的支持范围规则与降级策略）完全共用。</para>
/// </summary>
public class LatexRenderService
{
    private static readonly Brush DefaultForeground = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

    private readonly Brush _foreground;
    private readonly double _baseFontSize;

    public double BaseFontSize => _baseFontSize;

    public LatexRenderService(double fontSize = 18, Brush? foreground = null)
    {
        _baseFontSize = fontSize;
        _foreground = foreground ?? DefaultForeground;
    }

    /// <summary>
    /// 交给 <see cref="LatexNormalizer"/> 的"试解析"回调：成功返回 <c>null</c>，失败返回底层库的错误文本。
    ///
    /// <para>解析器之所以要注入而不是写进 Core：解析必然依赖具体库（WpfMath / AvaloniaMath），
    /// 而 Core 不能引用它们中的任何一个。但降级规则依赖的只是**错误文本的格式**，
    /// 两个库同源、文本一致，所以规则能共用。</para>
    /// </summary>
    private static string? TryParseWithWpfMath(string normalized)
    {
        try
        {
            _ = WpfTeXFormulaParser.Instance.Parse(normalized);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>规范化并试解析（不关心降级细节）。</summary>
    public static bool TryParse(string latex, out string normalized, out string? error)
        => LatexNormalizer.TryNormalize(latex, TryParseWithWpfMath, out normalized, out error, out _);

    /// <summary>
    /// 规范化并试解析，同时给出**被降级替换掉的写法**清单。
    ///
    /// <para>降级是看得见的：无法识别的写法会被换成 <c>[?]</c> 占位而不是删掉，
    /// 因此调用方必须能把"被替换的是什么"告诉用户，否则他会以为公式完好无损。</para>
    /// </summary>
    public static bool TryParse(string latex, out string normalized, out string? error,
        out IReadOnlyList<string> repairs)
    {
        var ok = LatexNormalizer.TryNormalize(latex, TryParseWithWpfMath, out normalized, out error,
            out var list);

        repairs = list;
        return ok;
    }

    /// <summary>
    /// 解析 LaTeX 代码为 WpfMath 公式对象。完全无法解析时抛异常。
    /// </summary>
    private static TexFormula Parse(string latex)
    {
        if (!LatexNormalizer.TryNormalize(latex, TryParseWithWpfMath, out var normalized, out var error, out _))
            throw new InvalidOperationException($"公式无法渲染：{error}");

        // 规范化阶段已经用同一个解析器验证过，这里再解析一次是为了拿到 TexFormula 对象 ——
        // Core 不能引用 WpfMath，"解析结果对象"没法从 Core 传出来。
        // 公式很小，重复解析的代价可以忽略；换来的是 Core 对两个渲染库都零依赖。
        return WpfTeXFormulaParser.Instance.Parse(normalized);
    }

    /// <summary>
    /// 将 LaTeX 代码渲染为 Image 源（用于嵌入 RichTextBox）。
    /// 使用 192 DPI 以获得清晰的位图；scale 控制公式逻辑尺寸（约等于字号）。
    /// </summary>
    public ImageSource RenderToImage(string latex)
    {
        var formula = Parse(latex);
        var environment = WpfTeXEnvironment.Create(
            TexStyle.Display, 20.0, "Arial", _foreground, null);
        // 经验验证：RenderToBitmap 的 scale 决定输出尺寸，Create 的 scale 不影响。
        var bitmap = formula.RenderToBitmap(environment, _baseFontSize, 0.0, 0.0, 192.0);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// 将 LaTeX 代码渲染为 Drawing 对象（矢量，用于需要矢量输出的场景）。
    /// </summary>
    public Drawing RenderLatex(string latex)
    {
        var formula = Parse(latex);
        var environment = WpfTeXEnvironment.Create(
            TexStyle.Display, 20.0, "Arial", _foreground, null);
        var group = new DrawingGroup();
        using (var dc = group.Open())
            formula.RenderTo(dc, environment, _baseFontSize, 0.0, 0.0);
        return group;
    }
}
