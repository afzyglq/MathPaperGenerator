using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Point3D = MathPaperGenerator.Core.Point3D;
using Vector3D = MathPaperGenerator.Core.Vector3D;
using Matrix3D = MathPaperGenerator.Core.Matrix3D;
using Point4D = MathPaperGenerator.Core.Point4D;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>3D 函数定义的种类。</summary>
public enum FuncKind3D
{
    /// <summary>显函数曲面 z = f(x,y)。</summary>
    Surface,

    /// <summary>参数曲线 (x(t), y(t), z(t))。</summary>
    ParametricCurve,

    /// <summary>参数曲面 (x(u,v), y(u,v), z(u,v))。</summary>
    ParametricSurface,

    /// <summary>隐函数曲面 F(x,y,z) = 0。</summary>
    ImplicitSurface,
}

/// <summary>
/// 3D 函数/曲面的定义（**只描述"要画什么"，不含采样结果**）。
///
/// <para>采样成网格或折线由曲面构建器负责（那里的分辨率上限与异步取消是独立的关注点），
/// 解析器只负责把脚本里的表达式与范围正确读出来。</para>
/// </summary>
public sealed class FuncDef3D
{
    /// <summary>脚本原文，用于回写与错误提示。</summary>
    public string Raw { get; set; } = string.Empty;

    public FuncKind3D Kind { get; set; }

    /// <summary>
    /// 显函数曲面的 z = f(x,y) 表达式，
    /// 或隐函数曲面的 F(x,y,z) 表达式（等号已化为"左式减右式"）。
    /// </summary>
    public string? SurfaceExpression { get; set; }

    /// <summary>
    /// 三个分量表达式。
    /// 参数曲线为 <c>x(t) / y(t) / z(t)</c>；参数曲面为 <c>x(u,v) / y(u,v) / z(u,v)</c>。
    /// </summary>
    public string? CurveX { get; set; }

    public string? CurveY { get; set; }

    public string? CurveZ { get; set; }

    /// <summary>显函数曲面：x 范围；参数曲线：t 范围；参数曲面：u 范围。</summary>
    public double UMin { get; set; } = -3;

    public double UMax { get; set; } = 3;

    /// <summary>显函数曲面：y 范围；参数曲面：v 范围。</summary>
    public double VMin { get; set; } = -3;

    public double VMax { get; set; } = 3;

    /// <summary>隐函数曲面的 z 采样范围（其余种类不使用）。</summary>
    public double ZMin { get; set; } = -3;

    public double ZMax { get; set; } = 3;

    /// <summary>采样密度（网格分段数 / 曲线采样段数）。构建器会再夹到自己的上限内。</summary>
    public int Resolution { get; set; } = SurfaceBuilders.DefaultResolution;

    public GeoStrokeStyle Style { get; set; } = GeoStrokeStyle.Solid;

    public Color? OverrideColor { get; set; }
}

/// <summary>
/// 3D 几何脚本解析器。
///
/// <para><b>为什么与 2D 的解析器分开</b>：语法里新增了三维专用的指令（球、圆柱、圆锥、曲面、参数曲线），
/// 且 2D 的点是二元坐标、3D 是三元。共用一套文法会让 2D 已经稳定的解析路径承担不必要的回归风险，
/// 而 2D 那条路径被 200 多个用例保护着。</para>
///
/// <para><b>语法</b>（与 2D 保持同样的风格：一行一指令、<c>;</c> 分隔、<c>//</c> 注释、大小写不敏感）：</para>
/// <code>
/// range x[-5,5] y[-5,5] z[-3,3]     坐标范围（与 2D 一样用坐标系统划定）
/// grid on | grid off                网格开关（三个坐标平面）
/// label on | label off              刻度数字开关
/// tick 1                            刻度间隔
///
/// P A(1,2,3)                        定义点
/// S A-B                             线段
/// L A-B                             直线（延伸到坐标范围外）
/// ray A-B                           射线（从 A 经 B 延伸）
/// vec A-B                           向量（带箭头）
/// poly A-B-C-D                      多边形
///
/// C O 3                             圆：圆心 O、半径 3（默认在 XY 平面）
/// C O 3 (0,1,0)                     圆：指定法线
/// C A-B-C                           过三点的外接圆
/// sphere O 3                        球：球心 O、半径 3
/// cyl O 3 5                         圆柱：底面圆心 O、半径 3、高 5（轴向默认 +Z）
/// cone O 3 (0,0,5)                  圆锥：底面圆心 O、半径 3、顶点 (0,0,5)
///
/// f z=x^2+y^2 [-3,3] [-3,3]         显函数曲面（范围可省略，默认取坐标范围）
/// curve (x=t, y=t^2, z=t) [0,2]     参数曲线（范围为 t 的取值范围）
/// </code>
/// </summary>
public sealed class GeoScriptParser3D
{
    private readonly Dictionary<string, GeoPoint3D> _points = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GeoObject3D> _objects = new();
    private readonly List<FuncDef3D> _functions = new();
    private readonly CoordinateSystem3D _coord = new();

    /// <summary>当前采样分辨率（由 <c>res</c> 指令设定，作用于其后定义的函数）。</summary>
    private int _resolution = SurfaceBuilders.DefaultResolution;

    /// <summary>解析过程中记录的错误（不影响其余指令继续解析）。</summary>
    public List<string> Errors { get; } = new();

    private static readonly Regex RangePattern = new(
        @"([xyzXYZ])\s*\[\s*([^,\]]+)\s*,\s*([^\]]+)\]",
        RegexOptions.Compiled);

    private static readonly Regex RangePairPattern = new(
        @"\[\s*([^,\]]+)\s*,\s*([^\]]+)\]",
        RegexOptions.Compiled);

    private static readonly Regex PointPattern = new(
        @"^([A-Za-z][A-Za-z0-9]*)\s*\(\s*([^)]*)\)$",
        RegexOptions.Compiled);

    /// <summary>解析脚本，返回几何对象、坐标系、函数定义与错误列表。</summary>
    public (List<GeoObject3D> objects, CoordinateSystem3D coord, List<FuncDef3D> functions,
        List<string> errors) Parse(string script)
    {
        _points.Clear();
        _objects.Clear();
        _functions.Clear();
        Errors.Clear();

        ResetCoord();

        if (string.IsNullOrWhiteSpace(script))
            return (_objects, _coord, _functions, Errors);

        var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var lineNumber = lineIndex + 1;

            // 先去掉行注释，再按 ; 切分（一行可以写多条指令，与 2D 一致）
            var line = StripComment(lines[lineIndex]);

            foreach (var rawInstruction in line.Split(';'))
            {
                var instruction = rawInstruction.Trim();
                if (instruction.Length == 0) continue;

                try
                {
                    Execute(instruction, lineNumber);
                }
                catch (Exception ex)
                {
                    // 单条指令的问题不应该让整篇脚本解析中断
                    Errors.Add($"第 {lineNumber} 行: 指令「{instruction}」处理失败 - {ex.Message}");
                }
            }
        }

        return (_objects, _coord, _functions, Errors);
    }

    private void ResetCoord()
    {
        _coord.Enabled = true;
        _coord.XMin = -5;
        _coord.XMax = 5;
        _coord.YMin = -5;
        _coord.YMax = 5;
        _coord.ZMin = -5;
        _coord.ZMax = 5;
        _coord.TickInterval = 1;
        _coord.ShowAllTicks = false;
        _coord.ShowTickLabels = true;
        _coord.ShowAxes = true;
        _coord.ShowGridXY = true;
        _coord.ShowGridXZ = false;
        _coord.ShowGridYZ = false;
        _coord.CustomXTicks = new List<double>();
        _coord.CustomYTicks = new List<double>();
        _coord.CustomZTicks = new List<double>();

        _resolution = SurfaceBuilders.DefaultResolution;
    }

    private void Execute(string instruction, int lineNumber)
    {
        var spaceIndex = instruction.IndexOf(' ');
        var keyword = (spaceIndex < 0 ? instruction : instruction[..spaceIndex]).ToLowerInvariant();
        var rest = spaceIndex < 0 ? string.Empty : instruction[(spaceIndex + 1)..].Trim();

        switch (keyword)
        {
            case "range":
                ParseRange(rest, lineNumber);
                break;

            case "grid":
                if (!TryParseOnOff(rest, out var gridOn))
                {
                    Errors.Add($"第 {lineNumber} 行: grid 需要 on 或 off");
                    break;
                }

                _coord.ShowGridXY = gridOn;
                _coord.ShowGridXZ = gridOn;
                _coord.ShowGridYZ = gridOn;
                break;

            case "label":
                if (!TryParseOnOff(rest, out var labelOn))
                {
                    Errors.Add($"第 {lineNumber} 行: label 需要 on 或 off");
                    break;
                }

                _coord.ShowTickLabels = labelOn;
                break;

            case "tick":
                if (!TryParseNumber(rest, out var tick) || tick <= 0)
                {
                    Errors.Add($"第 {lineNumber} 行: tick 需要一个正数，实际为「{rest}」");
                    break;
                }

                _coord.TickInterval = tick;
                break;

            case "p":
                ParsePoint(rest, lineNumber);
                break;

            case "s":
                AddSegmentLike<GeoSegment3D>(rest, lineNumber, "S");
                break;

            case "l":
                AddSegmentLike<GeoLine3D>(rest, lineNumber, "L");
                break;

            case "ray":
                AddSegmentLike<GeoRay3D>(rest, lineNumber, "ray");
                break;

            case "vec":
                AddSegmentLike<GeoVector3D>(rest, lineNumber, "vec");
                break;

            case "poly":
                ParsePolygon(rest, lineNumber);
                break;

            case "c":
                ParseCircle(rest, lineNumber);
                break;

            case "sphere":
                ParseSphere(rest, lineNumber);
                break;

            case "cyl":
                ParseCylinder(rest, lineNumber);
                break;

            case "cone":
                ParseCone(rest, lineNumber);
                break;

            case "f":
                ParseSurface(rest, lineNumber);
                break;

            case "curve":
                ParseParametricCurve(rest, lineNumber);
                break;

            case "surf":
                ParseParametricSurface(rest, lineNumber);
                break;

            case "g":
                ParseImplicitSurface(rest, lineNumber);
                break;

            case "res":
                if (!int.TryParse(rest.Trim(), out var resolution))
                {
                    Errors.Add($"第 {lineNumber} 行: res 需要一个整数（{rest}）");
                    break;
                }

                _resolution = SurfaceBuilders.ClampResolution(resolution);

                if (_resolution != resolution)
                {
                    Errors.Add($"第 {lineNumber} 行: 分辨率已调整到 {_resolution}"
                               + $"（允许范围 {SurfaceBuilders.MinResolution}~{SurfaceBuilders.MaxResolution}）");
                }

                break;

            default:
                Errors.Add($"第 {lineNumber} 行: 无法识别的指令「{keyword}」");
                break;
        }
    }

    // ===== 指令实现 =====

    private void ParseRange(string rest, int lineNumber)
    {
        var matches = RangePattern.Matches(rest);

        if (matches.Count == 0)
        {
            Errors.Add($"第 {lineNumber} 行: range 需要形如 x[-5,5] 的写法，实际为「{rest}」");
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in matches)
        {
            var axisName = match.Groups[1].Value.ToUpperInvariant();

            if (!seen.Add(axisName))
            {
                Errors.Add($"第 {lineNumber} 行: range 中 {axisName} 轴重复指定");
                continue;
            }

            if (!TryParseNumber(match.Groups[2].Value, out var min) ||
                !TryParseNumber(match.Groups[3].Value, out var max))
            {
                Errors.Add($"第 {lineNumber} 行: range {axisName} 的边界不是有效数字");
                continue;
            }

            if (min >= max)
            {
                Errors.Add($"第 {lineNumber} 行: range {axisName} 的下界必须小于上界（{min} ≥ {max}）");
                continue;
            }

            switch (axisName)
            {
                case "X": _coord.XMin = min; _coord.XMax = max; break;
                case "Y": _coord.YMin = min; _coord.YMax = max; break;
                default: _coord.ZMin = min; _coord.ZMax = max; break;
            }
        }
    }

    private void ParsePoint(string rest, int lineNumber)
    {
        // 允许 P A(1,2,3); P B(0,0,0) 这种一行多点的写法（2D 也支持）
        var match = PointPattern.Match(rest);

        if (!match.Success)
        {
            Errors.Add($"第 {lineNumber} 行: 点的写法应为 P 名称(x,y,z)，实际为「{rest}」");
            return;
        }

        var name = match.Groups[1].Value;

        if (!TryParsePoint3D(match.Groups[2].Value, out var position))
        {
            Errors.Add($"第 {lineNumber} 行: 点 {name} 的坐标无法解析（{match.Groups[2].Value}）");
            return;
        }

        if (_points.ContainsKey(name))
        {
            Errors.Add($"第 {lineNumber} 行: 点 {name} 重复定义");
            return;
        }

        var point = new GeoPoint3D { Position = position, Label = name };
        _points[name] = point;
        _objects.Add(point);
    }

    private void AddSegmentLike<T>(string rest, int lineNumber, string command)
        where T : GeoSegment3D, new()
    {
        var style = GeoStrokeStyle.Solid;

        if (!TryExtractStyle(ref rest, out style, lineNumber, command))
            return;

        if (!TryResolveTwoPoints(rest, lineNumber, command, out var a, out var b))
            return;

        _objects.Add(new T { Start = a, End = b, Style = style });
    }

    /// <summary>
    /// 取出指令尾部可选的线型关键字（<c>solid</c> / <c>dashed</c> / <c>dotted</c>），
    /// 写法与平面几何完全一致（<c>S A-B dashed</c>）。
    ///
    /// <para>顺带把**无法识别的尾部参数报成错误**。此前尾部多余内容会被静默忽略，
    /// 于是 <c>S A-B dashed</c> 画出来是实线，用户只会认为"线型功能坏了" ——
    /// 这类"输入被默默丢掉"的情况必须报出来，而不是让它看起来成功了。</para>
    /// </summary>
    private bool TryExtractStyle(ref string rest, out GeoStrokeStyle style, int lineNumber,
        string command)
    {
        style = GeoStrokeStyle.Solid;

        var tokens = SplitTokens(rest);
        if (tokens.Count == 0) return true;

        var lastToken = tokens[^1];
        var last = lastToken.Trim().ToLowerInvariant();

        switch (last)
        {
            case "solid":
            case "dashed":
            case "dotted":
                style = last switch
                {
                    "dashed" => GeoStrokeStyle.Dashed,
                    "dotted" => GeoStrokeStyle.Dotted,
                    _ => GeoStrokeStyle.Solid,
                };

                // 去掉已消费的线型关键字，剩下的交给点对解析
                rest = rest[..rest.LastIndexOf(lastToken, StringComparison.Ordinal)].Trim();
                return true;
        }

        // 只有点对本身（如 poly 的 A-B-C-D）属于正常写法
        if (tokens.Count == 1) return true;

        Errors.Add($"第 {lineNumber} 行: {command} 无法识别多余参数「{lastToken}」"
                   + "（线型只支持 solid / dashed / dotted）");

        return false;
    }

    private void ParsePolygon(string rest, int lineNumber)
    {
        var style = GeoStrokeStyle.Solid;

        if (!TryExtractStyle(ref rest, out style, lineNumber, "poly"))
            return;

        var names = SplitPointNames(rest);

        if (names.Count < 3)
        {
            Errors.Add($"第 {lineNumber} 行: poly 至少需要 3 个点，实际 {names.Count} 个");
            return;
        }

        var polygon = new GeoPolygon3D { Style = style };

        foreach (var name in names)
        {
            if (!TryResolvePoint(name, lineNumber, out var point, "poly"))
                return;

            polygon.Points.Add(point);
        }

        _objects.Add(polygon);
    }

    private void ParseCircle(string rest, int lineNumber)
    {
        var tokens = SplitTokens(rest);

        if (tokens.Count == 0)
        {
            Errors.Add($"第 {lineNumber} 行: C 需要参数，例如 C O 3");
            return;
        }

        // 形态一：C A-B-C —— 过三点的外接圆
        if (tokens.Count == 1 && tokens[0].Contains('-'))
        {
            var names = SplitPointNames(tokens[0]);
            if (names.Count != 3)
            {
                Errors.Add($"第 {lineNumber} 行: 外接圆需要 3 个点，实际 {names.Count} 个");
                return;
            }

            var resolved = new List<GeoPoint3D>(3);
            foreach (var name in names)
            {
                if (!TryResolvePoint(name, lineNumber, out var point, "C"))
                    return;

                resolved.Add(point);
            }

            if (!TryCircumcircle(resolved[0].Position, resolved[1].Position, resolved[2].Position,
                    out var center, out var normal, out var radius))
            {
                Errors.Add($"第 {lineNumber} 行: 三点共线，无法确定外接圆");
                return;
            }

            _objects.Add(new GeoCircle3D { Center = center, Normal = normal, Radius = radius });
            return;
        }

        // 形态二：C O 3 [法线]
        if (tokens.Count < 2 || !TryResolvePoint(tokens[0], lineNumber, out var centerPoint, "C"))
            return;

        if (!TryParseNumber(tokens[1], out var circleRadius) || circleRadius <= 0)
        {
            Errors.Add($"第 {lineNumber} 行: 圆的半径必须是正数，实际为「{tokens[1]}」");
            return;
        }

        var circleNormal = new Vector3D(0, 0, 1);

        if (tokens.Count >= 3 && !TryParseVector3D(tokens[2], out circleNormal))
        {
            Errors.Add($"第 {lineNumber} 行: 圆的法线无法解析（{tokens[2]}）");
            return;
        }

        _objects.Add(new GeoCircle3D
        {
            Center = centerPoint.Position,
            Normal = circleNormal,
            Radius = circleRadius,
        });
    }

    private void ParseSphere(string rest, int lineNumber)
    {
        var tokens = SplitTokens(rest);

        if (tokens.Count < 2 || !TryResolvePoint(tokens[0], lineNumber, out var center, "sphere"))
            return;

        if (!TryParseNumber(tokens[1], out var radius) || radius <= 0)
        {
            Errors.Add($"第 {lineNumber} 行: 球的半径必须是正数，实际为「{tokens[1]}」");
            return;
        }

        _objects.Add(new GeoSphere3D { Center = center.Position, Radius = radius });
    }

    private void ParseCylinder(string rest, int lineNumber)
    {
        var tokens = SplitTokens(rest);

        if (tokens.Count < 3 || !TryResolvePoint(tokens[0], lineNumber, out var baseCenter, "cyl"))
            return;

        if (!TryParseNumber(tokens[1], out var radius) || radius <= 0)
        {
            Errors.Add($"第 {lineNumber} 行: 圆柱的半径必须是正数，实际为「{tokens[1]}」");
            return;
        }

        if (!TryParseNumber(tokens[2], out var height) || height <= 0)
        {
            Errors.Add($"第 {lineNumber} 行: 圆柱的高必须是正数，实际为「{tokens[2]}」");
            return;
        }

        var axis = new Vector3D(0, 0, 1);

        if (tokens.Count >= 4 && !TryParseVector3D(tokens[3], out axis))
        {
            Errors.Add($"第 {lineNumber} 行: 圆柱的轴向无法解析（{tokens[3]}）");
            return;
        }

        _objects.Add(new GeoCylinder3D
        {
            BaseCenter = baseCenter.Position,
            Radius = radius,
            Height = height,
            Axis = axis,
        });
    }

    private void ParseCone(string rest, int lineNumber)
    {
        var tokens = SplitTokens(rest);

        if (tokens.Count < 3 || !TryResolvePoint(tokens[0], lineNumber, out var baseCenter, "cone"))
            return;

        if (!TryParseNumber(tokens[1], out var radius) || radius <= 0)
        {
            Errors.Add($"第 {lineNumber} 行: 圆锥的底面半径必须是正数，实际为「{tokens[1]}」");
            return;
        }

        if (!TryParsePoint3D(tokens[2], out var apex))
        {
            Errors.Add($"第 {lineNumber} 行: 圆锥顶点的坐标无法解析（{tokens[2]}）");
            return;
        }

        _objects.Add(new GeoCone3D
        {
            BaseCenter = baseCenter.Position,
            Radius = radius,
            Apex = apex,
        });
    }

    private void ParseSurface(string rest, int lineNumber)
    {
        // f z=x^2+y^2 [-3,3] [-3,3]
        var ranges = ExtractRanges(rest, out var withoutRanges);
        var expression = withoutRanges.Trim();

        if (expression.StartsWith("z", StringComparison.OrdinalIgnoreCase))
        {
            var equalsIndex = expression.IndexOf('=');
            if (equalsIndex > 0)
                expression = expression[(equalsIndex + 1)..].Trim();
        }

        if (expression.Length == 0)
        {
            Errors.Add($"第 {lineNumber} 行: 曲面缺少表达式，例如 f z=x^2+y^2");
            return;
        }

        // 曲面表达式只允许 x 与 y：写成 z 或 t 会让求值结果静默出错（被当成常量或 0）
        if (FuncExpr3D.ContainsStandaloneVariable(expression, "z") ||
            FuncExpr3D.ContainsStandaloneVariable(expression, "t"))
        {
            Errors.Add($"第 {lineNumber} 行: 曲面表达式只能使用变量 x 与 y（{expression}）");
            return;
        }

        if (!FuncExpr3D.TryEvaluateSurface(expression, 1, 1, out _))
        {
            Errors.Add($"第 {lineNumber} 行: 曲面表达式无法求值（{expression}）");
            return;
        }

        var func = new FuncDef3D
        {
            Raw = $"f z={expression}",
            Kind = FuncKind3D.Surface,
            SurfaceExpression = expression,
            UMin = _coord.XMin,
            UMax = _coord.XMax,
            VMin = _coord.YMin,
            VMax = _coord.YMax,
            Resolution = _resolution,
        };

        ApplyRanges(func, ranges);
        _functions.Add(func);
    }

    private void ParseParametricCurve(string rest, int lineNumber)
    {
        // curve (x=t, y=t^2, z=t) [0,2]
        var openIndex = rest.IndexOf('(');
        var closeIndex = rest.IndexOf(')');

        if (openIndex < 0 || closeIndex < openIndex)
        {
            Errors.Add($"第 {lineNumber} 行: 参数曲线的写法应为 curve (x=t, y=t^2, z=t) [0,2]");
            return;
        }

        var components = rest[(openIndex + 1)..closeIndex];
        var ranges = ExtractRanges(rest[(closeIndex + 1)..], out _);

        var func = new FuncDef3D
        {
            Raw = $"curve ({components.Trim()})",
            Kind = FuncKind3D.ParametricCurve,
            UMin = 0,
            UMax = 1,
            Resolution = _resolution,
        };

        foreach (var component in components.Split(','))
        {
            var equalsIndex = component.IndexOf('=');
            if (equalsIndex <= 0)
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲线的分量写法应为 x=t（{component.Trim()}）");
                return;
            }

            var key = component[..equalsIndex].Trim().ToLowerInvariant();
            var value = component[(equalsIndex + 1)..].Trim();

            if (value.Length == 0)
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲线的 {key} 分量为空");
                return;
            }

            // 参数曲线的分量只能用 t：出现 x/y 会被单变量求值当成常量或 0，结果静默出错
            if (FuncExpr3D.ContainsStandaloneVariable(value, "x") ||
                FuncExpr3D.ContainsStandaloneVariable(value, "y"))
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲线的分量只能使用变量 t（{key}={value}）");
                return;
            }

            if (!FuncExpr3D.TryEvaluateCurve(value, 0, out _))
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲线分量 {key}={value} 无法求值");
                return;
            }

            switch (key)
            {
                case "x": func.CurveX = value; break;
                case "y": func.CurveY = value; break;
                case "z": func.CurveZ = value; break;
                default:
                    Errors.Add($"第 {lineNumber} 行: 参数曲线只支持 x / y / z 三个分量（{key}）");
                    return;
            }
        }

        if (func.CurveX == null || func.CurveY == null)
        {
            Errors.Add($"第 {lineNumber} 行: 参数曲线至少需要 x 与 y 两个分量");
            return;
        }

        // z 缺省为 0（平面曲线也是合法的参数曲线）
        func.CurveZ ??= "0";

        ApplyRanges(func, ranges);
        _functions.Add(func);
    }

    /// <summary>参数曲面：<c>surf (x=cos(u)*cos(v), y=cos(u)*sin(v), z=sin(u)) [0,pi] [0,2pi]</c></summary>
    private void ParseParametricSurface(string rest, int lineNumber)
    {
        var openIndex = rest.IndexOf('(');
        var closeIndex = rest.IndexOf(')');

        if (openIndex < 0 || closeIndex < openIndex)
        {
            Errors.Add($"第 {lineNumber} 行: 参数曲面的写法应为 surf (x=u, y=v, z=u*v) [0,1] [0,1]");
            return;
        }

        var components = rest[(openIndex + 1)..closeIndex];
        var ranges = ExtractRanges(rest[(closeIndex + 1)..], out _);

        var func = new FuncDef3D
        {
            Raw = $"surf ({components.Trim()})",
            Kind = FuncKind3D.ParametricSurface,
            UMin = 0,
            UMax = 1,
            VMin = 0,
            VMax = 1,
            Resolution = _resolution,
        };

        foreach (var component in components.Split(','))
        {
            var equalsIndex = component.IndexOf('=');
            if (equalsIndex <= 0)
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲面的分量写法应为 x=u*v（{component.Trim()}）");
                return;
            }

            var key = component[..equalsIndex].Trim().ToLowerInvariant();
            var value = component[(equalsIndex + 1)..].Trim();

            if (value.Length == 0)
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲面的 {key} 分量为空");
                return;
            }

            // 分量里混入 x/y/z/t 会被求值当作 0，图形静默变形而不报错
            if (!FuncExpr3D.UsesOnlyUv(value))
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲面的分量只能使用变量 u 与 v（{key}={value}）");
                return;
            }

            if (!FuncExpr3D.TryEvaluateSurfaceComponent(value, 0, 0, out _))
            {
                Errors.Add($"第 {lineNumber} 行: 参数曲面分量 {key}={value} 无法求值");
                return;
            }

            switch (key)
            {
                case "x": func.CurveX = value; break;
                case "y": func.CurveY = value; break;
                case "z": func.CurveZ = value; break;
                default:
                    Errors.Add($"第 {lineNumber} 行: 参数曲面只支持 x / y / z 三个分量（{key}）");
                    return;
            }
        }

        // 三个分量缺一不可：缺一个就退化成一条曲线，看着"有东西"但完全不是用户要的
        if (func.CurveX == null || func.CurveY == null || func.CurveZ == null)
        {
            Errors.Add($"第 {lineNumber} 行: 参数曲面需要 x / y / z 三个分量");
            return;
        }

        ApplyRanges(func, ranges);
        _functions.Add(func);
    }

    /// <summary>隐函数曲面：<c>g x^2+y^2+z^2=1 [-2,2] [-2,2] [-2,2]</c></summary>
    private void ParseImplicitSurface(string rest, int lineNumber)
    {
        var ranges = ExtractRanges(rest, out var withoutRanges);

        var equalsIndex = withoutRanges.IndexOf('=');

        if (equalsIndex <= 0 || equalsIndex >= withoutRanges.Length - 1)
        {
            Errors.Add($"第 {lineNumber} 行: 隐函数曲面需要形如 g F(x,y,z)=0 的等式");
            return;
        }

        var left = withoutRanges[..equalsIndex].Trim();
        var right = withoutRanges[(equalsIndex + 1)..].Trim();

        if (left.Length == 0 || right.Length == 0)
        {
            Errors.Add($"第 {lineNumber} 行: 隐函数曲面的等号两侧都不能为空");
            return;
        }

        // 化成"左式减右式"：求值器只算表达式的值，等号必须由这里消掉
        var expression = $"({left})-({right})";

        if (FuncExpr3D.ContainsStandaloneVariable(expression, "t"))
        {
            Errors.Add($"第 {lineNumber} 行: 隐函数曲面只能使用变量 x / y / z（{expression}）");
            return;
        }

        if (!TryEvaluateImplicit(expression, 1, 1, 1))
        {
            Errors.Add($"第 {lineNumber} 行: 隐函数表达式无法求值（{expression}）");
            return;
        }

        var func = new FuncDef3D
        {
            Raw = $"g {left}={right}",
            Kind = FuncKind3D.ImplicitSurface,
            SurfaceExpression = expression,
            UMin = _coord.XMin,
            UMax = _coord.XMax,
            VMin = _coord.YMin,
            VMax = _coord.YMax,
            ZMin = _coord.ZMin,
            ZMax = _coord.ZMax,
            Resolution = _resolution,
        };

        ApplyRanges(func, ranges);
        _functions.Add(func);
    }

    /// <summary>隐函数求值（解析校验与构建共用同一入口，避免两处判断不一致）。</summary>
    public static bool TryEvaluateImplicit(string expression, double x, double y, double z)
    {
        try
        {
            var value = GeometryEditor.FunctionEvaluator.Evaluate(expression, x, y, z);
            return double.IsFinite(value);
        }
        catch
        {
            return false;
        }
    }

    // ===== 辅助 =====

    private static string StripComment(string line)
    {
        var index = line.IndexOf("//", StringComparison.Ordinal);
        return index < 0 ? line : line[..index];
    }

    private static bool TryParseOnOff(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "on":
            case "true":
            case "1":
                value = true;
                return true;

            case "off":
            case "false":
            case "0":
                value = false;
                return true;

            default:
                value = false;
                return false;
        }
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryParsePoint3D(string text, out Point3D point)
    {
        point = default;

        // 允许 (x,y,z) 与 x,y,z 两种写法：
        // 点定义走正则时括号已被剥离，但 cone O 3 (0,0,4) 这类参数是以整段 token 传进来的，
        // 不统一在这里处理就会变成"某些指令的坐标能解析、另一些不能"的诡异差异。
        var trimmed = text.Trim();
        if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
            trimmed = trimmed[1..^1];

        var parts = trimmed.Split(',');
        if (parts.Length != 3) return false;

        if (!TryParseNumber(parts[0], out var x) ||
            !TryParseNumber(parts[1], out var y) ||
            !TryParseNumber(parts[2], out var z))
            return false;

        point = new Point3D(x, y, z);
        return true;
    }

    private static bool TryParseVector3D(string text, out Vector3D vector)
    {
        vector = new Vector3D(0, 0, 1);

        var trimmed = text.Trim();

        // 允许 (x,y,z) 与 x,y,z 两种写法
        if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
            trimmed = trimmed[1..^1];

        if (!TryParsePoint3D(trimmed, out var point)) return false;

        vector = new Vector3D(point.X, point.Y, point.Z);
        return vector.LengthSquared > 1e-18;
    }

    /// <summary>按空白切分参数，但保留括号内的内容不被拆开。</summary>
    private static List<string> SplitTokens(string text)
    {
        var tokens = new List<string>();
        var depth = 0;
        var current = new System.Text.StringBuilder();

        foreach (var ch in text)
        {
            if (ch == '(') depth++;
            else if (ch == ')') depth--;

            if (char.IsWhiteSpace(ch) && depth == 0)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static List<string> SplitPointNames(string text) =>
        text.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToList();

    private bool TryResolveTwoPoints(string rest, int lineNumber, string command,
        out GeoPoint3D a, out GeoPoint3D b)
    {
        a = null!;
        b = null!;

        var names = SplitPointNames(rest);

        if (names.Count != 2)
        {
            Errors.Add($"第 {lineNumber} 行: {command} 需要两个点（形如 A-B），实际「{rest}」");
            return false;
        }

        if (!TryResolvePoint(names[0], lineNumber, out a, command)) return false;
        if (!TryResolvePoint(names[1], lineNumber, out b, command)) return false;

        if (ReferenceEquals(a, b))
        {
            Errors.Add($"第 {lineNumber} 行: {command} 的两个点相同（{names[0]}）");
            return false;
        }

        return true;
    }

    private bool TryResolvePoint(string name, int lineNumber, out GeoPoint3D point, string command)
    {
        point = null!;

        if (_points.TryGetValue(name, out var found))
        {
            point = found;
            return true;
        }

        Errors.Add($"第 {lineNumber} 行: {command} 引用了未定义的点「{name}」");
        return false;
    }

    private static List<(double A, double B)> ExtractRanges(string text, out string remaining)
    {
        var matches = RangePairPattern.Matches(text);
        var ranges = new List<(double, double)>();

        foreach (Match match in matches)
        {
            if (TryParseNumber(match.Groups[1].Value, out var a) &&
                TryParseNumber(match.Groups[2].Value, out var b))
                ranges.Add((a, b));
        }

        remaining = RangePairPattern.Replace(text, " ");
        return ranges;
    }

    private static void ApplyRanges(FuncDef3D func, List<(double A, double B)> ranges)
    {
        if (ranges.Count >= 1)
        {
            func.UMin = ranges[0].A;
            func.UMax = ranges[0].B;
        }

        if (ranges.Count >= 2)
        {
            func.VMin = ranges[1].A;
            func.VMax = ranges[1].B;
        }

        // 第三个区间只有隐函数曲面会用到（z 方向），其余种类保留默认值
        if (ranges.Count >= 3)
        {
            func.ZMin = ranges[2].A;
            func.ZMax = ranges[2].B;
        }
    }

    /// <summary>
    /// 三点外接圆。三点共线（或重合）时返回 false。
    ///
    /// <para>做法：先把三点投影到过第一点的一个平面正交基上，转成二维的外接圆问题，
    /// 再把圆心还原回三维。直接解三维方程组更容易在退化情形下产生 NaN。</para>
    /// </summary>
    public static bool TryCircumcircle(Point3D a, Point3D b, Point3D c,
        out Point3D center, out Vector3D normal, out double radius)
    {
        center = default;
        normal = new Vector3D(0, 0, 1);
        radius = 0;

        var ab = b - a;
        var ac = c - a;
        var cross = Vector3D.CrossProduct(ab, ac);

        if (cross.LengthSquared < 1e-18) return false;   // 三点共线

        cross.Normalize();
        normal = cross;

        GeoMath3D.BuildPlaneBasis(cross, out var u, out var v);

        var abX = Vector3D.DotProduct(ab, u);
        var abY = Vector3D.DotProduct(ab, v);
        var acX = Vector3D.DotProduct(ac, u);
        var acY = Vector3D.DotProduct(ac, v);

        var determinant = 2 * (abX * acY - abY * acX);
        if (Math.Abs(determinant) < 1e-15) return false;

        var abLen = abX * abX + abY * abY;
        var acLen = acX * acX + acY * acY;

        var centerX = (acY * abLen - abY * acLen) / determinant;
        var centerY = (abX * acLen - acX * abLen) / determinant;

        center = a + u * centerX + v * centerY;
        radius = Math.Sqrt(centerX * centerX + centerY * centerY);
        return radius > 1e-12;
    }
}

/// <summary>
/// 3D 函数表达式的求值适配层。
///
/// <para><b>为什么用"变量改名"而不是改造 <c>FunctionEvaluator</c></b>：
/// 那个求值器被 2D 的 200 多个用例保护着，而参数曲线的每个分量只含**一个**变量 <c>t</c>；
/// 把独立的 <c>t</c> 改写成它认识的自变量 <c>x</c> 后即可用单变量重载求值，
/// 既满足需求，又把回归风险限制在 3D 这一侧。</para>
///
/// <para>改名前会先检查表达式里是否混入了别的变量（曲面里的 z/t、参数曲线的 x/y），
/// 因为那些变量在单变量求值里会被当作常量或 0，**不会报错但结果完全错**。</para>
/// </summary>
public static class FuncExpr3D
{
    /// <summary>
    /// 判断表达式里是否出现了独立的指定变量。
    ///
    /// <para>词边界只看**字母与下划线**、不看数字：求值器支持隐式乘法，
    /// <c>2t</c> 是合法写法（等于 2×t）。若把数字也算进标识符字符，
    /// <c>2t</c> 会被认为"t 不是独立的变量"从而漏掉改名，求值时静默得到 0。</para>
    /// </summary>
    public static bool ContainsStandaloneVariable(string expression, string variable)
    {
        if (string.IsNullOrEmpty(expression)) return false;

        return Regex.IsMatch(expression, $@"(?<![A-Za-z_]){Regex.Escape(variable)}(?![A-Za-z_])",
            RegexOptions.IgnoreCase);
    }

    /// <summary>求值显函数曲面 z = f(x,y)。</summary>
    public static bool TryEvaluateSurface(string expression, double x, double y, out double value)
    {
        try
        {
            value = GeometryEditor.FunctionEvaluator.Evaluate(expression, x, y);
            return double.IsFinite(value);
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    /// <summary>求值参数曲线的单个分量（变量 t）。</summary>
    public static bool TryEvaluateCurve(string expression, double t, out double value)
    {
        try
        {
            var renamed = RenameT(expression);
            value = GeometryEditor.FunctionEvaluator.Evaluate(renamed, t);
            return double.IsFinite(value);
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    /// <summary>
    /// 求值参数曲面的单个分量（变量 <c>u</c> 与 <c>v</c>）。
    ///
    /// <para>与参数曲线同样的思路：把 <c>u/v</c> 改写成求值器认识的两个自变量，
    /// 复用双变量重载，从而无需为 3D 另写一套语法。</para>
    /// </summary>
    public static bool TryEvaluateSurfaceComponent(string expression, double u, double v,
        out double value)
    {
        try
        {
            value = GeometryEditor.FunctionEvaluator.Evaluate(RenameUv(expression), u, v);
            return double.IsFinite(value);
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    /// <summary>判断参数曲面分量是否只使用了 u 与 v 两个变量。</summary>
    public static bool UsesOnlyUv(string expression) =>
        !ContainsStandaloneVariable(expression, "x") &&
        !ContainsStandaloneVariable(expression, "y") &&
        !ContainsStandaloneVariable(expression, "z") &&
        !ContainsStandaloneVariable(expression, "t");

    /// <summary>把独立的 <c>u</c> / <c>v</c> 分别改写成 <c>x</c> / <c>y</c>。</summary>
    private static string RenameUv(string expression)
    {
        var renamed = Regex.Replace(expression, @"(?<![A-Za-z_])u(?![A-Za-z_])", "x",
            RegexOptions.IgnoreCase);

        return Regex.Replace(renamed, @"(?<![A-Za-z_])v(?![A-Za-z_])", "y",
            RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// 把独立的 <c>t</c> 改写成 <c>x</c>（函数名中的 t 不受影响，<c>2t</c> 这种隐式乘法也能正确改名）。
    /// </summary>
    private static string RenameT(string expression) =>
        Regex.Replace(expression, @"(?<![A-Za-z_])t(?![A-Za-z_])", "x", RegexOptions.IgnoreCase);
}
