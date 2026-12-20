using System.Text;

namespace MathPaperGenerator.GeometryEditor;

// ===== 本文件由 GeometryEditor/GeometryModels.cs 拆分而来（原第 1248-1724 行）=====
//
// 拆分原因：求值器被 2D 几何与 3D 曲面/脚本**双方**使用，属于平台无关逻辑，
// 必须脱离那个含 GeoObject.Render(DrawingContext) 的 WPF 文件，手机端才能复用。
// 内容为逐字搬移，未做任何改动。

/// <summary>
/// 数学表达式求值器
/// 支持变量 x（显函数）和 x,y（隐函数）两种模式。
///
/// === LaTeX 规范化 ===
/// 输入表达式可以是纯数学记法（如 2*x+1）或 LaTeX 记法（如 \frac{1}{2}）。
/// 求值前会自动将 LaTeX 记法转换为解析器可识别的形式：
///   \frac{a}{b}        → (a)/(b)          分式（用平衡括号匹配，非朴素替换）
///   \sqrt{a}           → sqrt(a)          平方根
///   \sqrt[n]{a}        → (a)^(1/(n))      n次根
///   \cdot \times       → *                乘号
///   \div               → /                除号
///   \left( \right)     → ( )              定界括号
///   \left[ \right]     → [ ]              定界方括号
///   \pi                → pi               圆周率常量
///   \sin \cos \tan ... → sin cos tan ...  三角/反三角函数
///   { }                → ( )              花括号视为圆括号（如 x^{2} → x^(2)）
///
/// === 隐式乘法 ===
/// 支持类似 LaTeX 的隐式乘法，在两个相邻"值"之间自动插入 *：
///   2x       → 2*x       数字后跟变量
///   2(x+1)   → 2*(x+1)   数字后跟左括号
///   xy       → x*y       变量后跟变量（tokenizer 拆分多字母序列）
///   (x)(y)   → (x)*(y)   右括号后跟左括号
///   2 sin(x) → 2*sin(x)  数字后跟函数
///   x sin(x) → x*sin(x)  变量后跟函数
///
/// === 变量拆分规则 ===
/// 多字母序列若不是已知函数名或常量，则拆分为单字符变量：
///   xy  → x, y（插入隐式乘法后为 x*y）
///   2x  → 2, x（插入隐式乘法后为 2*x）
///   sin → sin（已知函数，不拆分）
///   pi  → pi（已知常量，不拆分）
/// </summary>
public static class FunctionEvaluator
{
    /// <summary>已知函数名（不区分大小写）。遇到这些字母序列识别为函数，不拆分。</summary>
    private static readonly HashSet<string> KnownFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "sin", "cos", "tan", "asin", "acos", "atan",
        "sqrt", "abs", "ln", "log", "exp", "floor", "ceil",
    };

    /// <summary>单变量求值（显函数 y=f(x)）</summary>
    public static double Evaluate(string expr, double x)
    {
        return Evaluate(expr, x, 0);
    }

    /// <summary>双变量求值（平面几何的隐函数 F(x,y)=0 的左式减右式）</summary>
    public static double Evaluate(string expr, double x, double y)
    {
        return Evaluate(expr, x, y, 0);
    }

    /// <summary>
    /// 三变量求值（立体几何的隐函数曲面 F(x,y,z)=0）。
    ///
    /// <para>新增这个重载、而不是在 3D 侧另写一个求值器：表达式语法、LaTeX 规范化、
    /// 隐式乘法与递归深度护栏都只有一份实现，2D 与 3D 的表达式行为才不会分叉。
    /// 双变量调用照旧（<c>z</c> 恒为 0），因此既有 2D 行为完全不变。</para>
    /// </summary>
    public static double Evaluate(string expr, double x, double y, double z)
    {
        expr = NormalizeLatex(expr.Trim());
        var tokens = Tokenize(expr);
        tokens = InsertImplicitMultiply(tokens);
        int pos = 0;
        return ParseExpr(tokens, ref pos, x, y, z);
    }

    // ===== LaTeX 规范化 =====

    /// <summary>
    /// 将 LaTeX 数学记法转换为解析器可识别的形式。
    /// 使用平衡括号匹配处理 \frac 和 \sqrt，避免朴素字符串替换导致的错误。
    /// </summary>
    private static string NormalizeLatex(string expr)
    {
        var sb = new StringBuilder(expr.Length + 16);
        int i = 0;
        while (i < expr.Length)
        {
            // \frac{a}{b} → (a)/(b)
            if (MatchAt(expr, "\\frac", i))
            {
                int j = i + 5;
                var num = ExtractBraced(expr, j);
                if (num != null)
                {
                    var den = ExtractBraced(expr, num.Value.End);
                    if (den != null)
                    {
                        sb.Append('(').Append(num.Value.Content).Append(")/(").Append(den.Value.Content).Append(')');
                        i = den.Value.End;
                        continue;
                    }
                }
                sb.Append("\\frac");
                i += 5;
                continue;
            }

            // \sqrt{a} → sqrt(a)；\sqrt[n]{a} → (a)^(1/(n))
            if (MatchAt(expr, "\\sqrt", i))
            {
                int j = i + 5;
                // 可选的 [n] 次根
                string? nthRoot = null;
                if (j < expr.Length && expr[j] == '[')
                {
                    int closeBracket = expr.IndexOf(']', j);
                    if (closeBracket > j)
                    {
                        nthRoot = expr.Substring(j + 1, closeBracket - j - 1);
                        j = closeBracket + 1;
                    }
                }
                var radicand = ExtractBraced(expr, j);
                if (radicand != null)
                {
                    if (nthRoot != null)
                        sb.Append('(').Append(radicand.Value.Content).Append(")^(1/(").Append(nthRoot).Append("))");
                    else
                        sb.Append("sqrt(").Append(radicand.Value.Content).Append(')');
                    i = radicand.Value.End;
                    continue;
                }
                sb.Append("\\sqrt");
                i += 5;
                continue;
            }

            // \cdot \times → *
            if (MatchAt(expr, "\\cdot", i)) { sb.Append('*'); i += 5; continue; }
            if (MatchAt(expr, "\\times", i)) { sb.Append('*'); i += 6; continue; }
            // \div → /
            if (MatchAt(expr, "\\div", i)) { sb.Append('/'); i += 4; continue; }
            // \pi → pi（保留为标识符，tokenizer 会识别为常量）
            if (MatchAt(expr, "\\pi", i)) { sb.Append("pi"); i += 3; continue; }
            // \left( \right) \left[ \right]
            if (MatchAt(expr, "\\left(", i)) { sb.Append('('); i += 6; continue; }
            if (MatchAt(expr, "\\right)", i)) { sb.Append(')'); i += 7; continue; }
            if (MatchAt(expr, "\\left[", i)) { sb.Append('['); i += 6; continue; }
            if (MatchAt(expr, "\\right]", i)) { sb.Append(']'); i += 7; continue; }
            // \sin \cos \tan \asin \acos \atan \sqrt \abs \ln \log \exp \floor \ceil
            // 去掉反斜杠，保留函数名
            if (i < expr.Length && expr[i] == '\\')
            {
                // 读取 \word
                int wordStart = i + 1;
                int wordEnd = wordStart;
                while (wordEnd < expr.Length && char.IsLetter(expr[wordEnd])) wordEnd++;
                if (wordEnd > wordStart)
                {
                    string word = expr.Substring(wordStart, wordEnd - wordStart);
                    sb.Append(word);
                    i = wordEnd;
                    continue;
                }
                // 单独的反斜杠，跳过
                i++;
                continue;
            }

            // 花括号 → 圆括号（如 x^{2} → x^(2)）
            if (expr[i] == '{') { sb.Append('('); i++; continue; }
            if (expr[i] == '}') { sb.Append(')'); i++; continue; }

            sb.Append(expr[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>检查字符串 s 在位置 pos 是否以 prefix 开头。</summary>
    private static bool MatchAt(string s, string prefix, int pos)
    {
        if (pos + prefix.Length > s.Length) return false;
        for (int k = 0; k < prefix.Length; k++)
        {
            if (s[pos + k] != prefix[k]) return false;
        }
        return true;
    }

    /// <summary>
    /// 从指定位置提取平衡的 {...} 内容。
    /// 返回花括号内部内容和闭合花括号之后的位置；若不匹配返回 null。
    /// </summary>
    private static (string Content, int End)? ExtractBraced(string s, int bracePos)
    {
        if (bracePos >= s.Length || s[bracePos] != '{') return null;
        int depth = 0;
        for (int i = bracePos; i < s.Length; i++)
        {
            if (s[i] == '{') depth++;
            else if (s[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return (s.Substring(bracePos + 1, i - bracePos - 1), i + 1);
            }
        }
        return null;
    }

    // ===== 分词器 =====

    private enum TokenType { Number, Variable, Func, Op, LParen, RParen, Comma }
    private record Token(TokenType Type, string Value);

    /// <summary>
    /// 将表达式分词。
    /// 关键行为：多字母序列若为已知函数名或常量(pi/e)则整体识别；
    /// 否则拆分为单字符变量（使 xy → x,y 便于后续插入隐式乘法）。
    /// </summary>
    private static List<Token> Tokenize(string expr)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < expr.Length)
        {
            char c = expr[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsDigit(c) || c == '.')
            {
                int start = i;
                while (i < expr.Length && (char.IsDigit(expr[i]) || expr[i] == '.')) i++;

                // 支持科学计数法（2e3 / 1.5E-4）。
                // 否则 "2e3" 会被拆成 2 * e * 3（e 被当作自然常数），结果与用户预期完全不符。
                if (i < expr.Length && (expr[i] == 'e' || expr[i] == 'E'))
                {
                    int save = i;
                    i++;
                    if (i < expr.Length && (expr[i] == '+' || expr[i] == '-')) i++;
                    int digitStart = i;
                    while (i < expr.Length && char.IsDigit(expr[i])) i++;
                    if (i == digitStart) i = save; // 不构成科学计数法，回退
                }

                tokens.Add(new Token(TokenType.Number, expr.Substring(start, i - start)));
            }
            else if (char.IsLetter(c))
            {
                int start = i;
                while (i < expr.Length && char.IsLetter(expr[i])) i++;
                string word = expr.Substring(start, i - start);

                if (KnownFunctions.Contains(word))
                {
                    tokens.Add(new Token(TokenType.Func, word.ToLowerInvariant()));
                }
                else if (word.Equals("pi", StringComparison.OrdinalIgnoreCase))
                {
                    tokens.Add(new Token(TokenType.Number, Math.PI.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
                else if (word.Equals("e", StringComparison.OrdinalIgnoreCase))
                {
                    tokens.Add(new Token(TokenType.Number, Math.E.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
                else if (word.Length == 1 && (word[0] == 'x' || word[0] == 'X'))
                {
                    tokens.Add(new Token(TokenType.Variable, "x"));
                }
                else if (word.Length == 1 && (word[0] == 'y' || word[0] == 'Y'))
                {
                    tokens.Add(new Token(TokenType.Variable, "y"));
                }
                else
                {
                    // 未知多字母序列：拆分为单字符变量（仅 x/y 有效，其余视为 0）
                    foreach (char ch in word)
                    {
                        if (ch == 'x' || ch == 'X')
                            tokens.Add(new Token(TokenType.Variable, "x"));
                        else if (ch == 'y' || ch == 'Y')
                            tokens.Add(new Token(TokenType.Variable, "y"));
                        else
                            tokens.Add(new Token(TokenType.Variable, ch.ToString())); // 未知变量，求值时返回 0
                    }
                }
            }
            else if (c == '(' || c == '[') { tokens.Add(new Token(TokenType.LParen, "(")); i++; }
            else if (c == ')' || c == ']') { tokens.Add(new Token(TokenType.RParen, ")")); i++; }
            else if (c == ',') { tokens.Add(new Token(TokenType.Comma, ",")); i++; }
            else if (c == '*' && i + 1 < expr.Length && expr[i + 1] == '*') { tokens.Add(new Token(TokenType.Op, "**")); i += 2; }
            else if ("+-*/^".Contains(c)) { tokens.Add(new Token(TokenType.Op, c.ToString())); i++; }
            else i++; // 跳过未知字符
        }
        return tokens;
    }

    /// <summary>
    /// 在相邻的"值"之间插入隐式乘法 *。
    /// 规则：当前 token 是 Number/Variable/RParen 且下一个 token 是 Number/Variable/LParen/Func 时插入 *。
    /// 使得 2x → 2*x、xy → x*y、2(x+1) → 2*(x+1)、(x)(y) → (x)*(y)、2 sin(x) → 2*sin(x)。
    /// </summary>
    private static List<Token> InsertImplicitMultiply(List<Token> tokens)
    {
        var result = new List<Token>(tokens.Count + 4);
        for (int i = 0; i < tokens.Count; i++)
        {
            result.Add(tokens[i]);
            if (i + 1 < tokens.Count)
            {
                var cur = tokens[i];
                var next = tokens[i + 1];
                bool curEndsValue = cur.Type == TokenType.Number
                                  || cur.Type == TokenType.Variable
                                  || cur.Type == TokenType.RParen;
                bool nextStartsValue = next.Type == TokenType.Number
                                      || next.Type == TokenType.Variable
                                      || next.Type == TokenType.LParen
                                      || next.Type == TokenType.Func;
                if (curEndsValue && nextStartsValue)
                {
                    result.Add(new Token(TokenType.Op, "*"));
                }
            }
        }
        return result;
    }

    // ===== 递归下降解析器 =====

    /// <summary>
    /// 递归深度上限。递归下降解析器遇到超深嵌套（如 x^x^x^… 上千次、或上千层括号）
    /// 会触发 StackOverflowException —— 该异常在 .NET 中无法捕获，进程会直接崩溃且无日志，
    /// 因此必须在递归入口显式设限。
    /// </summary>
    private const int MaxParseDepth = 64;

    /// <summary>当前解析递归深度（按线程隔离，避免多线程渲染时互相干扰）。</summary>
    [ThreadStatic]
    private static int _parseDepth;

    /// <summary>
    /// 递归深度守卫：进入递归方法时自增，退出（含异常展开）时自减；
    /// 超过上限立刻抛出可捕获的异常。
    /// </summary>
    private readonly struct ParseDepthGuard : IDisposable
    {
        public ParseDepthGuard()
        {
            if (_parseDepth >= MaxParseDepth)
                throw new InvalidOperationException(
                    $"表达式嵌套层级过深（超过 {MaxParseDepth} 层），已中止计算");
            _parseDepth++;
        }

        public void Dispose() => _parseDepth--;
    }

    private static double ParseExpr(List<Token> tokens, ref int pos, double x, double y, double z)
    {
        using var guard = new ParseDepthGuard();
        double left = ParseTerm(tokens, ref pos, x, y, z);
        while (pos < tokens.Count && tokens[pos].Type == TokenType.Op && (tokens[pos].Value == "+" || tokens[pos].Value == "-"))
        {
            string op = tokens[pos++].Value;
            double right = ParseTerm(tokens, ref pos, x, y, z);
            left = op == "+" ? left + right : left - right;
        }
        return left;
    }

    private static double ParseTerm(List<Token> tokens, ref int pos, double x, double y, double z)
    {
        using var guard = new ParseDepthGuard();
        double left = ParsePower(tokens, ref pos, x, y, z);
        while (pos < tokens.Count && tokens[pos].Type == TokenType.Op && (tokens[pos].Value == "*" || tokens[pos].Value == "/"))
        {
            string op = tokens[pos++].Value;
            double right = ParsePower(tokens, ref pos, x, y, z);
            left = op == "*" ? left * right : left / right;
        }
        return left;
    }

    private static double ParsePower(List<Token> tokens, ref int pos, double x, double y, double z)
    {
        using var guard = new ParseDepthGuard();
        double left = ParseFactor(tokens, ref pos, x, y, z);
        while (pos < tokens.Count && tokens[pos].Type == TokenType.Op && (tokens[pos].Value == "^" || tokens[pos].Value == "**"))
        {
            pos++;
            double right = ParsePower(tokens, ref pos, x, y, z);
            left = Math.Pow(left, right);
        }
        return left;
    }

    private static double ParseFactor(List<Token> tokens, ref int pos, double x, double y, double z)
    {
        using var guard = new ParseDepthGuard();
        if (pos >= tokens.Count) return 0;
        var tok = tokens[pos];
        if (tok.Type == TokenType.Op && tok.Value == "-")
        {
            pos++;
            return -ParseFactor(tokens, ref pos, x, y, z);
        }
        if (tok.Type == TokenType.Op && tok.Value == "+")
        {
            pos++;
            return ParseFactor(tokens, ref pos, x, y, z);
        }
        if (tok.Type == TokenType.Number)
        {
            pos++;
            return double.Parse(tok.Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        if (tok.Type == TokenType.Variable)
        {
            pos++;
            if (tok.Value == "z") return z;   // 隐函数曲面 F(x,y,z)=0 用
            if (tok.Value == "y") return y;
            if (tok.Value == "x") return x;
            return 0; // 未知变量返回 0
        }
        if (tok.Type == TokenType.Func)
        {
            pos++;
            if (pos < tokens.Count && tokens[pos].Type == TokenType.LParen)
            {
                pos++; // skip (
                double arg = ParseExpr(tokens, ref pos, x, y, z);
                if (pos < tokens.Count && tokens[pos].Type == TokenType.Comma)
                {
                    // 多参数函数（如 log(base, x)）
                    pos++;
                    double arg2 = ParseExpr(tokens, ref pos, x, y, z);
                    if (pos < tokens.Count && tokens[pos].Type == TokenType.RParen) pos++;
                    return ApplyFunc2(tok.Value, arg, arg2);
                }
                if (pos < tokens.Count && tokens[pos].Type == TokenType.RParen) pos++;
                return ApplyFunc(tok.Value, arg);
            }
            return 0;
        }
        if (tok.Type == TokenType.LParen)
        {
            pos++;
            double val = ParseExpr(tokens, ref pos, x, y, z);
            if (pos < tokens.Count && tokens[pos].Type == TokenType.RParen) pos++;
            return val;
        }
        pos++;
        return 0;
    }

    private static double ApplyFunc(string name, double arg) => name switch
    {
        "sin" => Math.Sin(arg),
        "cos" => Math.Cos(arg),
        "tan" => Math.Tan(arg),
        "asin" => Math.Asin(arg),
        "acos" => Math.Acos(arg),
        "atan" => Math.Atan(arg),
        "sqrt" => Math.Sqrt(arg),
        "abs" => Math.Abs(arg),
        "ln" => Math.Log(arg),
        "log" => Math.Log10(arg),
        "exp" => Math.Exp(arg),
        "floor" => Math.Floor(arg),
        "ceil" => Math.Ceiling(arg),
        _ => 0,
    };

    private static double ApplyFunc2(string name, double a, double b) => name switch
    {
        "log" => Math.Log(b, a), // log(base, x)
        _ => 0,
    };
}
