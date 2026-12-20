using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

using MathPaperGenerator.Core;

namespace MathPaperGenerator.GeometryEditor3D;

/// <summary>场景构建结果。</summary>
public sealed class Scene3DBuildResult
{
    public Scene3D Scene { get; init; } = new();

    /// <summary>需要提示用户但不构成失败的情况（曲面发散跳过若干块、达到面数上限等）。</summary>
    public List<string> Notes { get; } = new();

    public bool HasObjects => Scene.Objects.Count > 0;
}

/// <summary>
/// 把"脚本解析结果"（几何对象 + 函数定义）汇成一个 <see cref="Scene3D"/>。
///
/// <para><b>为什么要独立成一处</b>：文档脚本块（<c>#geo3d</c>）与 3D 脚本导入窗口
/// 都需要"对象 + 函数定义 → 场景"这一步，而其中曲面采样是整条链路上最重的一环。
/// 若两边各写一遍，缓存与护栏只会在其中一边生效——典型表现是"脚本窗口预览很快，
/// 但放进文档后每敲一个键就卡一下"。</para>
/// </summary>
public static class Scene3DBuilder
{
    /// <summary>曲面构建缓存上限。</summary>
    private const int MaxCacheEntries = 48;

    /// <summary>
    /// 曲面构建结果缓存，键为函数定义的完整参数。
    ///
    /// <para>实时预览在用户每次输入后都会重新解析整篇脚本，而隐函数的等值面提取
    /// 在默认分辨率下要做几万次表达式求值（求值器每次调用都会重新分词）。
    /// 没有缓存，文档里只要有一个曲面，每敲一个键都要把它重建一遍。</para>
    /// </summary>
    private static readonly ConcurrentDictionary<string, SurfaceBuildResult> SurfaceCache = new();

    /// <summary>
    /// 构建场景。
    ///
    /// <para>相机与坐标系都取副本：脚本解析结果会被回写与再次解析，
    /// 直接共享同一对象会让两处互相污染（2D 已在 <c>AutoFitToCanvas</c> 上踩过这个坑）。</para>
    /// </summary>
    public static Scene3DBuildResult Build(
        IEnumerable<GeoObject3D>? objects,
        CoordinateSystem3D? coord,
        IEnumerable<FuncDef3D>? functions,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        var result = new Scene3DBuildResult
        {
            Scene =
            {
                Coord = coord?.Clone() ?? new CoordinateSystem3D(),
                Camera = new Camera3D(),
            },
        };

        if (objects != null)
        {
            foreach (var obj in objects)
            {
                // 反序列化或脚本异常都可能产出残缺对象；不过滤会在渲染遍历时抛异常
                if (GeoObject3D.IsRenderable(obj))
                    result.Scene.Objects.Add(obj);
            }
        }

        var definitions = new List<FuncDef3D>();

        // 注意不能在这里"没有函数就提前返回"：那样会跳过末尾的自动取景，
        // 而纯图元场景（正方体、棱锥这类）恰恰是最常见的——它们全都不会被取景，
        // 表现为"图形缩在画面一角、点标显得特别大"。
        if (functions != null)
        {
            foreach (var def in functions)
            {
                if (def != null)
                    definitions.Add(def);
            }
        }

        for (var i = 0; i < definitions.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                result.Notes.Add("曲面构建已取消");
                break;
            }

            var def = definitions[i];
            var built = BuildCached(def, cancellationToken);

            ApplyStyle(built, def);

            if (built.Mesh != null)
                result.Scene.Objects.Add(built.Mesh);
            else if (built.Curve != null)
                result.Scene.Objects.Add(built.Curve);

            // "结果不完整"必须回传给用户，否则他只会看到曲面缺了一块却不知道该改什么
            if (built.Note != null)
                result.Notes.Add(built.Note);

            progress?.Report((i + 1) / (double)definitions.Count);
        }

        // 自动取景：对应平面几何里"坐标范围自动适配画布"。
        //
        // 不做这一步的后果是：用户声明 range 很小（例如 2×2 的场景）时，
        // 图形在画面里只占一小块，而点标与点标签都是**固定像素**大小 ——
        // 看起来就是"小圆点特别大、点标乱飘"。根因在取景，不在点标本身。
        Scene3DFraming.FitCameraToScene(result.Scene, result.Scene.Camera, FramingAspect);

        return result;
    }

    /// <summary>
    /// 取景时假定的视口宽高比。
    ///
    /// <para>文档嵌入与脚本预览都用 700×500 渲染（见 <c>GeoRenderHelper</c> 与脚本窗口），
    /// 因此按 1.4 取景即可让两处观感一致。编辑器视口会另行按自己的尺寸重新适配
    /// （见 <c>GeometryCanvas3D.ZoomToFit</c>）。</para>
    /// </summary>
    public const double FramingAspect = 700.0 / 500.0;

    /// <summary>构建单个函数定义（带缓存）。</summary>
    public static SurfaceBuildResult BuildCached(FuncDef3D def, CancellationToken cancellationToken = default)
    {
        var key = ComposeKey(def);

        // 取消是"这次调用"的状态，不能命中缓存（否则取消过的结果会被永久复用）
        if (!cancellationToken.IsCancellationRequested && SurfaceCache.TryGetValue(key, out var cached))
            return cached;

        var built = SurfaceBuilders.Build(def, cancellationToken);

        if (built.Succeeded)
        {
            // 简单有界：条目数远超上限时清空重来。曲面构建的结果不含跨对象引用，
            // 清空是安全的；刻意不做 LRU 是为了避免为此引入一套额外状态。
            if (SurfaceCache.Count >= MaxCacheEntries)
                SurfaceCache.Clear();

            SurfaceCache[key] = built;
        }

        return built;
    }

    /// <summary>清空曲面缓存（例如全局分辨率设置变化后）。</summary>
    public static void ClearCache() => SurfaceCache.Clear();

    /// <summary>把函数定义里的样式套到构建结果上。</summary>
    private static void ApplyStyle(SurfaceBuildResult built, FuncDef3D def)
    {
        if (built.Curve != null)
        {
            built.Curve.Style = def.Style;
            built.Curve.OverrideColor = def.OverrideColor;
        }

        if (built.Mesh != null && def.OverrideColor.HasValue)
            built.Mesh.FaceColor = def.OverrideColor.Value;
    }

    /// <summary>
    /// 缓存键：函数种类、表达式、全部范围与分辨率。
    /// 范围与分辨率缺一不可——只按表达式缓存会导致"改了范围/精度但图形没变"。
    /// </summary>
    private static string ComposeKey(FuncDef3D def) => string.Join('|',
        def.Kind.ToString(),
        def.SurfaceExpression,
        def.CurveX,
        def.CurveY,
        def.CurveZ,
        def.UMin.ToString("R", CultureInfo.InvariantCulture),
        def.UMax.ToString("R", CultureInfo.InvariantCulture),
        def.VMin.ToString("R", CultureInfo.InvariantCulture),
        def.VMax.ToString("R", CultureInfo.InvariantCulture),
        def.ZMin.ToString("R", CultureInfo.InvariantCulture),
        def.ZMax.ToString("R", CultureInfo.InvariantCulture),
        def.Resolution.ToString(CultureInfo.InvariantCulture));
}
