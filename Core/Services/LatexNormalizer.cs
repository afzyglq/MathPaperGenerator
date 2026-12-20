using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MathPaperGenerator.Services;

/// <summary>
/// LaTeX 规范化与**可见降级**（平台无关）。
///
/// <para>拆出来的理由：这一层是纯字符串处理，却被文档、AI、几何三处共用；
/// 而它原本与 WpfMath 的渲染代码挤在同一个文件里，手机端（AvaloniaMath）无法复用。
/// 拆开之后两端共用同一份规范化与降级规则，公式行为不会分叉。</para>
///
/// <para><b>解析器由平台注入</b>（见 <see cref="TryNormalize"/>）："解析"必须依赖具体库，
/// 但"降级规则"依赖的是库抛出的**异常文本**，而 WpfMath 与 AvaloniaMath 同属 XAML-Math 项目、
/// 异常文本一致，因此降级规则可以完全共用。</para>
///
/// <para>文件里提到 WpfMath 的地方是**实测来源**的记录（哪条映射是为绕开哪个库的限制），
/// 结论对两个同源库都成立。</para>
/// </summary>
public static class LatexNormalizer
{
    /// <summary>
    /// 去除首尾的 $ 或 $$ 定界符（容错处理）。
    /// </summary>
    private static string StripDelimiters(string latex)
    {
        latex = latex.Trim();
        if (latex.StartsWith("$$") && latex.EndsWith("$$") && latex.Length >= 4)
            return latex[2..^2].Trim();
        if (latex.StartsWith('$') && latex.EndsWith('$') && latex.Length >= 2)
            return latex[1..^1].Trim();
        return latex;
    }

    /// <summary>
    /// 预处理 LaTeX：
    /// 1. WpfMath 不支持 AMS 扩展命令（\dfrac/\tfrac/\dbinom），替换为等价标准命令。
    /// 2. WpfMath 解析器不识别 Unicode 字符（如 ° × ÷ ± ≤ 等），遇到会抛 TexException
    ///    导致整个公式渲染为空。这里将常见 Unicode 数学符号替换为对应 LaTeX 命令。
    /// </summary>
    private static string PreProcess(string latex)
    {
        latex = StripDelimiters(latex);
        // 用正则按词边界替换，避免误伤 \dfracxx 这类
        latex = Regex.Replace(latex, @"\\dfrac\b", @"\frac");
        latex = Regex.Replace(latex, @"\\tfrac\b", @"\frac");
        latex = Regex.Replace(latex, @"\\dbinom\b", @"\binom");
        latex = Regex.Replace(latex, @"\\cfrac\b", @"\frac");

        // ===== 以下映射全部由 LatexSupportProbeTests / LatexReplacementProbeTests 实测确定 =====
        //
        // 每一条替身都必须先经探针确认"确实能渲染"才允许写进这里。
        // 否则很容易替换成另一个同样不支持的写法 —— 错误信息从"不认识 \quad"
        // 变成"不认识 \hspace"，用户得不到任何改善，却多了一层难以排查的转换。

        // 反斜杠 + 空格：LaTeX 里最常用的显式空格，而 WpfMath 不认它。
        //
        // 这是实际影响最大的一条：AI 生成的公式里 \Rightarrow 两侧几乎总是写成 "\ \Rightarrow\ "，
        // 于是整条等式渲染失败、回退成源码。它曾经是"有些公式渲染不出来"的唯一原因。
        //
        // 替换成 \;（厚空格）而不是字面空格：数学模式下字面空格会被吞掉，
        // 那样虽然能渲染，但 a\ b 会挤成 ab，损失了原意。
        //
        // 负向后行断言 (?<!\\) 是必需的：矩阵与 align 里的行分隔符 \\ 后面常跟空格，
        // 不加这条会把 \\ 拆坏（变成 "\ b"）。
        latex = Regex.Replace(latex, @"(?<!\\)\\ ", @"\;");

        // 尺寸前缀与纯样式命令：只是排版提示，去掉即可（\big( → ( ）
        latex = Regex.Replace(latex, @"\\(big|Big|bigg|Bigg)\b", string.Empty);
        latex = Regex.Replace(latex, @"\\displaystyle\b", string.Empty);

        // 空距命令：WpfMath 没有 \quad/\qquad，用厚空格近似（\quad ≈ 1em ≈ 4×\;）
        latex = Regex.Replace(latex, @"\\qquad\b", @"\;\;\;\;\;\;\;\;");
        latex = Regex.Replace(latex, @"\\quad\b", @"\;\;\;\;");

        // 箭头装饰：\overrightarrow 不支持，用 \vec 近似（箭头会窄一些，方向含义不变）
        latex = Regex.Replace(latex, @"\\overrightarrow\b", @"\vec");

        // \notin 是标准 LaTeX 写法，但 WpfMath 不支持；\not\in 可用且含义相同
        latex = Regex.Replace(latex, @"\\notin\b", @"\not\in");

        // \Longrightarrow 不支持，短写形式 \Rightarrow 支持且含义相同
        latex = Regex.Replace(latex, @"\\Longrightarrow\b", @"\Rightarrow");
        latex = Regex.Replace(latex, @"\\Longleftarrow\b", @"\Leftarrow");

        // 文本/样式包裹：\operatorname 与 \mathbf 都不支持，但 \mathrm 支持
        latex = Regex.Replace(latex, @"\\operatorname\b", @"\mathrm");
        latex = Regex.Replace(latex, @"\\mathbf\b", @"\mathrm");

        // 竖排省略号：WpfMath 没有对应字形，退化为水平省略号。
        // 形状不同（这是真实的覆盖面缺口），但比整条公式渲染失败要好得多。
        latex = Regex.Replace(latex, @"\\vdots\b", @"\cdots");
        latex = Regex.Replace(latex, @"\\ddots\b", @"\cdots");

        // 转义下划线：数学模式下 _ 只能作下标运算符，要显示下划线必须放进文本模式
        latex = Regex.Replace(latex, @"\\_", @"\text{_}");

        // 转义标点：\$ \# \& 都是标准 LaTeX，但 WpfMath 不支持。
        // 不能只是把反斜杠去掉 —— 那样会留下一个裸字符，报 Unknown character，
        // 整条公式照样失败。放进文本模式才能正确显示。
        //
        // 用 string.Replace 而不是 Regex.Replace：替换文本 \text{$} 里含 $，
        // 而 $ 在正则的替换串里有特殊含义（$1、$& 等），走正则要额外转义，容易出错。
        latex = latex.Replace(@"\$", @"\text{$}");
        latex = latex.Replace(@"\#", @"\text{#}");
        latex = latex.Replace(@"\&", @"\text{&}");

        // 落单的反斜杠：后面既不是字母（命令名）也不是受支持的控制符号时，直接去掉。
        //
        // 这是「单个 \ 就让整条公式渲染成源码」的根因。它是怎么产生的：
        //   公式结尾写成 "\ "（反斜杠+空格）→ 上一步的 Trim() 把那个空格吃掉
        //   → 只剩一个孤零零的反斜杠 → 报 Unfinished escape sequence → 整条公式回退成源码。
        // 反斜杠本身不承载任何数学内容，去掉不会算错，因此这里可以安全地删。
        //
        // 保留集：{ } 分组、\\ 行分隔符、,;!: 空距、% 转义百分号（均已实测支持）。
        // 不在保留集里的（如 \[ \] \$ \# \&）都是 WpfMath 不支持的写法，
        // 去掉反斜杠后由解析与降级逻辑接管。
        latex = Regex.Replace(latex, @"\\(?![A-Za-z{}\\ ,;!:%])", string.Empty);

        // ===== Unicode 数学符号 → LaTeX 命令 =====
        //
        // 统一走 ReplaceSymbol（它会补上必要的命令分隔符），不要在这里直接 Replace。
        foreach (var (symbol, command) in UnicodeMathSymbols)
            latex = ReplaceSymbol(latex, symbol, command);

        // √ 需要特殊处理：必须把紧随其后的操作数包进花括号（√2 → \sqrt{2}），
        // 直接替换成 \sqrt 会得到 \sqrt2，被解析成不存在的命令。
        latex = ReplaceSqrtSymbol(latex);

        return latex;
    }

    /// <summary>
    /// Unicode 数学符号 → LaTeX 命令。
    ///
    /// <para>顺序无关（各符号是不同的码位，不存在前缀包含），但同一字符只应出现一次。</para>
    /// </summary>
    private static readonly (string Symbol, string Command)[] UnicodeMathSymbols =
    {
        // 度与运算符
        ("°", @"^{\circ}"),
        ("×", @"\times"), ("÷", @"\div"), ("±", @"\pm"), ("∓", @"\mp"), ("·", @"\cdot"),
        // 关系符
        ("≤", @"\leq"), ("≥", @"\geq"), ("≠", @"\neq"),
        ("≈", @"\approx"), ("≡", @"\equiv"), ("∝", @"\propto"),
        // 集合。∉ 用 \not\in 而不是 \notin —— 后者不被 WpfMath 支持（由 Unicode 整表测试抓出）
        ("∈", @"\in"), ("∉", @"\not\in"),
        ("⊆", @"\subseteq"), ("⊂", @"\subset"), ("⊇", @"\supseteq"), ("⊃", @"\supset"),
        ("∪", @"\cup"), ("∩", @"\cap"), ("∅", @"\emptyset"),
        // 箭头
        ("→", @"\rightarrow"), ("←", @"\leftarrow"), ("⇒", @"\Rightarrow"),
        ("⇐", @"\Leftarrow"), ("↔", @"\leftrightarrow"),
        // 大写希腊字母
        ("Δ", @"\Delta"), ("Σ", @"\Sigma"), ("Π", @"\Pi"), ("Ω", @"\Omega"),
        ("Γ", @"\Gamma"), ("Θ", @"\Theta"), ("Λ", @"\Lambda"), ("Φ", @"\Phi"),
        // 其它。竖排/斜排省略号没有对应字形，退化为水平省略号（形状不同，语义可读）
        ("∞", @"\infty"), ("∂", @"\partial"), ("∇", @"\nabla"),
        ("…", @"\ldots"), ("⋯", @"\cdots"), ("⋮", @"\cdots"), ("⋱", @"\cdots"),
        // 小写希腊字母
        ("α", @"\alpha"), ("β", @"\beta"), ("γ", @"\gamma"), ("δ", @"\delta"),
        ("ε", @"\epsilon"), ("ζ", @"\zeta"), ("η", @"\eta"), ("θ", @"\theta"),
        ("ι", @"\iota"), ("κ", @"\kappa"), ("λ", @"\lambda"), ("μ", @"\mu"),
        ("ν", @"\nu"), ("ξ", @"\xi"), ("π", @"\pi"), ("ρ", @"\rho"),
        ("σ", @"\sigma"), ("τ", @"\tau"), ("φ", @"\phi"), ("χ", @"\chi"),
        ("ψ", @"\psi"), ("ω", @"\omega"),
    };

    /// <summary>
    /// 把一个 Unicode 符号替换成 LaTeX 命令，并在命令后补一个空组 <c>{}</c>。
    ///
    /// <para><b>这个空组不是装饰，是必需的</b>：LaTeX 命令名由**连续的字母**组成。
    /// 若把 <c>≠</c> 直接换成 <c>\neq</c>，那么 <c>a≠b</c> 会变成 <c>a\neqb</c> ——
    /// 被解析成根本不存在的命令 <c>\neqb</c>，整条公式渲染失败。</para>
    ///
    /// <para>用空组而不是空格：空格在数学模式下可能被渲染成实际间隙
    /// （<c>\Delta ABC</c> 会变成 "Δ ABC"），而空组宽度为零，
    /// <c>\Delta{}ABC</c> 渲染出来仍是连写的 ΔABC。</para>
    ///
    /// <para>这不是假想问题：整表测试发现**所有紧挨字母的符号**都会因此失败，
    /// 而表里每个条目单看都正确 —— 这类"看起来对、实际全错"的映射必须靠测试兜住。</para>
    /// </summary>
    private static string ReplaceSymbol(string latex, string symbol, string command)
    {
        if (!latex.Contains(symbol, StringComparison.Ordinal)) return latex;

        // 命令本身以 } 结尾时（如 ^{\circ}）无需再补空组
        var suffix = command.EndsWith('}') ? string.Empty : "{}";

        return latex.Replace(symbol, command + suffix);
    }

    /// <summary>
    /// 把 Unicode 根号 "√" 转换为 LaTeX 的 \sqrt{...}。
    /// 不能简单替换为 "\sqrt"：√2 会变成 \sqrt2，而正确写法是 \sqrt{2}，
    /// 前者会被 WpfMath 判为语法错误，导致整个公式渲染为空。
    /// 这里把紧随其后的一个"原子"（括号组 / 命令名 / 数字或字母串）包进花括号。
    /// </summary>
    private static string ReplaceSqrtSymbol(string latex)
    {
        int idx = latex.IndexOf('√');
        if (idx < 0) return latex;

        var sb = new StringBuilder(latex.Length + 8);
        int pos = 0;
        while (idx >= 0)
        {
            sb.Append(latex, pos, idx - pos);

            int i = idx + 1;
            while (i < latex.Length && latex[i] == ' ') i++; // 跳过空格

            int end = ScanSqrtOperand(latex, i);
            if (end <= i)
            {
                // 后面没有可识别的操作数：保持原样，避免生成非法公式
                sb.Append(@"\sqrt");
                pos = idx + 1;
            }
            else
            {
                sb.Append(@"\sqrt{");
                sb.Append(latex, i, end - i);
                sb.Append('}');
                pos = end;
            }

            idx = latex.IndexOf('√', pos);
        }

        sb.Append(latex, pos, latex.Length - pos);
        return sb.ToString();
    }

    /// <summary>从 start 处扫描 \sqrt 的操作数，返回其结束位置（不含）。</summary>
    private static int ScanSqrtOperand(string s, int start)
    {
        if (start >= s.Length) return start;

        char open = s[start];
        if (open == '{' || open == '(' || open == '[')
        {
            char close = open == '{' ? '}' : (open == '(' ? ')' : ']');
            int depth = 0;
            for (int i = start; i < s.Length; i++)
            {
                if (s[i] == open) depth++;
                else if (s[i] == close)
                {
                    depth--;
                    if (depth == 0) return i + 1;
                }
            }
            return s.Length;
        }

        if (open == '\\')
        {
            int i = start + 1;
            while (i < s.Length && char.IsLetter(s[i])) i++;
            return i; // 形如 \alpha 的命令名
        }

        int j = start;
        while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '.')) j++;
        return j;
    }
    /// <summary>降级标记：替代无法渲染的写法，使公式其余部分仍可显示。</summary>
    private const string UnsupportedMarker = @"\text{[?]}";

    /// <summary>
    /// 降级重试的次数上限。
    ///
    /// <para>每轮只处理**一处**（底层库一次只报一个无法识别的写法），
    /// 因此上限要够容纳一条公式里的多处问题；设上限是为了防止病态输入把解析拖成死循环。</para>
    /// </summary>
    private const int MaxRepairAttempts = 12;
    /// <summary>
    /// 把一处"无法识别的写法"替换成<b>可见的降级标记</b>。
    ///
    /// <para><b>为什么是替换成 <c>[?]</c> 而不是删掉</b>：删掉一部分公式会**改变数学含义** ——
    /// 一个"看起来正常、其实算错了"的公式，比一个明显渲染失败的公式危险得多。
    /// 用占位标记既保住了上下文（其余部分照常排版），又让缺失处一眼可见；
    /// 具体是哪个写法，由调用方另行提示。</para>
    ///
    /// <para>只依赖底层异常文本里的写法名（<c>'name'</c> / <c>"name"</c>），
    /// 不做任何猜测式修复 —— 猜错会静默改掉公式。</para>
    /// </summary>
    /// <returns>是否修掉了一处（<c>false</c> 表示该错误无法定位，重试没有意义）。</returns>
    private static bool TryRepair(ref string latex, string message, List<string> repairs)
    {
        // 1) 未知命令 / 控制符号
        var command = Regex.Match(message,
            @"Unknown symbol or command or predefined TeXFormula: '(?<name>.*)'");

        if (command.Success)
        {
            var name = command.Groups["name"].Value;
            if (name.Length == 0) return false;

            // 字母命令（\alpha）后必须是非字母，否则修 \b 时会误伤 \beta；
            // 单字符控制符号（\$ \# \&）的名字本身就是符号，没有边界问题
            var pattern = name.All(char.IsLetter)
                ? @"\\" + Regex.Escape(name) + @"(?![A-Za-z])"
                : @"\\" + Regex.Escape(name);

            if (!Regex.IsMatch(latex, pattern)) return false;

            latex = Regex.Replace(latex, pattern, UnsupportedMarker);
            repairs.Add($@"\{name}");
            return true;
        }

        // 2) 未知环境：整个环境块一起替换。
        //    块内的 & 只在该环境里合法，单独留下会引发连锁错误。
        var environment = Regex.Match(message,
            @"Unknown environment name for the \\begin command: ""(?<name>.+)""");

        if (environment.Success)
        {
            var rawName = environment.Groups["name"].Value;
            var name = Regex.Escape(rawName);
            var pattern = @"\\begin\{" + name + @"\}.*?\\end\{" + name + @"\}";

            if (!Regex.IsMatch(latex, pattern, RegexOptions.Singleline)) return false;

            latex = Regex.Replace(latex, pattern, UnsupportedMarker, RegexOptions.Singleline);
            repairs.Add($"{rawName} 环境");
            return true;
        }

        // 3) 单个无法识别的字符（落单的 & # $ 之类）。
        //    这条是兜底：即使上面某个转义映射漏掉了，也不会让整条公式失败。
        var character = Regex.Match(message, @"Unknown character : '(?<char>.*)'");

        if (character.Success)
        {
            var raw = character.Groups["char"].Value;
            if (raw.Length == 0) return false;

            var pattern = Regex.Escape(raw);
            if (!Regex.IsMatch(latex, pattern)) return false;

            latex = Regex.Replace(latex, pattern, UnsupportedMarker);
            repairs.Add(raw);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 规范化 → 试解析 → 可见降级的**唯一实现**（两端共用）。
    ///
    /// <para><paramref name="tryParse"/> 由平台提供：解析成功返回 <c>null</c>，
    /// 失败返回底层库的**错误文本**（降级规则要从里面提取无法识别的写法名）。</para>
    ///
    /// <para>降级是**看得见**的：无法识别的写法会被换成 <c>[?]</c> 占位而不是删掉 ——
    /// 删掉会改变数学含义，一个"看着正常、其实少了内容"的公式比明显报错更危险。
    /// 被替换掉的写法通过 <paramref name="repairs"/> 报给调用方。</para>
    /// </summary>
    public static bool TryNormalize(string latex, Func<string, string?> tryParse,
        out string normalized, out string? error, out List<string> repairs)
    {
        repairs = new List<string>();
        error = null;

        try
        {
            normalized = PreProcess(latex);
        }
        catch (Exception ex)
        {
            normalized = string.Empty;
            error = $"规范化失败：{ex.Message}";
            return false;
        }

        for (var attempt = 0; attempt <= MaxRepairAttempts; attempt++)
        {
            var failure = tryParse(normalized);

            if (failure == null) return true;

            error = failure;

            // 只处理"能定位到具体写法"的错误。括号不配对之类的语法错误
            // 重试多少次结果都一样，直接放弃（继续重试只会浪费时间）。
            if (!TryRepair(ref normalized, failure, repairs)) return false;
        }

        error = $"公式里不被支持的写法过多（已降级 {MaxRepairAttempts} 处仍未成功）";
        return false;
    }
}
