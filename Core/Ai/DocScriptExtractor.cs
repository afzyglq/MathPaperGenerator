using System.Text.RegularExpressions;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 从 AI 回复里**提取文档脚本**（把模型写的解释性文字剥掉，只留脚本体）。
///
/// <para><b>为什么在内核里</b>：这段逻辑原本是桌面窗口 `DocScriptImportWindow` 里的
/// <c>private static</c> 方法 ✗ —— 手机端（Avalonia）根本拿不到，于是"AI 出题"
/// 在手机上无法落地 ✓。它本身是**纯字符串处理、与平台无关** ✓，
/// 因此搬到内核，两端共用同一份提取规则 ✓
/// （与 <see cref="DocScriptPrompt"/> 同一套路：保命名空间搬移，调用点改动最小 ✓）。</para>
///
/// <para><b>为什么值得单独成类并配测试</b>：模型输出极不稳定 ——
/// 可能带代码块、可能不带、可能**被 max_tokens 截断**（代码块没闭合 ✗）、
/// 也可能在脚本前后写一堆寒暄 ✓。这些情况都只能靠"提取规则"兜住，
/// 而它们的正确性只能靠用例钉住（否则表现为"AI 生成的内容插不进文档" ✗ 且极难查 ✓）。</para>
/// </summary>
public static class DocScriptExtractor
{
    /// <summary>
    /// 从 AI 回复中提取脚本。依次尝试：
    ///   1. <c>```script … ```</c>（系统提示词约定的格式）
    ///   2. 任意 <c>```lang … ```</c> 代码块，取最长的、看起来像脚本的那个
    ///   3. 代码块**未闭合**（回复被 max_tokens 截断时很常见）：取开标记之后剩余的全部内容
    ///   4. 完全没有代码块，但正文本身就是脚本（含 # 标题 / @题号 / #geo）
    /// 全部失败才返回空字符串。
    /// </summary>
    public static string ExtractScriptCode(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return "";

        // 1. 约定的 ```script 代码块（允许 ```Script、行尾有额外说明、\r\n 或 \n）
        var m = Regex.Match(reply, @"```[ \t]*script[^\r\n]*\r?\n?([\s\S]*?)```", RegexOptions.IgnoreCase);
        if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
            return m.Groups[1].Value.Trim();

        // 2. 任意代码块，取最长且像脚本的
        var matches = Regex.Matches(reply, @"```[a-zA-Z]*[ \t]*\r?\n?([\s\S]*?)```");
        string best = "";
        foreach (Match mm in matches)
        {
            var c = mm.Groups[1].Value.Trim();
            if (c.Length > best.Length) best = c;
        }
        if (best.Length > 0 && LooksLikeScript(best)) return best;

        // 3a. ```script 开了但没闭合 → 取其后全部内容（截断场景）
        var openScript = Regex.Match(reply, @"```[ \t]*script", RegexOptions.IgnoreCase);
        if (openScript.Success)
        {
            int nl = reply.IndexOf('\n', openScript.Index);
            if (nl >= 0)
            {
                var tail = reply[(nl + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(tail)) return tail;
            }
        }

        // 3b. 任意代码块开了但没闭合 → 若后续内容像脚本则采用
        int anyFence = reply.IndexOf("```", StringComparison.Ordinal);
        if (anyFence >= 0)
        {
            int nl = reply.IndexOf('\n', anyFence);
            if (nl >= 0)
            {
                var tail = reply[(nl + 1)..].Trim();
                if (LooksLikeScript(tail)) return tail;
            }
        }

        // 4. 没有代码块：从正文里截出脚本体（跳过模型写在脚本前后的寒暄/说明）
        var body = TrimToScriptBody(reply);
        if (!string.IsNullOrEmpty(body)) return body;

        return "";
    }

    /// <summary>
    /// 从纯文本回复中截出脚本体：跳过脚本之前的寒暄/说明，返回从第一行"脚本特征行"开始的剩余内容。
    /// 用于模型没有按约定加 ```script 代码块、直接输出脚本的情况。
    /// </summary>
    public static string TrimToScriptBody(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (IsScriptMarkerLine(lines[i])) { start = i; break; }
        }
        if (start < 0) return "";

        return string.Join("\n", lines, start, lines.Length - start).Trim();
    }

    /// <summary>
    /// 是否是文档脚本的"特征行"：一级/二级标题、题号、选项、几何块、分页符。
    /// 原实现用"整串是否含 # 或 @ 或 geo"做字符级判断，既容易把寒暄误判为脚本，
    /// 也漏掉了被截断的情况，这里改为按行精确识别。
    /// </summary>
    public static bool IsScriptMarkerLine(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0) return false;

        // 标题 / 几何块 / 分页符
        if (line.StartsWith("#geo", StringComparison.OrdinalIgnoreCase)) return true;
        if (line.StartsWith("# ", StringComparison.Ordinal)) return true;
        if (line.StartsWith("## ", StringComparison.Ordinal)) return true;
        if (line == "---") return true;

        // @N 题号
        if (line.Length > 1 && line[0] == '@' && char.IsDigit(line[1])) return true;

        // A. / B. / C. / D. 选项
        if (line.Length > 2 &&
            (line[0] == 'A' || line[0] == 'B' || line[0] == 'C' || line[0] == 'D') &&
            line[1] == '.' && line[2] == ' ')
            return true;

        return false;
    }

    /// <summary>粗略判断一段文本是否像文档脚本（而不是模型的寒暄/说明文字）。</summary>
    public static bool LooksLikeScript(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains("#geo", StringComparison.OrdinalIgnoreCase)) return true;

        foreach (var raw in text.Split('\n'))
        {
            if (IsScriptMarkerLine(raw)) return true;
        }
        return false;
    }
}
