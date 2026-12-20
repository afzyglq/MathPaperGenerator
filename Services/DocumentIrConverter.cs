using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MathPaperGenerator.Documents;
using MathPaperGenerator.Editor;
using CoreColor = MathPaperGenerator.Core.Color;

namespace MathPaperGenerator.Services;

/// <summary>
/// WPF <see cref="FlowDocument"/> ⇄ 便携文档 IR（<see cref="DocumentModel"/>）的**双向转换**（桌面端）。
///
/// <para><b>为什么要这一层</b>：工程文件（`.mtg` v1）保存的是 WPF 文档的 XAML 转储，
/// 里面有 WPF 控件与画刷，Android 端无法反序列化。改为读写 IR 之后，
/// 同一份文档两端都能解析；而 WPF 侧的这层转换只在本端使用。</para>
///
/// <para><b>两条实现约定</b>：</para>
/// <list type="number">
/// <item><description><b>样式只读"本地设置"的值</b>（<c>ReadLocalValue</c>），不读继承后的值。
/// 否则每个文本都会被写上一整套字体字号，等于把继承关系固化成硬编码 ——
/// 之后改文档默认字体，旧内容不会跟着变。</description></item>
/// <item><description><b>不支持的元素不静默丢弃</b>：读入时把跳过的元素记进
/// <see cref="IrConversionResult.Warnings"/>，由调用方提示用户
/// （例如从外部粘贴进来的表格 —— IR 不表达表格是**有意**的，但不能让人以为内容还在）。</description></item>
/// </list>
/// </summary>
public static class DocumentIrConverter
{
    /// <summary>转换结果（文档 + 诊断信息）。</summary>
    public sealed class IrConversionResult
    {
        public DocumentModel Document { get; init; } = new();

        /// <summary>转换过程中被跳过或不支持的内容（空表示完全无损）。</summary>
        public List<string> Warnings { get; } = new();

        public bool IsLossless => Warnings.Count == 0;
    }

    // ===== FlowDocument → IR =====

    /// <summary>把 WPF 文档读成便携 IR。</summary>
    public static IrConversionResult ToIr(FlowDocument document)
    {
        var result = new IrConversionResult();
        var model = result.Document;

        model.Page = new DocPageSetup
        {
            PageWidth = document.PageWidth,
            PageHeight = document.PageHeight,
            // WPF 用 Infinity 表示"不限制列宽"；IR 用 null（见 DocPageSetup.ColumnWidth 的说明）
            ColumnWidth = double.IsInfinity(document.ColumnWidth) ? null : document.ColumnWidth,
            PaddingLeft = document.PagePadding.Left,
            PaddingTop = document.PagePadding.Top,
            PaddingRight = document.PagePadding.Right,
            PaddingBottom = document.PagePadding.Bottom,
            Background = TryReadColor(document.Background),
        };

        model.DefaultText = ReadStyle(document) ?? new TextStyle();

        foreach (var block in document.Blocks) AddBlock(block, model.Blocks, result);

        return result;
    }

    private static void AddBlock(Block block, List<BlockNode> target, IrConversionResult result)
    {
        switch (block)
        {
            case Paragraph paragraph:
            {
                var node = new ParagraphNode
                {
                    Alignment = paragraph.TextAlignment switch
                    {
                        TextAlignment.Center => DocAlignment.Center,
                        TextAlignment.Right => DocAlignment.Right,
                        TextAlignment.Justify => DocAlignment.Justify,
                        _ => DocAlignment.Left,
                    },
                    MarginLeft = paragraph.Margin.Left,
                    MarginTop = paragraph.Margin.Top,
                    MarginRight = paragraph.Margin.Right,
                    MarginBottom = paragraph.Margin.Bottom,
                    PageBreakBefore = paragraph.BreakPageBefore,
                    BottomBorder = paragraph.BorderThickness.Bottom > 0,
                    Style = ReadStyle(paragraph),
                };

                foreach (var inline in paragraph.Inlines) AddInline(inline, node.Inlines, result);

                target.Add(node);
                break;
            }

            case List list:
            {
                var node = new ListNode { Numbered = list.MarkerStyle == TextMarkerStyle.Decimal };

                foreach (var item in list.ListItems)
                {
                    var itemNode = new ListItemNode();

                    foreach (var inner in item.Blocks) AddBlock(inner, itemNode.Blocks, result);

                    node.Items.Add(itemNode);
                }

                target.Add(node);
                break;
            }

            default:
                // 表格、节等：IR 刻意不表达（本项目没有生产者，只可能来自外部粘贴）
                result.Warnings.Add($"跳过了不支持的内容：{block.GetType().Name}");
                break;
        }
    }

    private static void AddInline(Inline inline, List<InlineNode> target, IrConversionResult result)
    {
        switch (inline)
        {
            case Run run:
                target.Add(new RunNode { Text = run.Text, Style = ReadStyle(run) });
                break;

            // Bold / Italic / Underline 都是 Span 的子类：统一表达为"样式容器"。
            //
            // 注意：它们的粗体/斜体/下划线**不是本地设置的属性**（WPF 通过类型的默认样式给出），
            // 因此 ReadStyle 读不到 —— 必须按类型显式识别，否则"用户点加粗"的效果会在 IR 里丢失。
            case Span span:
            {
                var style = ReadStyle(span) ?? new TextStyle();

                if (span is Bold) style.Bold = true;
                if (span is Italic) style.Italic = true;
                if (span is Underline) style.Underline = true;

                var node = new SpanNode { Style = style };

                foreach (var inner in span.Inlines) AddInline(inner, node.Inlines, result);

                target.Add(node);
                break;
            }

            case InlineUIContainer { Child: { } child }:
                AddInlineObject(child, inline, target, result);
                break;

            default:
                result.Warnings.Add($"跳过了不支持的行内元素：{inline.GetType().Name}");
                break;
        }
    }

    private static void AddInlineObject(UIElement child, Inline source, List<InlineNode> target,
        IrConversionResult result)
    {
        switch (child)
        {
            case FormulaInlineControl formula:
                target.Add(new FormulaNode
                {
                    Latex = formula.Latex,
                    DisplayMode = formula.IsDisplayMode,
                    ShowCode = formula.ShowCode,
                    BaselineAlignment = DocBaselineAlignment.Center,
                });
                break;

            case GeoImageContainer geo:
                target.Add(new GeoImageNode
                {
                    EditDataJson = geo.SerializedEditData ?? string.Empty,
                    DisplayWidth = double.IsNaN(geo.Width) ? 0 : geo.Width,
                    DisplayHeight = double.IsNaN(geo.Height) ? 0 : geo.Height,
                });
                break;

            case System.Windows.Controls.Image image:
            {
                var size = TryEncodePng(image.Source, result);

                target.Add(new ImageNode
                {
                    Data = size,
                    Width = double.IsNaN(image.Width) ? 0 : image.Width,
                    Height = double.IsNaN(image.Height) ? 0 : image.Height,
                });
                break;
            }

            default:
                result.Warnings.Add($"跳过了不支持的内联对象：{child.GetType().Name}");
                break;
        }
    }

    // ===== IR → FlowDocument =====

    /// <summary>
    /// 把便携 IR 写成 WPF 文档。
    ///
    /// <para>公式与几何图会重建为对应的控件：公式的位图由本端重新渲染
    /// （几何图的重渲染与事件重连由调用方按既有流程处理）。</para>
    /// </summary>
    public static FlowDocument ToFlowDocument(DocumentModel model, LatexRenderService? renderer = null)
    {
        var document = new FlowDocument
        {
            PageWidth = model.Page.PageWidth,
            PageHeight = model.Page.PageHeight,
            ColumnWidth = model.Page.ColumnWidth ?? double.PositiveInfinity,
            PagePadding = new Thickness(
                model.Page.PaddingLeft, model.Page.PaddingTop,
                model.Page.PaddingRight, model.Page.PaddingBottom),
        };

        if (model.Page.Background is { } background)
            document.Background = CreateBrush(background);

        ApplyStyle(document, model.DefaultText);

        foreach (var block in model.Blocks) document.Blocks.Add(CreateBlock(block, renderer));

        return document;
    }

    private static Block CreateBlock(BlockNode node, LatexRenderService? renderer) => node switch
    {
        ParagraphNode paragraph => CreateParagraph(paragraph, renderer),
        ListNode list => CreateList(list, renderer),
        _ => new Paragraph(),
    };

    private static Paragraph CreateParagraph(ParagraphNode node, LatexRenderService? renderer)
    {
        var paragraph = new Paragraph
        {
            TextAlignment = node.Alignment switch
            {
                DocAlignment.Center => TextAlignment.Center,
                DocAlignment.Right => TextAlignment.Right,
                DocAlignment.Justify => TextAlignment.Justify,
                _ => TextAlignment.Left,
            },
            Margin = new Thickness(node.MarginLeft, node.MarginTop, node.MarginRight, node.MarginBottom),
            BreakPageBefore = node.PageBreakBefore,
        };

        if (node.BottomBorder)
        {
            paragraph.BorderBrush = Brushes.Black;
            paragraph.BorderThickness = new Thickness(0, 0, 0, 1);
        }

        if (node.Style != null) ApplyStyle(paragraph, node.Style);

        foreach (var inline in node.Inlines) paragraph.Inlines.Add(CreateInline(inline, renderer));

        return paragraph;
    }

    private static List CreateList(ListNode node, LatexRenderService? renderer)
    {
        var list = new List { MarkerStyle = node.Numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc };

        foreach (var item in node.Items)
        {
            var listItem = new ListItem();

            foreach (var block in item.Blocks) listItem.Blocks.Add(CreateBlock(block, renderer));

            list.ListItems.Add(listItem);
        }

        return list;
    }

    private static Inline CreateInline(InlineNode node, LatexRenderService? renderer) => node switch
    {
        RunNode run => CreateRun(run),
        SpanNode span => CreateSpan(span, renderer),
        FormulaNode formula => CreateFormula(formula, renderer),
        GeoImageNode geo => CreateGeoImage(geo),
        ImageNode image => CreateImage(image),
        _ => new Run(),
    };

    private static Run CreateRun(RunNode node)
    {
        var run = new Run(node.Text);

        if (node.Style != null) ApplyStyle(run, node.Style);

        return run;
    }

    private static Span CreateSpan(SpanNode node, LatexRenderService? renderer)
    {
        var span = new Span();

        ApplyStyle(span, node.Style);

        foreach (var inline in node.Inlines) span.Inlines.Add(CreateInline(inline, renderer));

        return span;
    }

    private static FormulaRun CreateFormula(FormulaNode node, LatexRenderService? renderer)
    {
        // 用本端渲染器重画公式位图（与既有插入流程一致）。
        // 第三个参数显式转型：FormulaRun 有"父编辑器"与"插入位置"两个重载，传 null 会有二义性；
        // 从文件重建时没有编辑上下文，因此走"无父编辑器"的那个。
        var service = renderer ?? new LatexRenderService(18);
        return new FormulaRun(node.Latex, service, (RichTextBoxEx?)null, node.DisplayMode);
    }

    private static InlineUIContainer CreateGeoImage(GeoImageNode node)
    {
        // 几何控件自带"从 JSON 重建"的工厂；重渲染与事件重连由调用方按既有流程处理。
        //
        // 工厂可能因 JSON 不完整而返回 null（例如几何对象引用了缺失的点）。此时**不能丢掉 JSON** ——
        // 数据留在控件上，用户再打开几何编辑器时还能看到原始内容并修正；
        // 直接丢掉的后果是"打开工程后几何图没了"，且无从追查。
        var container = GeoImageContainer.CreateFromJson(node.EditDataJson);

        if (container == null)
        {
            container = new GeoImageContainer();

            if (!string.IsNullOrEmpty(node.EditDataJson))
                container.SerializedEditData = node.EditDataJson;
        }

        if (node.DisplayWidth > 0) container.Width = node.DisplayWidth;
        if (node.DisplayHeight > 0) container.Height = node.DisplayHeight;

        return new InlineUIContainer(container);
    }

    private static InlineUIContainer CreateImage(ImageNode node)
    {
        var image = new System.Windows.Controls.Image();

        if (node.Data is { Length: > 0 })
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(node.Data);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            image.Source = bitmap;
        }

        if (node.Width > 0) image.Width = node.Width;
        if (node.Height > 0) image.Height = node.Height;

        return new InlineUIContainer(image);
    }

    // ===== 样式读写 =====

    /// <summary>
    /// 只读**本地设置**的样式（不读继承值）。
    ///
    /// <para>WPF 的属性读取会沿元素树向上继承，因此直接读 <c>run.FontSize</c> 拿到的可能是
    /// 文档级默认值 —— 那样每个 Run 都会被写上一套样式，继承关系被固化成硬编码。
    /// <c>ReadLocalValue</c> 只在"本元素显式设过"时返回有效值，正是这里需要的语义。</para>
    /// </summary>
    private static TextStyle? ReadStyle(DependencyObject element)
    {
        var style = new TextStyle();

        if (element.ReadLocalValue(TextElement.FontFamilyProperty) is FontFamily family)
            style.FontFamily = family.Source;

        if (element.ReadLocalValue(TextElement.FontSizeProperty) is double size)
            style.FontSize = size;

        if (element.ReadLocalValue(TextElement.FontWeightProperty) is FontWeight weight)
            style.Bold = weight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight();

        if (element.ReadLocalValue(TextElement.FontStyleProperty) is FontStyle fontStyle)
            style.Italic = fontStyle != FontStyles.Normal;

        if (element.ReadLocalValue(TextElement.ForegroundProperty) is Brush brush
            && TryReadColor(brush) is { } color)
            style.Foreground = color;

        if (element is Inline inline
            && inline.ReadLocalValue(Inline.TextDecorationsProperty) is TextDecorationCollection decorations
            && decorations.Count > 0)
            style.Underline = true;

        return style.IsEmpty ? null : style;
    }

    /// <summary>
    /// 把样式应用到元素上（只写已指定的字段，未指定的保持继承）。
    ///
    /// <para>用依赖属性写入而不是 <c>element.FontSize = ...</c>：<see cref="FlowDocument"/>
    /// 与段落/文本共用同一套字体相关的依赖属性标识符，走 DP 就能用同一个方法处理三者。</para>
    /// </summary>
    private static void ApplyStyle(DependencyObject element, TextStyle style)
    {
        if (style.FontFamily is { Length: > 0 } family)
            element.SetValue(TextElement.FontFamilyProperty, new FontFamily(family));

        if (style.FontSize is { } size && size > 0)
            element.SetValue(TextElement.FontSizeProperty, size);

        if (style.Bold == true)
            element.SetValue(TextElement.FontWeightProperty, FontWeights.Bold);

        if (style.Italic == true)
            element.SetValue(TextElement.FontStyleProperty, FontStyles.Italic);

        if (style.Foreground is { } foreground)
            element.SetValue(TextElement.ForegroundProperty, CreateBrush(foreground));

        if (style.Underline == true && element is Inline inline)
            inline.TextDecorations = TextDecorations.Underline;
    }

    private static Brush CreateBrush(CoreColor color)
    {
        var brush = new SolidColorBrush(
            System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));

        brush.Freeze();
        return brush;
    }

    private static CoreColor? TryReadColor(Brush? brush) =>
        brush is SolidColorBrush solid
            ? CoreColor.FromArgb(solid.Color.A, solid.Color.R, solid.Color.G, solid.Color.B)
            : null;

    /// <summary>把图片编码为 PNG 字节（IR 只带自描述格式的字节，不带平台图像对象）。</summary>
    private static byte[]? TryEncodePng(ImageSource? source, IrConversionResult result)
    {
        if (source is not BitmapSource bitmap)
        {
            if (source != null) result.Warnings.Add("图片未能编码（不是位图源），已跳过图像内容");

            return null;
        }

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"图片编码失败，已跳过图像内容：{ex.Message}");
            return null;
        }
    }
}
