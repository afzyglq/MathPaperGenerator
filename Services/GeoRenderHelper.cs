using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.GeometryEditor3D;

namespace MathPaperGenerator.Services;

/// <summary>
/// 几何图的"离屏渲染"唯一入口（用几何数据渲染出 <see cref="DrawingImage"/>）。
///
/// <para><b>为什么需要它</b>：此前这段逻辑存在 3 份近乎逐字复制的实现——
/// <c>GeometryCanvas.RenderEditData</c>、<c>ProjectService.ReRenderGeoContainer</c>、
/// <c>GeoImageContainer.ReRenderFromEditData</c>；<c>DocScriptParser</c> 里还有第 4 份内联版本。
/// 它们已经出现语义分叉：</para>
/// <list type="bullet">
/// <item>前两者把 <see cref="CoordinateSystem"/> 复制一份再交给渲染，
/// 而 <c>RenderEditData</c> 与 <c>DocScriptParser</c> 是**直接共享**同一个坐标系对象——
/// 于是渲染中的"自动适配画布"会改写 <c>Origin</c>/<c>Scale</c>，**污染已保存的几何数据**；</item>
/// <item>画布尺寸与前景色各不相同（700x500 与 800x600、默认浅色与导出用的黑色）。</item>
/// </list>
///
/// <para><b>本类的做法</b>：每次渲染都从清零状态出发（见 <see cref="Prepare"/>），
/// 坐标系一律使用副本，并复用一台离屏画布 + 一个有界结果缓存。</para>
///
/// <para><b>复用画布为什么是安全的</b>：<see cref="GeometryCanvas"/> 的渲染只依赖
/// <c>Objects</c> / <c>Functions</c> / <c>Coord</c> / <c>UseMathCoords</c> / <c>ForegroundBrush</c> /
/// <c>_contentScale</c> / <c>RenderSize</c> 这几项。前四项每次都被完整重置；后三项分别由
/// <c>Measure</c>/<c>Arrange</c> 与 <c>ExportToDrawing</c> 自身的"保存-还原"负责。
/// <see cref="CoordinateSystem"/> 内部**没有任何跨次缓存的状态**（刻度由静态的
/// <c>BuildTicks</c> 每次重算），因此不存在上一张图的状态串到下一张的问题。</para>
/// </summary>
internal static class GeoRenderHelper
{
    /// <summary>缓存条目上限（超出按 LRU 淘汰）。</summary>
    private const int MaxCacheEntries = 64;

    /// <summary>
    /// 每线程复用的离屏画布。
    ///
    /// 用 <see cref="ThreadStaticAttribute"/> 而不是单个静态字段：画布是 <c>DispatcherObject</c>，
    /// 每线程各持一份可彻底避免跨线程访问；代价只是每线程一个实例。
    /// 画布以"不启动 30fps 动画定时器"的方式创建——离屏渲染不需要心跳。
    /// </summary>
    [ThreadStatic]
    private static GeometryCanvas? _canvas;

    [ThreadStatic]
    private static Dictionary<string, DrawingImage>? _cache;

    [ThreadStatic]
    private static LinkedList<string>? _cacheOrder;

    private static GeometryCanvas Canvas => _canvas ??= new GeometryCanvas(enableAnimation: false);

    /// <summary>用工程/剪贴板里的几何数据渲染。</summary>
    /// <param name="data">几何数据；为 null 时渲染一张空图</param>
    /// <param name="foreground">前景色（编辑器浅色 / 导出黑色）；null 表示用 <see cref="GeometryCanvas.DefaultForeground"/></param>
    /// <param name="canvasWidth">离屏画布宽（参与缓存键，不可省略）</param>
    /// <param name="canvasHeight">离屏画布高</param>
    /// <param name="cacheKey">
    /// 内容标识；为 null 表示不参与缓存。
    /// <b>约定</b>：内容相同的两次调用必须给出相同的键，内容不同必须给出不同的键——
    /// 键相同就会被直接命中缓存而不再重新渲染。
    /// </param>
    public static DrawingImage Render(GeometryEditData? data, Brush? foreground,
        double canvasWidth, double canvasHeight, string? cacheKey = null)
    {
        // 3D 走场景渲染器。放在这里分派而不是让每个调用方各判一次维度：
        // 调用方遍布文档载入、重绘、打印导出、剪贴板粘贴，
        // 任何一处漏判都会表现为"3D 图变成一张空白（因为它被当成 2D 数据渲染了）"。
        if (data is { Dimension: GeometryDimension.ThreeD })
            return RenderScene(data, foreground, canvasWidth, canvasHeight);

        return RenderFromParts(
            data?.Objects,
            data?.Functions,
            data?.Coord,
            data?.UseMathCoords ?? false,
            foreground,
            canvasWidth,
            canvasHeight,
            cacheKey);
    }

    /// <summary>
    /// 渲染 3D 场景。
    ///
    /// <para><b>刻意不使用缓存</b>：缓存键必须包含内容与相机状态，而相机就藏在场景 JSON 里，
    /// 把整段 JSON 当键等于把整份场景再存 64 份（本类缓存上限）。
    /// 而这条路径每次文档操作只走一次（载入重绘 / 打印导出），缓存收益本就接近于零。
    /// 交互视口更不会走这里——它以 60fps 重绘，命中率只会带来抖动。</para>
    /// </summary>
    private static DrawingImage RenderScene(GeometryEditData data, Brush? foreground,
        double canvasWidth, double canvasHeight)
    {
        var scene = Scene3D.FromJson(data.Scene3D);

        if (scene == null)
        {
            // 场景数据缺失或损坏：不抛异常（本方法被文档载入与导出共用），
            // 交给下面的空渲染产出一张空白图，具体原因由调用方写日志
            return RenderFromParts(null, null, null, false, foreground, canvasWidth, canvasHeight);
        }

        // 配色规则与 2D 完全一致：null = 编辑器深色主题下的浅色线条，
        // 打印/导出时由 DocumentRenderScope 传入黑色。
        var color = foreground is SolidColorBrush solid
            ? solid.Color
            : DefaultForegroundColor;

        var viewport = new Size(canvasWidth, canvasHeight);

        // 第一遍：按原始比例渲染，只为测量内容边界（与 2D 的 ExportToDrawing 同一思路）
        var probe = ScenePainter3D.RenderToImage(scene, color, viewport);
        var scale = ComputeContentScale(probe.Drawing?.Bounds ?? Rect.Empty);

        if (Math.Abs(scale - 1) < 0.01)
            return probe;

        // 第二遍：用补偿后的线宽/点标/字号重新渲染
        return ScenePainter3D.RenderToImage(scene, color, viewport, null, scale);
    }

    /// <summary>
    /// 显示缩放补偿系数。
    ///
    /// <para><b>为什么必须有</b>：文档中的几何图按 <see cref="GeometryCanvas.GetDisplaySize"/>
    /// 的规则缩放显示，而该规则把宽度**钳制在 120~320**。一张铺满 900 像素渲染视口的图
    /// 会被压到约 280 像素 —— 线宽与点标跟着一起变细变小，
    /// 而图的**整体大小**因为钳制看起来几乎没变。
    /// 这正是"换个视角后图形大小没变、线条却突然很细、点标很小"的原因：</para>
    /// <list type="bullet">
    /// <item>在图形只占画面一小块的视角下，内容边界本就只有一两百像素，系数≈1，看着正常；</item>
    /// <item>切到把画面铺满的视角后，内容边界变成 900，系数≈3.3，线条被压到 1/3 粗。</item>
    /// </list>
    ///
    /// <para>这里按实际显示尺寸反推系数，让线宽与点标在文档里始终保持屏幕上的观感。
    /// 与 2D 的 <c>ExportToDrawing</c> 走的是同一套规则。</para>
    /// </summary>
    private static double ComputeContentScale(Rect bounds)
    {
        const double padding = 12;

        if (!(bounds.Width > 0) || !(bounds.Height > 0)) return 1;

        if (!double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)) return 1;

        var contentWidth = bounds.Width + padding * 2;
        var contentHeight = bounds.Height + padding * 2;

        var (displayWidth, _) = GeometryCanvas.GetDisplaySize(contentWidth, contentHeight);

        if (!(displayWidth > 1)) return 1;

        // 下界取 1：内容比显示尺寸还小时图是被放大的，那种情况不需要（也不该）把线画细。
        // 上界 12 是防御性的：内容退化成一条线时尺度会异常，画出来会是荒唐的粗线。
        return Math.Clamp(contentWidth / displayWidth, 1, 12);
    }

    /// <summary>编辑器深色主题下的默认线条色（与 <c>GeometryCanvas.DefaultForeground</c> 同源）。</summary>
    private static Color DefaultForegroundColor =>
        GeometryCanvas.DefaultForeground is SolidColorBrush solid
            ? solid.Color
            : Colors.White;

    /// <summary>用"零件"形式渲染（脚本解析路径直接用解析结果，不必先拼装成几何数据）。</summary>
    public static DrawingImage RenderFromParts(
        IEnumerable<GeoObject>? objects,
        IEnumerable<FunctionDef>? functions,
        CoordinateSystem? coord,
        bool useMathCoords,
        Brush? foreground,
        double canvasWidth,
        double canvasHeight,
        string? cacheKey = null)
    {
        var brush = foreground ?? GeometryCanvas.DefaultForeground;

        var key = TryComposeKey(cacheKey, brush, canvasWidth, canvasHeight, useMathCoords);
        if (key != null && TryGetCached(key, out var cached))
            return cached;

        var canvas = Prepare(objects, functions, coord, useMathCoords, canvasWidth, canvasHeight);

        var drawing = canvas.ExportToDrawing(brush);

        if (key != null)
            Store(key, drawing);

        return drawing;
    }

    /// <summary>清空当前线程的渲染缓存。</summary>
    public static void ClearCache()
    {
        _cache?.Clear();
        _cacheOrder?.Clear();
    }

    /// <summary>
    /// 把复用画布重置为"只包含本次要渲染的内容"。
    ///
    /// 这里逐项重置的正是三份旧实现各自重复维护的那组状态；漏掉任何一项都会让上一次的
    /// 内容串到这一次（例如上一张图的函数仍被画出来）。
    /// </summary>
    private static GeometryCanvas Prepare(
        IEnumerable<GeoObject>? objects,
        IEnumerable<FunctionDef>? functions,
        CoordinateSystem? coord,
        bool useMathCoords,
        double canvasWidth,
        double canvasHeight)
    {
        var canvas = Canvas;

        canvas.Objects.Clear();
        if (objects != null)
        {
            foreach (var obj in objects)
            {
                // 反序列化得到的数据可能含 null 元素、或缺少必要引用的残缺对象；
                // 不过滤会在渲染遍历时抛 NullReferenceException
                if (GeoObject.IsRenderable(obj))
                    canvas.Objects.Add(obj);
            }
        }

        canvas.Functions.Clear();
        if (functions != null)
        {
            foreach (var func in functions)
            {
                if (func != null)
                    canvas.Functions.Add(func);
            }
        }

        // 必须用副本：ExportToDrawing 会经 AutoFitToCanvas 改写 Origin/Scale，
        // 直接传调用方的坐标系会把工程里保存的几何数据改掉。
        var coordCopy = (coord ?? new CoordinateSystem()).Clone();

        // 与文档中的显示规则保持一致（见 GeoImageContainer 的重绘逻辑）：
        // 几何图在文档里总是按"自动适配画布"的形态呈现，导出/预览也应如此，否则两边长得不一样。
        coordCopy.AutoFit = true;
        canvas.Coord = coordCopy;

        canvas.UseMathCoords = useMathCoords;

        canvas.Measure(new Size(canvasWidth, canvasHeight));
        canvas.Arrange(new Rect(0, 0, canvasWidth, canvasHeight));
        canvas.UpdateLayout();

        return canvas;
    }

    /// <summary>
    /// 组装缓存键。
    ///
    /// 必须包含全部影响输出的要素：内容、前景色、画布尺寸、坐标模式。
    /// 其中画布尺寸不能省——三个历史调用点的尺寸并不一致（700x500 与 800x600，纵横比不同），
    /// 而 <c>AutoFitToCanvas</c> 依赖画布尺寸，同一份内容在不同尺寸下结果并不相同。
    /// </summary>
    private static string? TryComposeKey(string? cacheKey, Brush foreground,
        double canvasWidth, double canvasHeight, bool useMathCoords)
    {
        if (string.IsNullOrEmpty(cacheKey)) return null;

        // 只有纯色笔刷才能可靠地转成键；渐变等笔刷无法用字符串区分，
        // 宁可放弃缓存也不要冒"不同前景色命中同一条缓存"的风险。
        if (foreground is not SolidColorBrush solid) return null;

        return string.Concat(
            cacheKey,
            "|", solid.Color.ToString(),
            "|", canvasWidth.ToString(CultureInfo.InvariantCulture),
            "x", canvasHeight.ToString(CultureInfo.InvariantCulture),
            "|", useMathCoords ? "math" : "screen");
    }

    private static bool TryGetCached(string key, out DrawingImage drawing)
    {
        if (_cache != null && _cache.TryGetValue(key, out var found))
        {
            // 命中后移到队尾，维持 LRU 顺序
            _cacheOrder?.Remove(key);
            _cacheOrder?.AddLast(key);

            drawing = found;
            return true;
        }

        drawing = null!;
        return false;
    }

    private static void Store(string key, DrawingImage drawing)
    {
        _cache ??= new Dictionary<string, DrawingImage>(StringComparer.Ordinal);
        _cacheOrder ??= new LinkedList<string>();

        if (_cache.ContainsKey(key))
        {
            _cacheOrder.Remove(key);
        }
        else if (_cache.Count >= MaxCacheEntries && _cacheOrder.First is { } oldest)
        {
            // 缓存必须有界：DrawingImage 会持有整份几何数据与绘制指令，
            // 长时间编辑长文档时若无限增长，内存会一直涨。
            _cache.Remove(oldest.Value);
            _cacheOrder.RemoveFirst();
        }

        _cache[key] = drawing;
        _cacheOrder.AddLast(key);
    }
}
