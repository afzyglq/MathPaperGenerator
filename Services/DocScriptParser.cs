using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.GeometryEditor3D;

namespace MathPaperGenerator.Services;

/// <summary>
/// 完整文档脚本解析器 - 支持文本、公式、几何、题目结构
///
/// 脚本格式设计（AI友好，紧凑高效）：
///
///   # 标题              一级标题（居中，加粗，大字号）
///   ## 标题             二级标题（加粗）
///   @N 题干             题目（N为题号，自动加粗）
///   A. 选项             选择题选项
///   B. 选项
///   C. 选项
///   D. 选项
///   $...$              LaTeX公式（内联）
///   #geo{ ... }        几何图形块（内部使用GeoScript语法，默认左对齐）
///   #geo[left]{ ... }  几何块左对齐（默认）
///   #geo[center]{ ...} 几何块居中对齐
///   #geo[right]{ ... } 几何块右对齐
///   ---                分页符(仅在需要时使用,不要每大题都加)
///   > 文本             提示/说明（斜体灰色）
///   空行               段落分隔
///   普通文本           普通段落
///
/// 示例：
///   # 初三数学测试卷
///   ## 一、选择题
///
///   @1 在$\triangle ABC$中，∠C=90°，AC=3，BC=4，则AB的长为？
///   A. 5
///   B. 6
///   C. 7
///   D. 8
///   #geo{
///   P A(0,0); P B(3,0); P C(0,4)
///   S A-B; S B-C; S C-A
///   V A-C-B
///   }
///
///   ## 二、填空题
///
///   @3 函数$y=x^2$的对称轴是____。
/// </summary>
public class DocScriptParser
{
    private FlowDocument _doc = new();
    private readonly List<string> _errors = new();

    public List<string> Errors => _errors;

    /// <summary>
    /// 解析文档脚本，生成FlowDocument
    /// </summary>
    public (FlowDocument doc, List<string> errors) Parse(string script, RichTextBoxEx? editor = null)
    {
        _doc = new FlowDocument();
        _errors.Clear();

        if (editor != null)
        {
            _doc.FontFamily = editor.Document.FontFamily;
            _doc.FontSize = editor.Document.FontSize;
            _doc.Foreground = editor.Document.Foreground;
        }

        // 按行分割处理
        var lines = script.Split('\n');
        int i = 0;

        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();

            // 空行跳过
            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            try
            {
                i = ParseLine(lines, i, editor);
            }
            catch (Exception ex)
            {
                _errors.Add($"第{i + 1}行: {ex.Message}");
                i++;
            }
        }

        return (_doc, _errors);
    }

    private int ParseLine(string[] lines, int i, RichTextBoxEx? editor)
    {
        var line = lines[i].TrimEnd('\r');
        var trimmed = line.Trim();

        // 注释
        if (trimmed.StartsWith("//"))
            return i + 1;

        // 分页符
        if (trimmed == "---")
        {
            var para = new Paragraph { BreakPageBefore = true };
            _doc.Blocks.Add(para);
            return i + 1;
        }

        // 一级标题
        if (trimmed.StartsWith("# ") && !trimmed.StartsWith("## "))
        {
            var title = trimmed[2..].Trim();
            var para = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 12, 0, 6),
            };
            para.Inlines.Add(new Run(title)
            {
                FontSize = 18,
                FontWeight = FontWeights.Bold,
            });
            _doc.Blocks.Add(para);
            return i + 1;
        }

        // 二级标题
        if (trimmed.StartsWith("## "))
        {
            var title = trimmed[3..].Trim();
            var para = new Paragraph
            {
                Margin = new Thickness(0, 10, 0, 4),
            };
            para.Inlines.Add(new Run(title)
            {
                FontSize = 15,
                FontWeight = FontWeights.Bold,
            });
            _doc.Blocks.Add(para);
            return i + 1;
        }

        // 立体几何图形块 #geo3d{ ... }
        //
        // 必须排在 #geo 之前：'#geo' 是 '#geo3d' 的前缀，若先判 #geo，
        // 3D 块会被当成 2D 块交给 2D 解析器处理 —— 结果是"图形不见了"（点坐标三元会被判为非法），
        // 而错误信息还会指向 2D 的语法，极难联想到是分派顺序的问题。
        if (trimmed.StartsWith("#geo3d"))
        {
            return ParseGeo3DBlock(lines, i, editor);
        }

        // 几何图形块 #geo{ ... }
        if (trimmed.StartsWith("#geo"))
        {
            return ParseGeoBlock(lines, i, editor);
        }

        // 题目 @N
        if (trimmed.StartsWith("@"))
        {
            return ParseQuestion(lines, i);
        }

        // 选项 A. B. C. D.
        if (Regex.IsMatch(trimmed, @"^[A-D]\.\s"))
        {
            var para = new Paragraph
            {
                Margin = new Thickness(40, 2, 0, 2),
            };
            var extra = new List<Block>();
            AddTextWithFormulas(para, trimmed, extra);
            _doc.Blocks.Add(para);
            _doc.Blocks.AddRange(extra);
            return i + 1;
        }

        // 提示/说明 >
        if (trimmed.StartsWith("> "))
        {
            var para = new Paragraph
            {
                Margin = new Thickness(20, 4, 20, 4),
            };
            var run = new Run(trimmed[2..].Trim())
            {
                FontStyle = FontStyles.Italic,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
            };
            para.Inlines.Add(run);
            _doc.Blocks.Add(para);
            return i + 1;
        }

        // 普通段落（可能跨多行直到空行）
        return ParseParagraph(lines, i);
    }

    /// <summary>
    /// 解析题目：@N 题干文本
    /// </summary>
    private int ParseQuestion(string[] lines, int i)
    {
        var trimmed = lines[i].Trim();
        // 提取题号
        var match = Regex.Match(trimmed, @"^@(\d+)\s*(.*)");
        string num = match.Groups[1].Value;
        string content = match.Groups[2].Value;

        var para = new Paragraph
        {
            Margin = new Thickness(0, 6, 0, 2),
        };
        // 题号加粗
        para.Inlines.Add(new Run($"{num}. ")
        {
            FontWeight = FontWeights.Bold,
        });
        // 题干内容（含公式）
        var extraBlocks = new List<Block>();
        AddTextWithFormulas(para, content, extraBlocks);
        _doc.Blocks.Add(para);
        _doc.Blocks.AddRange(extraBlocks);

        return i + 1;
    }

    /// <summary>
    /// 解析几何图形块
    /// 支持可选对齐参数：#geo[left]{...} / #geo[right]{...} / #geo[center]{...}
    /// 默认左对齐。
    /// </summary>
    private int ParseGeoBlock(string[] lines, int startLine, RichTextBoxEx? editor)
    {
        // 收集 #geo{ 到 } 之间的内容
        var firstLine = lines[startLine].Trim();

        // 解析可选对齐参数 #geo[align]
        var alignment = ParseAlignment("#geo", ref firstLine);

        var (geoScript, endLine) = CollectBraceContent(lines, firstLine, startLine);

        // 解析几何脚本
        var parser = new GeoScriptParser();
        var (objects, coord, functions, geoErrors) = parser.Parse(geoScript);

        if (geoErrors.Count > 0)
        {
            foreach (var e in geoErrors)
                _errors.Add($"几何块(第{startLine + 1}行起): {e}");
        }

        // 创建几何图片并插入文档（有几何对象或函数均可）
        if (objects.Count > 0 || functions.Count > 0)
        {
            // 统一走 GeoRenderHelper：它内部使用坐标系副本，因此不再改写 coord
            //（此前 tempCanvas.Coord = coord 与下面的 editData.Coord = coord 是同一个对象，
            // 渲染过程中的"自动适配画布"会把它改掉）。
            //
            // 缓存键取该几何块的脚本原文：实时预览在用户每次输入后都会重新解析整篇脚本，
            // 未改动的几何块脚本原文不变，必然命中缓存，从而跳过整张图的重新绘制。
            var drawing = GeoRenderHelper.RenderFromParts(
                objects, functions, coord, useMathCoords: true, foreground: null,
                canvasWidth: 700, canvasHeight: 500, cacheKey: geoScript);

            var editData = new GeometryEditData
            {
                Objects = objects.ToList(),
                Coord = coord,
                Functions = functions.ToList(),
                UseMathCoords = true,
            };

            // 创建段落承载图片（对齐方式由 #geo[align] 指定，默认左对齐）
            var para = new Paragraph
            {
                TextAlignment = alignment,
                Margin = new Thickness(0, 4, 0, 4),
            };

            var container = new GeoImageContainer();
            container.Drawing = drawing;
            container.EditData = editData;
            container.RequestEdit += (c) =>
            {
                if (System.Windows.Application.Current.MainWindow is MainWindow mw)
                    mw.HandleGeoEditRequest(c);
            };

            para.Inlines.Add(new InlineUIContainer(container));
            para.Inlines.Add(new Run(" "));
            _doc.Blocks.Add(para);
        }

        return endLine + 1;
    }

    /// <summary>
    /// 解析立体几何图形块 <c>#geo3d[align]{...}</c>。
    ///
    /// <para>与 2D 块共用对齐参数与括号收集（见 <see cref="ParseAlignment"/> /
    /// <see cref="CollectBraceContent"/>），避免两套块解析逻辑各自演化。</para>
    /// </summary>
    private int ParseGeo3DBlock(string[] lines, int startLine, RichTextBoxEx? editor)
    {
        var firstLine = lines[startLine].Trim();
        var alignment = ParseAlignment("#geo3d", ref firstLine);

        var (script, endLine) = CollectBraceContent(lines, firstLine, startLine);

        var parser = new GeoScriptParser3D();
        var (objects, coord, functions, errors) = parser.Parse(script);

        foreach (var e in errors)
            _errors.Add($"3D几何块(第{startLine + 1}行起): {e}");

        // 函数与曲面在解析阶段只得到"定义"，真正采样成网格在 Scene3DBuilder 里做
        //（与 3D 脚本导入窗口共用同一实现与同一份缓存）
        var built = Scene3DBuilder.Build(objects, coord, functions);

        // 曲面跳过发散区域、达到面数上限这类"结果不完整"必须告诉用户，
        // 否则他只会看到曲面缺了一块，却完全不知道该改什么
        foreach (var note in built.Notes)
            _errors.Add($"3D几何块(第{startLine + 1}行起): {note}");

        if (!built.HasObjects)
            return endLine + 1;

        var editData = new GeometryEditData
        {
            Dimension = GeometryDimension.ThreeD,
            Scene3D = built.Scene.ToJson(),
        };

        // 走统一入口：它按维度分派到 SceneRenderer3D（3D 不用缓存，理由见 GeoRenderHelper）
        var drawing = GeoRenderHelper.Render(editData, null, 700, 500);

        var para = new Paragraph
        {
            TextAlignment = alignment,
            Margin = new Thickness(0, 4, 0, 4),
        };

        var container = new GeoImageContainer
        {
            Drawing = drawing,
            EditData = editData,
        };

        container.RequestEdit += (c) =>
        {
            if (System.Windows.Application.Current.MainWindow is MainWindow mw)
                mw.HandleGeoEditRequest(c);
        };

        para.Inlines.Add(new InlineUIContainer(container));
        para.Inlines.Add(new Run(" "));
        _doc.Blocks.Add(para);

        return endLine + 1;
    }

    /// <summary>
    /// 解析块关键字之后的可选对齐参数（<c>#geo[center]{...}</c>），并把已消费的部分从首行去掉，
    /// 便于后续查找左花括号。2D 与 3D 块共用。
    /// </summary>
    private static TextAlignment ParseAlignment(string keyword, ref string firstLine)
    {
        var alignment = TextAlignment.Left;
        var keywordEnd = keyword.Length;

        if (firstLine.Length > keywordEnd && firstLine[keywordEnd] == '[')
        {
            var closeBracket = firstLine.IndexOf(']', keywordEnd + 1);

            if (closeBracket >= 0)
            {
                var alignStr = firstLine[(keywordEnd + 1)..closeBracket].Trim().ToLowerInvariant();

                alignment = alignStr switch
                {
                    "center" => TextAlignment.Center,
                    "right" => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };

                firstLine = keyword + firstLine[(closeBracket + 1)..];
            }
        }

        return alignment;
    }

    /// <summary>
    /// 收集块内 <c>{</c> 到 <c>}</c> 之间的脚本（支持单行与跨行），返回内容与结束行号。
    /// 2D 与 3D 块共用。
    /// </summary>
    private static (string Content, int EndLine) CollectBraceContent(string[] lines, string firstLine,
        int startLine)
    {
        var braceStart = firstLine.IndexOf('{');
        if (braceStart < 0) return (string.Empty, startLine);

        var afterBrace = firstLine[(braceStart + 1)..];
        var closeIdx = afterBrace.IndexOf('}');

        if (closeIdx >= 0)
        {
            // 单行 #geo{...}
            return (afterBrace[..closeIdx], startLine);
        }

        var sb = new System.Text.StringBuilder();
        sb.Append(afterBrace);
        sb.Append('\n');

        var endLine = startLine;

        for (var j = startLine + 1; j < lines.Length; j++)
        {
            var l = lines[j].TrimEnd('\r');
            var close = l.IndexOf('}');

            if (close >= 0)
            {
                sb.Append(l[..close]);
                endLine = j;
                break;
            }

            sb.Append(l);
            sb.Append('\n');
            endLine = j;
        }

        return (sb.ToString(), endLine);
    }

    /// <summary>
    /// 解析普通段落（连续非空行合并为一个段落）
    /// </summary>
    private int ParseParagraph(string[] lines, int i)
    {
        var para = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
        var text = lines[i].TrimEnd('\r').Trim();
        var extraBlocks = new List<Block>();
        AddTextWithFormulas(para, text, extraBlocks);
        _doc.Blocks.Add(para);
        _doc.Blocks.AddRange(extraBlocks);
        return i + 1;
    }

    /// <summary>
    /// 向段落添加文本，自动识别 $...$ 内联公式和 $$...$$ 显示公式。
    /// $$...$$ 会拆分为独立居中段落（显示模式）。
    /// </summary>
    private void AddTextWithFormulas(Paragraph para, string text, List<Block>? extraBlocks = null)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            // 优先检测 $$...$$ (显示模式)
            if (pos + 1 < text.Length && text[pos] == '$' && text[pos + 1] == '$')
            {
                int displayEnd = text.IndexOf("$$", pos + 2, StringComparison.Ordinal);
                if (displayEnd >= 0)
                {
                    string displayFormula = text[(pos + 2)..displayEnd].Trim();
                    if (!string.IsNullOrEmpty(displayFormula))
                    {
                        try
                        {
                            // 降级必须看得见：不支持的写法会被换成 [?]，若不同时说明是哪一处，
                            // 公式看上去"渲染成功"，实际是残缺的 —— 比渲染失败更危险。
                            ReportFormulaRepairs(displayFormula);

                            var latex = new LatexRenderService(18);
                            var fic = new FormulaInlineControl(displayFormula, latex, null, displayMode: true);
                            // 显示模式公式放入独立居中段落
                            var displayPara = new Paragraph
                            {
                                TextAlignment = TextAlignment.Center,
                                Margin = new Thickness(0, 4, 0, 4),
                            };
                            displayPara.Inlines.Add(new InlineUIContainer(fic) { BaselineAlignment = BaselineAlignment.Center });
                            // 交给调用方在当前段落之后追加，避免公式段落被插到其前置文字之前
                            // （原实现直接 _doc.Blocks.Add，而此时承载文字的前置段落尚未加入文档）
                            if (extraBlocks != null) extraBlocks.Add(displayPara);
                            else _doc.Blocks.Add(displayPara);
                        }
                        catch (Exception ex)
                        {
                            // 不静默回退：用户需要知道"是哪一条公式没渲染、为什么不支持"，
                            // 否则只会看到一段 LaTeX 源码，误以为是程序坏了。
                            // 报出公式原文而不是行号，是因为用户在编辑器里能直接搜到它。
                            _errors.Add(DescribeFormulaFailure(displayFormula, ex));

                            para.Inlines.Add(new Run($"$${displayFormula}$$"));
                        }
                    }
                    pos = displayEnd + 2;
                    continue;
                }
            }

            // 检测 $...$ (内联模式)，跳过 $$ 的情况
            int dollarPos = -1;
            for (int j = pos; j < text.Length; j++)
            {
                if (text[j] == '$')
                {
                    // 跳过 $$ 的第二个 $
                    if (j + 1 < text.Length && text[j + 1] == '$')
                    {
                        j++; // 跳过下一个 $
                        continue;
                    }
                    dollarPos = j;
                    break;
                }
            }

            if (dollarPos < 0)
            {
                // 剩余纯文本
                if (pos < text.Length)
                    para.Inlines.Add(new Run(text[pos..]));
                break;
            }

            // 公式前的文本
            if (dollarPos > pos)
                para.Inlines.Add(new Run(text[pos..dollarPos]));

            // 查找结束$
            int endPos = text.IndexOf('$', dollarPos + 1);
            if (endPos < 0)
            {
                // 没有结束$，作为普通文本
                para.Inlines.Add(new Run(text[dollarPos..]));
                break;
            }

            // 提取公式
            string formula = text[(dollarPos + 1)..endPos];
            if (!string.IsNullOrEmpty(formula))
            {
                // 创建公式控件
                try
                {
                    ReportFormulaRepairs(formula);

                    var latex = new LatexRenderService(18);
                    var fic = new FormulaInlineControl(formula, latex);
                    para.Inlines.Add(new InlineUIContainer(fic) { BaselineAlignment = BaselineAlignment.Center });
                }
                catch (Exception ex)
                {
                    _errors.Add(DescribeFormulaFailure(formula, ex));
                    para.Inlines.Add(new Run($"${formula}$"));
                }
            }

            pos = endPos + 1;
        }
    }

    /// <summary>
    /// 组织"公式渲染失败"的报告文本。
    ///
    /// <para>报告里必须带上**规范化之后的**文本与底层库的原始原因：只报原文的话，
    /// 用户看不出问题出在自己写的命令上、还是出在规范化转换上（两者都真实发生过）。</para>
    /// </summary>
    private static string DescribeFormulaFailure(string latex, Exception ex)
    {
        var reason = ex.Message;

        if (LatexRenderService.TryParse(latex, out var normalized, out var parseError)
            && parseError != null)
        {
            reason = parseError;
        }

        var message = $"公式「{Preview(latex)}」无法渲染，已按原文显示。原因：{reason}";

        // 规范化改变了文本时一并报出来，便于区分"原式的问题"与"转换的问题"
        if (!string.Equals(normalized, latex, StringComparison.Ordinal))
            message += $"（规范化后：{Preview(normalized)}）";

        return message;
    }

    /// <summary>截断过长的文本，避免错误提示占满状态栏。</summary>
    private static string Preview(string text, int max = 48) =>
        text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// 报告公式里被**降级替换**掉的写法。
    ///
    /// <para>公式里的不支持的写法会被替换成 <c>[?]</c> 占位，从而保住其余部分照常排版。
    /// 但这件事必须报出来：否则用户看到的是一个"渲染成功"却少了内容的公式 ——
    /// 在数学卷子里，一个静默残缺的公式比一个明显失败的公式危险得多。</para>
    ///
    /// <para>只在公式**确实渲染成功**时才报降级明细；完全失败的情况由 catch 分支负责报错，
    /// 两条路径不会重复打扰用户。</para>
    /// </summary>
    private void ReportFormulaRepairs(string latex)
    {
        if (!LatexRenderService.TryParse(latex, out _, out _, out var repairs) || repairs.Count == 0)
            return;

        _errors.Add($"公式「{Preview(latex)}」有 {repairs.Count} 处不支持的写法"
                    + $"（{string.Join("、", repairs)}），已在公式中用 [?] 标出");
    }
}
