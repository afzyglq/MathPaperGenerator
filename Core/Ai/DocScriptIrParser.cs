using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MathPaperGenerator.Core;
using MathPaperGenerator.Documents;
using MathPaperGenerator.GeometryEditor;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 把**文档脚本**（AI 出题的输出格式）解析成**便携文档 IR**。
///
/// <para><b>为什么需要它（与桌面那个解析器的区别）</b>：桌面端已有
/// <c>Services.DocScriptParser</c>，但它产出的是 WPF 的 <c>FlowDocument</c> ✗ ——
/// 手机端（Avalonia）无法使用 ✓。而 IR 是两端共同的文档真源 ✓，
/// 因此这一份解析器的目标是"**同一份出题规则，产出可跨端的文档数据**" ✓，
/// 再由各端把 IR 渲染成自己的对象（桌面 <c>DocumentIrConverter.ToFlowDocument</c> ✓ / 手机 <c>DocumentRenderer</c> ✓）。</para>
///
/// <para><b>语法（与桌面端逐条对齐）</b>：</para>
/// <code>
/// // 注释
/// # 一级标题          ## 二级标题
/// @1 题干（含 $公式$）
/// A. 选项
/// > 提示（斜体灰）
/// ---                  分页
/// #geo[center]{ … }    2D 几何块（内部用 GeoScript 语法）
/// #geo3d{ … }          3D 几何块（**本轮暂不支持，会明确告警**）
/// $行内公式$ / $$显示公式$$
/// 空行                 段落分隔
/// </code>
///
/// <para><b>原则：绝不静默丢弃</b>。解析不了的内容一律进 <see cref="DocScriptIrResult.Warnings"/> ✓ ——
/// 用户看到"少了一题"却毫无提示，比明确报错糟糕得多 ✗
/// （与 <c>DocumentIrConverter</c> 的告警机制同一思路 ✓）。</para>
/// </summary>
public static class DocScriptIrParser
{
    /// <summary>解析结果：文档 + 告警（不静默丢弃任何内容 ✓）。</summary>
    public sealed class Result
    {
        public DocumentModel Document { get; } = new();

        public List<string> Warnings { get; } = new();

        public bool HasWarnings => Warnings.Count > 0;
    }

    public static Result Parse(string? script)
    {
        var result = new Result();

        if (string.IsNullOrWhiteSpace(script)) return result;

        // 统一换行：脚本可能来自任何平台（\r\n / \r / \n 都要能解析 ✓）
        var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = result.Document.Blocks;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.Length == 0) continue;                       // 空行 = 段落分隔（每行自成一段 ✓）
            if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;   // 注释

            if (trimmed == "---")
            {
                blocks.Add(new ParagraphNode { PageBreakBefore = true });
                continue;
            }

            // ⚠️ #geo3d 必须排在 #geo 之前判断：'#geo' 是 '#geo3d' 的前缀，
            // 顺序反了 3D 块会被当 2D 解析 —— 结果是"图形不见了"，而错误信息还指向 2D 语法 ✗
            // （桌面端注释里记录了同一个坑 ✓）
            if (trimmed.StartsWith("#geo3d", StringComparison.Ordinal))
            {
                var (_, end) = CollectBraceContent(lines, trimmed, i);
                result.Warnings.Add($"脚本里的 3D 几何块已跳过（手机端暂不支持 3D 脚本渲染）：{trimmed}");
                i = end;
                continue;
            }

            if (trimmed.StartsWith("#geo", StringComparison.Ordinal))
            {
                i = ParseGeoBlock(lines, i, trimmed, blocks, result);
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                AddStyledParagraph(blocks, trimmed[3..].Trim(), fontSize: 15, center: false, marginTop: 10, marginBottom: 4);
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                AddStyledParagraph(blocks, trimmed[2..].Trim(), fontSize: 18, center: true, marginTop: 12, marginBottom: 6);
                continue;
            }

            if (trimmed.StartsWith("@", StringComparison.Ordinal))
            {
                ParseQuestion(trimmed, blocks, result);
                continue;
            }

            if (Regex.IsMatch(trimmed, @"^[A-D]\.\s"))
            {
                var paragraph = new ParagraphNode { MarginLeft = 40, MarginTop = 2, MarginBottom = 2 };
                AddParagraphWithFormulas(blocks, paragraph, trimmed, result);
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                var paragraph = new ParagraphNode { MarginLeft = 20, MarginRight = 20, MarginTop = 4, MarginBottom = 4 };
                paragraph.Inlines.Add(new RunNode
                {
                    Text = trimmed[2..].Trim(),
                    Style = new TextStyle
                    {
                        Italic = true,
                        Foreground = Color.FromRgb(0x9A, 0x9A, 0x9A),
                    },
                });
                blocks.Add(paragraph);
                continue;
            }

            // 普通段落
            var body = new ParagraphNode { MarginTop = 2, MarginBottom = 2 };
            AddParagraphWithFormulas(blocks, body, trimmed, result);
        }

        return result;
    }

    // ===== 各类行 =====

    private static void AddStyledParagraph(
        List<BlockNode> blocks, string text, double fontSize, bool center, double marginTop, double marginBottom)
    {
        var paragraph = new ParagraphNode
        {
            Alignment = center ? DocAlignment.Center : DocAlignment.Left,
            MarginTop = marginTop,
            MarginBottom = marginBottom,
        };

        paragraph.Inlines.Add(new RunNode
        {
            Text = text,
            Style = new TextStyle { FontSize = fontSize, Bold = true },
        });

        blocks.Add(paragraph);
    }

    private static void ParseQuestion(string trimmed, List<BlockNode> blocks, Result result)
    {
        var match = Regex.Match(trimmed, @"^@(\d+)\s*(.*)");
        if (!match.Success)
        {
            result.Warnings.Add($"题号行格式不认识，已按普通段落处理：{trimmed}");
            var fallback = new ParagraphNode();
            fallback.Inlines.Add(new RunNode { Text = trimmed });
            blocks.Add(fallback);
            return;
        }

        var number = match.Groups[1].Value;
        var content = match.Groups[2].Value;

        var paragraph = new ParagraphNode { MarginTop = 6, MarginBottom = 2 };

        // 题号加粗（与桌面端一致 ✓）
        paragraph.Inlines.Add(new RunNode
        {
            Text = $"{number}. ",
            Style = new TextStyle { Bold = true },
        });

        AddParagraphWithFormulas(blocks, paragraph, content, result);
    }

    /// <summary>
    /// 解析 2D 几何块（<c>#geo[align]{ … }</c>），返回块结束行号。
    ///
    /// <para>几何脚本交给内核的 <see cref="GeoScriptParser"/>（与桌面端同一个解析器 ✓），
    /// 解析错误**原样报告**而不是丢掉整块 ✓；显示尺寸用
    /// <see cref="GeometryDisplaySize.SuggestFor"/>（全项目单一来源 ✓）</para>
    /// </summary>
    private static int ParseGeoBlock(string[] lines, int startLine, string firstLine, List<BlockNode> blocks, Result result)
    {
        var alignment = ParseAlignment(firstLine, out var remainingFirstLine);
        var (body, endLine) = CollectBraceContent(lines, remainingFirstLine, startLine);

        if (string.IsNullOrWhiteSpace(body))
        {
            result.Warnings.Add("脚本里的 #geo 块是空的，已跳过。");
            return endLine;
        }

        var parsed = new GeoScriptParser().Parse(body);

        foreach (var error in parsed.errors)
            result.Warnings.Add($"几何图解析问题：{error}");

        var data = new GeometryEditData
        {
            UseMathCoords = true,
            Coord = parsed.coord,
            Objects = parsed.objects,
            Functions = parsed.functions,
        };

        var (width, height) = GeometryDisplaySize.SuggestFor(data);

        var paragraph = new ParagraphNode
        {
            Alignment = alignment,
            MarginTop = 4,
            MarginBottom = 4,
        };

        paragraph.Inlines.Add(new GeoImageNode
        {
            EditDataJson = JsonSerializer.Serialize(data, GeometryEditData.JsonOptions),
            DisplayWidth = width,
            DisplayHeight = height,
        });

        // 尾部补一个空格：与桌面端一致（几何图后面紧跟文字时不会贴在一起 ✓）
        paragraph.Inlines.Add(new RunNode { Text = " " });

        blocks.Add(paragraph);

        return endLine;
    }

    /// <summary>解析 <c>#geo[center]</c> 形式的对齐参数，并返回去掉参数后的首行。</summary>
    private static DocAlignment ParseAlignment(string firstLine, out string remaining)
    {
        remaining = firstLine;

        var open = firstLine.IndexOf('[');
        var close = firstLine.IndexOf(']');

        if (open < 0 || close < 0 || close < open) return DocAlignment.Left;

        var value = firstLine[(open + 1)..close].Trim().ToLowerInvariant();
        remaining = firstLine[..open] + firstLine[(close + 1)..];

        return value switch
        {
            "center" => DocAlignment.Center,
            "right" => DocAlignment.Right,
            _ => DocAlignment.Left,
        };
    }

    /// <summary>
    /// 收集花括号内的内容（支持单行 <c>#geo{…}</c> 与跨多行的块 ✓），返回内容与**结束行号**。
    /// </summary>
    private static (string Body, int EndLine) CollectBraceContent(string[] lines, string firstLine, int startLine)
    {
        var braceIndex = firstLine.IndexOf('{');
        if (braceIndex < 0) return (string.Empty, startLine);

        var afterBrace = firstLine[(braceIndex + 1)..];
        var close = afterBrace.IndexOf('}');

        if (close >= 0) return (afterBrace[..close], startLine);   // 单行形式

        var builder = new StringBuilder(afterBrace);

        for (var i = startLine + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            var end = line.IndexOf('}');

            if (end >= 0)
            {
                builder.Append('\n').Append(line[..end]);
                return (builder.ToString(), i);
            }

            builder.Append('\n').Append(line);
        }

        // 花括号没有闭合（脚本被截断）→ 按到结尾处理，让几何解析器报"语法不完整" ✓
        return (builder.ToString(), lines.Length - 1);
    }

    /// <summary>
    /// 把一段文本按公式标记拆成行内节点：<c>$$…$$</c> 生成**独立的居中段落**（显示公式），
    /// <c>$…$</c> 生成行内公式 ✓（与桌面端的行为一致 ✓）。
    ///
    /// <para>不成对的 <c>$</c> 按普通字符处理并**告警** —— 直接吞掉会改变题意 ✓</para>
    /// </summary>
    private static List<BlockNode> AddTextWithFormulas(ParagraphNode paragraph, string text, Result result)
    {
        // 显示公式**不能直接往 blocks 里加** ✗ —— 那会让它排在本段正文之前，
        // 而正确顺序是"正文段在前、显示公式段在后"（桌面端也是先正文再 AddRange(extra) ✓）
        var displayBlocks = new List<BlockNode>();
        var index = 0;

        while (index < text.Length)
        {
            var start = text.IndexOf('$', index);

            if (start < 0)
            {
                AppendText(paragraph, text[index..]);
                return displayBlocks;
            }

            if (start > index) AppendText(paragraph, text[index..start]);

            var isDisplay = start + 1 < text.Length && text[start + 1] == '$';
            var openLength = isDisplay ? 2 : 1;
            var closing = text.IndexOf(new string('$', openLength), start + openLength, StringComparison.Ordinal);

            if (closing < 0)
            {
                result.Warnings.Add($"公式的 $ 没有成对，已按普通文字处理：{text[start..]}");
                AppendText(paragraph, text[start..]);
                return displayBlocks;
            }

            var latex = text[(start + openLength)..closing].Trim();

            if (latex.Length > 0)
            {
                var formula = new FormulaNode { Latex = latex, DisplayMode = isDisplay };

                if (isDisplay)
                {
                    // 显示公式独占一个居中段落（与桌面端一致 ✓）
                    var displayParagraph = new ParagraphNode
                    {
                        Alignment = DocAlignment.Center,
                        MarginTop = 4,
                        MarginBottom = 4,
                    };

                    displayParagraph.Inlines.Add(formula);
                    displayBlocks.Add(displayParagraph);
                }
                else
                {
                    paragraph.Inlines.Add(formula);
                }
            }

            index = closing + openLength;
        }

        return displayBlocks;
    }

    /// <summary>
    /// 把"正文段 + 其后的显示公式段"按正确顺序写入文档，
    /// 并在正文**为空**时跳过它 —— 否则一行纯显示公式会多出一个空段落（= 多一个空行 ✗）
    /// </summary>
    private static void AddParagraphWithFormulas(
        List<BlockNode> blocks, ParagraphNode paragraph, string text, Result result)
    {
        var displayBlocks = AddTextWithFormulas(paragraph, text, result);

        if (paragraph.Inlines.Count > 0) blocks.Add(paragraph);

        blocks.AddRange(displayBlocks);
    }

    private static void AppendText(ParagraphNode paragraph, string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        // 合并到上一个纯文本 Run（避免产生大量碎片节点 ✓）
        if (paragraph.Inlines.Count > 0 && paragraph.Inlines[^1] is RunNode last && last.Style == null)
        {
            last.Text += text;
            return;
        }

        paragraph.Inlines.Add(new RunNode { Text = text });
    }
}
