using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MathPaperGenerator.Services;

/// <summary>
/// 把文档"逐页渲染为位图"后交给打印系统。
///
/// 用途：WPF 打印内部会先把文档序列化成 XPS，其中**矢量文字必须嵌入字体子集**。
/// 某些字体（典型：cambria.ttc 中的 Cambria Math）无法被嵌入，会抛出
/// "xxx has an invalid file format" 直接导致打印失败。位图页面不携带任何字体引用，
/// 因此这条路径必然可用——作为矢量打印失败时的兜底方案。
///
/// 采用**惰性渲染**：只在打印子系统实际取某一页时才渲染该页，避免所有页同时驻留内存。
/// </summary>
internal sealed class RasterPagePaginator : DocumentPaginator
{
    private readonly DocumentPaginator _source;
    private readonly double _dpi;
    private readonly Brush _background;
    private readonly int _maxCachedPages;

    private readonly Dictionary<int, ImageSource> _cache = new();
    private Size _pageSize;

    /// <param name="source">源分页器（已完成分页）</param>
    /// <param name="dpi">渲染分辨率（纸面 DPI，默认 300）</param>
    /// <param name="background">页面底色（打印面向白纸，应传白色）</param>
    public RasterPagePaginator(DocumentPaginator source, double dpi, Brush background)
    {
        _source = source;
        _dpi = dpi > 0 ? dpi : 300;
        _background = background;
        _pageSize = source.PageSize;
        _maxCachedPages = 3; // 打印子系统可能回取同一页，缓存少量即可
    }

    public override bool IsPageCountValid => _source.IsPageCountValid;

    public override int PageCount => _source.PageCount;

    public override Size PageSize
    {
        get => _pageSize;
        set
        {
            _pageSize = value;
            _source.PageSize = value;
        }
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
            return DocumentPage.Missing;

        if (!_cache.TryGetValue(pageNumber, out var image) || image == null)
        {
            var sourcePage = _source.GetPage(pageNumber);
            if (sourcePage == null) return DocumentPage.Missing;

            image = RasterizePage(sourcePage.Visual, _pageSize, _dpi, _background);

            if (_cache.Count >= _maxCachedPages) _cache.Clear();
            _cache[pageNumber] = image;
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(image, new Rect(new Point(0, 0), _pageSize));

        var box = new Rect(new Point(0, 0), _pageSize);
        return new DocumentPage(visual, _pageSize, box, box);
    }

    /// <summary>把一页渲染为位图，并先铺一层不透明底色（避免透明区域印成黑色）。</summary>
    private static ImageSource RasterizePage(Visual pageVisual, Size pageSize, double dpi, Brush background)
    {
        double scale = dpi / 96.0;
        int pixelWidth = Math.Max(1, (int)Math.Round(pageSize.Width * scale));
        int pixelHeight = Math.Max(1, (int)Math.Round(pageSize.Height * scale));

        var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);

        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(background, null, new Rect(new Point(0, 0), pageSize));
        rtb.Render(bg);
        rtb.Render(pageVisual);
        rtb.Freeze();

        return rtb;
    }
}
