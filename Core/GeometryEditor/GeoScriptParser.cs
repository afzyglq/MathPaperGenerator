using System.Globalization;
using System.Text.RegularExpressions;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor;

/// <summary>
/// 高效几何脚本解析器
///
/// 脚本格式设计原则：紧凑、一行一指令、参数明确
///
/// 语法规范：
///   - 每行一条指令，以分号结尾
///   - 注释以 // 开头
///   - 点名/变量名：字母开头，如 A B C O1 P5
///   - 坐标：数学坐标 (x,y)，y轴向上为正
///   - 引用已定义的点用名称，定义新点用 P 指令
///
/// 指令集：
///   P A(1,2)                    定义点A，坐标(1,2)
///   P A(1,2)[tr]                定义点A，标签位置TopRight(tr/tl/br/bl/r/l)
///   S A-B                       线段AB
///   L A-B                       直线AB（延伸到坐标范围边界）
///   C O(0,0,3)                  圆：圆心O(0,0)，半径3
///   C O-A                       圆：圆心O，过点A
///   el O(0,0,3,2)               椭圆：圆心(0,0)，X半轴3，Y半轴2
///   el O-A-B                    椭圆：圆心O，A定X半轴，B定Y半轴
///   A A-B-C                     角弧∠ABC（顶点B）
///   V A-B-C                     垂直符号（顶点B，BA和BC垂直）
///   vec A-B                     向量AB（带箭头）
///   vec A-B "ab"                向量AB+标签
///   ray A-B                     射线AB（从A出发经B延伸，末端箭头）
///   eq A-B                      相等标记（单道）
///   eq A-B 2                    相等标记（双道，1~3）
///   parmark A-B                 平行符号（单箭头）
///   parmark A-B 2               平行符号（双箭头，1~2）
///   poly A-B-C-D                多边形（依次连接）
///   grid on/off                 坐标系开关
///   range x[-10,10] y[-7,7]    坐标范围
///   tick 1                      刻度间隔
///   label on/off                刻度标签开关
///   f y=x^2                     函数图象(显函数,全范围)
///   f y=x^2 [-3,3]              函数图象+区间
///   f y=sin(x) dashed           虚线函数
///   f x^2+y^2=1                 隐函数(圆)
///   f x^2/9+y^2/4=1             隐函数(椭圆)
///   f x*y=1 dotted              隐函数+点线
///
/// 示例：
///   grid on
///   range x[-5,5] y[-5,5]
///   P A(0,0); P B(3,0); P C(0,4)
///   S A-B; S B-C; S C-A
///   A C-A-B                     // 标注角CAB
///   C A-B                       // 以A为圆心过B的圆
/// </summary>
public class GeoScriptParser
{
    private readonly Dictionary<string, GeoPoint> _points = new();
    private readonly List<GeoObject> _objects = new();
    private readonly List<FunctionDef> _functions = new();
    private readonly CoordinateSystem _coord = new();

    /// <summary>
    /// 解析错误列表
    /// </summary>
    public List<string> Errors { get; } = new();

    /// <summary>
    /// 解析脚本，返回几何对象列表、坐标系、函数列表
    /// </summary>
    public (List<GeoObject> objects, CoordinateSystem coord, List<FunctionDef> functions, List<string> errors) Parse(string script)
    {
        _points.Clear();
        _objects.Clear();
        _functions.Clear();
        Errors.Clear();

        int lineNum = 0;
        foreach (var rawLine in script.Split('\n'))
        {
            lineNum++;
            var line = rawLine.Trim().TrimEnd('\r');
            if (string.IsNullOrEmpty(line)) continue;

            // 去除行内注释
            int commentIdx = line.IndexOf("//");
            if (commentIdx >= 0)
                line = line[..commentIdx].Trim();

            if (string.IsNullOrEmpty(line)) continue;

            // 一行可能有多条指令（用分号分隔）
            var statements = line.Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var stmt in statements)
            {
                var s = stmt.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                try
                {
                    ParseStatement(s);
                }
                catch (Exception ex)
                {
                    Errors.Add($"第{lineNum}行: {ex.Message}");
                }
            }
        }

        return (_objects, _coord, _functions, Errors);
    }

    private void ParseStatement(string s)
    {
        // 提取指令关键字（第一个词）
        string cmd = s.Split(new[] { ' ', '(', '-' }, 2)[0].Trim().ToLower();

        switch (cmd)
        {
            case "p":
            case "point":
                ParsePoint(s);
                break;
            case "s":
            case "seg":
            case "segment":
                ParseSegment(s);
                break;
            case "l":
            case "line":
                ParseLine(s);
                break;
            case "c":
            case "circle":
                ParseCircle(s);
                break;
            case "el":
            case "ellipse":
                ParseEllipse(s);
                break;
            case "a":
            case "angle":
                ParseAngle(s);
                break;
            case "v":
            case "perp":
                ParsePerpMark(s);
                break;
            case "vec":
            case "vector":
                ParseVector(s);
                break;
            case "ray":
                ParseRay(s);
                break;
            case "eq":
            case "eqmark":
            case "equal":
                ParseEqualMark(s);
                break;
            case "parmark":
            case "par":
                ParseParallelMark(s);
                break;
            case "poly":
            case "polygon":
                ParsePolygon(s);
                break;
            case "grid":
                _coord.Enabled = s.Contains("on") || s.Contains("true");
                break;
            case "range":
                ParseRange(s);
                break;
            case "tick":
                ParseTick(s);
                break;
            case "label":
                _coord.ShowTickLabels = s.Contains("on") || s.Contains("true");
                break;
            case "allticks":
                _coord.ShowAllTicks = s.Contains("on") || s.Contains("true");
                break;
            case "f":
            case "func":
            case "function":
                ParseFunction(s);
                break;
            default:
                // 可能是省略了P的点定义，如 A(1,2)
                if (Regex.IsMatch(s, @"^[A-Za-z]\w*\s*\("))
                {
                    ParsePoint(s);
                }
                else
                {
                    throw new Exception($"未知指令: {cmd}");
                }
                break;
        }
    }

    /// <summary>
    /// 解析点：P A(1,2) 或 A(1,2)[tr]
    /// 若同名点已定义，更新其位置/标签，不重复添加到对象列表（避免重复渲染）。
    /// </summary>
    private void ParsePoint(string s)
    {
        // 去掉指令前缀 P/point（ParseStatement传入的s可能含前缀）
        var body = Regex.Replace(s, @"^(?:P|point)\s+", "", RegexOptions.IgnoreCase);

        // 匹配: 名称(坐标)[标签位置]
        var m = Regex.Match(body, @"^([A-Za-z]\w*)\s*\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\)\s*(?:\[(\w+)\])?");
        if (!m.Success)
            throw new Exception($"点格式错误: {s}");

        string name = m.Groups[1].Value;
        double x = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        double y = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var labelPos = LabelPosition.TopRight;
        if (m.Groups[4].Success)
            labelPos = ParseLabelPos(m.Groups[4].Value);

        // 同名点已定义：原地更新位置和标签，不重复加入对象列表
        if (_points.TryGetValue(name, out var existing))
        {
            existing.Position = new Point(x, y);
            existing.Label = name;
            existing.LabelPos = labelPos;
            return;
        }

        var pt = new GeoPoint(new Point(x, y), name)
        {
            LabelPos = labelPos
        };
        _points[name] = pt;
        _objects.Add(pt);
    }

    private LabelPosition ParseLabelPos(string s)
    {
        return s.ToLower() switch
        {
            "tr" or "topright" => LabelPosition.TopRight,
            "tl" or "topleft" => LabelPosition.TopLeft,
            "br" or "bottomright" => LabelPosition.BottomRight,
            "bl" or "bottomleft" => LabelPosition.BottomLeft,
            "r" or "right" => LabelPosition.Right,
            "l" or "left" => LabelPosition.Left,
            _ => LabelPosition.TopRight
        };
    }

    /// <summary>
    /// 解析线段：S A-B [dashed|dotted|solid]
    /// </summary>
    private void ParseSegment(string s)
    {
        var style = ExtractLineStyle(ref s);
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"线段需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);
        _objects.Add(new GeoSegment(p1, p2) { Style = style });
    }

    /// <summary>
    /// 解析直线：L A-B [dashed|dotted|solid]（延伸到坐标范围）
    /// </summary>
    private void ParseLine(string s)
    {
        var style = ExtractLineStyle(ref s);
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"直线需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);

        // 计算延伸到坐标范围的端点
        var (extStart, extEnd) = ExtendLine(p1.Position, p2.Position);
        var extP1 = new GeoPoint(extStart, "", false);
        var extP2 = new GeoPoint(extEnd, "", false);
        var seg = new GeoSegment(extP1, extP2) { Style = style };
        _objects.Add(seg);
    }

    /// <summary>
    /// 从指令末尾提取线型关键字(solid/dashed/dotted)，并从原字符串中移除
    /// </summary>
    private LineStyle ExtractLineStyle(ref string s)
    {
        var m = Regex.Match(s, @"\b(solid|dashed|dotted|dash|dot)\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return LineStyle.Solid;
        string st = m.Groups[1].Value.ToLower();
        s = s[..m.Index].Trim();
        return st switch
        {
            "solid" => LineStyle.Solid,
            "dashed" or "dash" => LineStyle.Dashed,
            "dotted" or "dot" => LineStyle.Dotted,
            _ => LineStyle.Solid
        };
    }

    private (Point start, Point end) ExtendLine(Point p1, Point p2)
    {
        var dir = p2 - p1;
        if (dir.Length < 0.001) return (p1, p2);

        double xMin = _coord.XMin, xMax = _coord.XMax;
        double yMin = _coord.YMin, yMax = _coord.YMax;

        double t1 = 0, t2 = 1;
        // 与x=xMin和x=xMax求交
        if (Math.Abs(dir.X) > 1e-9)
        {
            double tx1 = (xMin - p1.X) / dir.X;
            double tx2 = (xMax - p1.X) / dir.X;
            t1 = Math.Min(t1, Math.Min(tx1, tx2));
            t2 = Math.Max(t2, Math.Max(tx1, tx2));
        }
        // 与y=yMin和y=yMax求交
        if (Math.Abs(dir.Y) > 1e-9)
        {
            double ty1 = (yMin - p1.Y) / dir.Y;
            double ty2 = (yMax - p1.Y) / dir.Y;
            t1 = Math.Min(t1, Math.Min(ty1, ty2));
            t2 = Math.Max(t2, Math.Max(ty1, ty2));
        }

        return (p1 + t1 * dir, p1 + t2 * dir);
    }

    /// <summary>
    /// 解析圆：C O(0,0,3) 或 C O-A
    /// </summary>
    private void ParseCircle(string s)
    {
        var style = ExtractLineStyle(ref s);
        // 格式1: C 名称(x,y,r)
        var m = Regex.Match(s, @"^C\s+(\w+)\s*\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\)");
        if (m.Success)
        {
            string name = m.Groups[1].Value;
            double cx = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            double cy = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            double r = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);

            // 若已定义同名点则复用，否则创建新圆心点并注册（确保标签渲染）
            GeoPoint center;
            if (_points.TryGetValue(name, out var existing))
            {
                center = existing;
                center.IsCircleCenter = true;
            }
            else
            {
                center = new GeoPoint(new Point(cx, cy), name, true);
                _points[name] = center;
                _objects.Add(center);
            }
            var radiusPt = new GeoPoint(new Point(cx + r, cy), "", false);
            _objects.Add(new GeoCircle(center, radiusPt) { Style = style });
            return;
        }

        // 格式2: C 圆心-圆上的点
        var names = ExtractPointNames(s);
        if (names.Count >= 2)
        {
            var center = GetPoint(names[0]);
            var radiusPt = GetPoint(names[1]);
            center.IsCircleCenter = true;
            _objects.Add(new GeoCircle(center, radiusPt) { Style = style });
            return;
        }

        throw new Exception($"圆格式错误: {s}");
    }

    /// <summary>
    /// 解析椭圆：
    ///   el O(x,y,a,b)   圆心(x,y)，X方向半轴a，Y方向半轴b
    ///   el O-A-B        圆心O，A确定X方向半轴，B确定Y方向半轴
    /// </summary>
    private void ParseEllipse(string s)
    {
        var style = ExtractLineStyle(ref s);
        // 格式1: el 名称(x,y,a,b)
        var m = Regex.Match(s, @"^el\s+(\w+)\s*\(\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            string name = m.Groups[1].Value;
            double cx = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            double cy = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            double rx = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            double ry = double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);

            GeoPoint center;
            if (_points.TryGetValue(name, out var existing))
            {
                center = existing;
                center.IsCircleCenter = true;
            }
            else
            {
                center = new GeoPoint(new Point(cx, cy), name, true);
                _points[name] = center;
                _objects.Add(center);
            }
            // X方向半轴点：圆心右侧距离 rx
            var rxPoint = new GeoPoint(new Point(cx + rx, cy), "", false);
            // Y方向半轴点：圆心上方距离 ry
            var ryPoint = new GeoPoint(new Point(cx, cy + ry), "", false);
            _objects.Add(new GeoEllipse(center, rxPoint, ryPoint) { Style = style });
            return;
        }

        // 格式2: el 圆心-X半轴点-Y半轴点
        var names = ExtractPointNames(s);
        if (names.Count >= 3)
        {
            var center = GetPoint(names[0]);
            var rxPoint = GetPoint(names[1]);
            var ryPoint = GetPoint(names[2]);
            center.IsCircleCenter = true;
            _objects.Add(new GeoEllipse(center, rxPoint, ryPoint) { Style = style });
            return;
        }

        throw new Exception($"椭圆格式错误: {s}");
    }

    /// <summary>
    /// 解析角弧：A A-B-C（顶点B）
    /// </summary>
    private void ParseAngle(string s)
    {
        var names = ExtractPointNames(s);
        if (names.Count < 3) throw new Exception($"角需要3个点: {s}");
        var p1 = GetPoint(names[0]);
        var vertex = GetPoint(names[1]);
        var p2 = GetPoint(names[2]);

        // 检查是否有标注文本
        string text = "";
        var textMatch = Regex.Match(s, @"""([^""]*)""");
        if (textMatch.Success) text = textMatch.Groups[1].Value;

        _objects.Add(new GeoAngle(vertex, p1, p2, text, false));
    }

    /// <summary>
    /// 解析垂直符号：V A-B-C（顶点B）
    /// </summary>
    private void ParsePerpMark(string s)
    {
        var names = ExtractPointNames(s);
        if (names.Count < 3) throw new Exception($"垂直符号需要3个点: {s}");
        var p1 = GetPoint(names[0]);
        var vertex = GetPoint(names[1]);
        var p2 = GetPoint(names[2]);
        _objects.Add(new GeoPerpMark(vertex, p1, p2));
    }

    /// <summary>
    /// 解析向量：vec A-B [线型] ["标签"]
    /// </summary>
    private void ParseVector(string s)
    {
        // 提取标签 "..."
        string label = "";
        var labelMatch = Regex.Match(s, @"""([^""]*)""");
        if (labelMatch.Success) label = labelMatch.Groups[1].Value;

        var style = ExtractLineStyle(ref s);
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"向量需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);
        _objects.Add(new GeoVector(p1, p2) { Style = style, Label = label });
    }

    /// <summary>
    /// 解析射线：ray A-B [线型]
    /// </summary>
    private void ParseRay(string s)
    {
        var style = ExtractLineStyle(ref s);
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"射线需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);
        _objects.Add(new GeoRay(p1, p2) { Style = style });
    }

    /// <summary>
    /// 解析相等标记：eq A-B [n]  (n=1~3, 默认1)
    /// </summary>
    private void ParseEqualMark(string s)
    {
        int count = 1;
        // 提取末尾数字
        var countMatch = Regex.Match(s, @"\b([1-3])\s*$");
        if (countMatch.Success)
        {
            count = int.Parse(countMatch.Groups[1].Value);
            s = s[..countMatch.Index].Trim();
        }
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"相等标记需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);
        _objects.Add(new GeoEqualMark(p1, p2, count));
    }

    /// <summary>
    /// 解析平行符号：parmark A-B [n]  (n=1~2, 默认1)
    /// </summary>
    private void ParseParallelMark(string s)
    {
        int count = 1;
        var countMatch = Regex.Match(s, @"\b([1-2])\s*$");
        if (countMatch.Success)
        {
            count = int.Parse(countMatch.Groups[1].Value);
            s = s[..countMatch.Index].Trim();
        }
        var names = ExtractPointNames(s);
        if (names.Count < 2) throw new Exception($"平行符号需要2个点: {s}");
        var p1 = GetPoint(names[0]);
        var p2 = GetPoint(names[1]);
        _objects.Add(new GeoParallelMark(p1, p2, count));
    }

    /// <summary>
    /// 解析多边形：poly A-B-C-D
    /// </summary>
    private void ParsePolygon(string s)
    {
        var names = ExtractPointNames(s);
        if (names.Count < 3) throw new Exception($"多边形至少需要3个点: {s}");

        for (int i = 0; i < names.Count; i++)
        {
            var p1 = GetPoint(names[i]);
            var p2 = GetPoint(names[(i + 1) % names.Count]);
            _objects.Add(new GeoSegment(p1, p2));
        }
    }

    /// <summary>
    /// 解析范围：range x[-10,10] y[-7,7]
    /// </summary>
    private void ParseRange(string s)
    {
        var xMatch = Regex.Match(s, @"x\s*\[\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\]");
        if (xMatch.Success)
        {
            _coord.XMin = double.Parse(xMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            _coord.XMax = double.Parse(xMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        var yMatch = Regex.Match(s, @"y\s*\[\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\]");
        if (yMatch.Success)
        {
            _coord.YMin = double.Parse(yMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            _coord.YMax = double.Parse(yMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        }
    }

    private void ParseTick(string s)
    {
        var m = Regex.Match(s, @"(-?[\d.]+)");
        if (!m.Success) return;

        double value = double.Parse(m.Value, CultureInfo.InvariantCulture);
        // 间隔必须为正：0 会让绘制循环永不结束（界面卡死），负值无意义
        if (!double.IsFinite(value) || value <= 0)
            throw new Exception($"刻度间隔必须为正数: {s}");

        _coord.TickInterval = value;
    }

    /// <summary>
    /// 解析函数图象：
    ///   f y=x^2                   显函数(全范围)
    ///   f y=x^2 [-3,3]            显函数+区间
    ///   f y=sin(x) dashed         显函数+虚线
    ///   f x^2+y^2=1               隐函数(圆)
    ///   f x^2/9+y^2/4=1           隐函数(椭圆)
    ///   f x*y=1 [-5,5]            隐函数+区间
    ///   f sin(x*y)=0.5 dotted     隐函数+点线
    /// 显函数：以 y= 开头，直接采样绘制
    /// 隐函数：不含 y= 前缀的等式，用 Marching Squares 算法绘制 F(x,y)=0 的等值线
    /// 表达式语法：x,y 为变量，支持 + - * / ^，sin/cos/tan/sqrt/abs/log，pi/e
    /// </summary>
    private void ParseFunction(string s)
    {
        // 去掉指令前缀 f/func/function
        var m = Regex.Match(s, @"^(?:f|func|function)\s+(.+)$", RegexOptions.IgnoreCase);
        if (!m.Success)
            throw new Exception($"函数格式错误(需以 f 开头): {s}");

        string rest = m.Groups[1].Value.Trim();

        // 提取末尾线型 solid/dashed/dotted
        LineStyle style = LineStyle.Solid;
        var styleMatch = Regex.Match(rest, @"\b(solid|dashed|dotted|dash|dot)\s*$", RegexOptions.IgnoreCase);
        if (styleMatch.Success)
        {
            string st = styleMatch.Groups[1].Value.ToLower();
            style = st switch
            {
                "solid" => LineStyle.Solid,
                "dashed" or "dash" => LineStyle.Dashed,
                "dotted" or "dot" => LineStyle.Dotted,
                _ => LineStyle.Solid
            };
            rest = rest[..styleMatch.Index].Trim();
        }

        // 提取末尾区间 [m,M]（仅对显函数有效，隐函数忽略）
        double xMin = double.NegativeInfinity;
        double xMax = double.PositiveInfinity;
        var rangeMatch = Regex.Match(rest, @"\[\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*\]\s*$");
        if (rangeMatch.Success)
        {
            xMin = double.Parse(rangeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            xMax = double.Parse(rangeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            rest = rest[..rangeMatch.Index].Trim();
        }

        // 剩余即为完整等式（如 y=x^2 或 x^2+y^2=1）
        string equation = rest.Trim();
        if (string.IsNullOrEmpty(equation))
            throw new Exception($"函数等式为空: {s}");

        // 验证等式包含 = 号
        if (!equation.Contains('='))
            throw new Exception($"函数等式必须包含 '=' (如 y=x^2 或 x^2+y^2=1): {s}");

        _functions.Add(new FunctionDef
        {
            Equation = equation,
            XMin = xMin,
            XMax = xMax,
            Style = style,
            Visible = true,
        });
    }

    /// <summary>
    /// 从指令中提取点名称，如 "S A-B-C" -> [A, B, C]
    /// </summary>
    private List<string> ExtractPointNames(string s)
    {
        var names = new List<string>();
        // 匹配 A-B-C 格式
        var m = Regex.Match(s, @"([A-Za-z]\w*)\s*-\s*([A-Za-z]\w*(?:\s*-\s*[A-Za-z]\w*)*)");
        if (m.Success)
        {
            names.Add(m.Groups[1].Value);
            var rest = m.Groups[2].Value;
            foreach (var part in rest.Split('-'))
            {
                var n = part.Trim();
                if (!string.IsNullOrEmpty(n)) names.Add(n);
            }
        }
        return names;
    }

    private GeoPoint GetPoint(string name)
    {
        if (_points.TryGetValue(name, out var p))
            return p;
        throw new Exception($"未定义的点: {name}");
    }
}
