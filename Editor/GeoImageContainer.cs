using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.Services;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 可缩放的几何图形容器：支持手动拖拽缩放和双击重新编辑
/// </summary>
public class GeoImageContainer : Border
{
    private readonly Image _image;
    private DrawingImage _drawing;
    private double _currentWidth;
    private double _currentHeight;
    private bool _isResizing;
    private Point _resizeStart;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    // 缩放模式：右下角=同时调宽高，右边=只调宽，下边=只调高
    private ResizeMode _resizeMode;
    // 拖动位置模式：鼠标不在边缘时拖动图片到文档内其他位置
    private bool _isDragging;
    private Point _dragStart;
    private bool _dragStarted;

    /// <summary>拖放数据格式名（传递 SerializedEditData）</summary>
    public const string DragFormat = "MathPaperGenerator.GeoImageContainer";

    /// <summary>剪贴板数据格式名（用于复制/粘贴 SerializedEditData）</summary>
    public const string GeoClipboardFormat = "MathPaperGenerator.GeoImageClipboard";

    private enum ResizeMode { None, Width, Height, Both }

    private GeometryEditData? _editData;

    /// <summary>
    /// 存储几何编辑器的数据，用于双击重新编辑。
    /// 标记为 Hidden + ShouldSerialize：阻止 XamlWriter.Save 序列化此属性，
    /// 避免其中 List<GeoObject> 导致序列化失败。
    /// 工程文件保存/加载由 ProjectService 单独用 JSON 处理。
    /// 设置时同步更新 SerializedEditData 和 Tag，使复制粘贴能传递数据。
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [System.Xml.Serialization.XmlIgnore]
    public GeometryEditData? EditData
    {
        get => _editData;
        set
        {
            _editData = value;
            try
            {
                _serializedEditData = value != null
                    ? JsonSerializer.Serialize(value, GeometryEditData.JsonOptions)
                    : null;
            }
            catch { _serializedEditData = null; }
            // 同步到 Tag（依赖属性，可被 XamlWriter.Save 序列化）
            Tag = _serializedEditData;
        }
    }

    /// <summary>
    /// 阻止 XamlWriter.Save 序列化 EditData（必须是 public 才被识别）。
    /// </summary>
    public bool ShouldSerializeEditData() => false;

    private string? _serializedEditData;

    /// <summary>
    /// EditData 的 JSON 序列化字符串。
    /// 同步到 Tag 依赖属性（可被 XamlWriter.Save 序列化），使复制粘贴能传递几何编辑数据。
    /// 粘贴后通过 RestoreAfterPaste() 从 Tag 恢复 EditData 和 Drawing。
    /// </summary>
    public string? SerializedEditData
    {
        get => _serializedEditData;
        set
        {
            _serializedEditData = value;
            // 同步到 Tag（依赖属性，可被 XamlWriter.Save 序列化）
            Tag = value;
            // 如果 EditData 为 null 且 SerializedEditData 不为空，尝试反序列化
            if (_editData == null && !string.IsNullOrEmpty(value))
            {
                try { _editData = JsonSerializer.Deserialize<GeometryEditData>(value, GeometryEditData.JsonOptions); }
                catch { }
            }
        }
    }

    /// <summary>编辑请求的订阅者（用显式委托字段保存，避免依赖编译器生成的事件字段名）。</summary>
    private Action<GeoImageContainer>? _requestEdit;

    /// <summary>
    /// 双击编辑事件。
    /// 使用显式 add/remove，使 <see cref="Detach"/> 能整体清空订阅、
    /// <see cref="HasEditHandler"/> 能判断是否已订阅，无需反射访问私有字段。
    /// </summary>
    public event Action<GeoImageContainer>? RequestEdit
    {
        add => _requestEdit += value;
        remove => _requestEdit -= value;
    }

    /// <summary>当前是否已订阅编辑事件（粘贴/撤销后用于判断是否需要重连）。</summary>
    public bool HasEditHandler => _requestEdit != null;

    /// <summary>触发编辑请求（双击或右键菜单"编辑图形"）。</summary>
    private void RaiseRequestEdit() => _requestEdit?.Invoke(this);

    /// <summary>
    /// 保存的 ContextMenu（Detach 时清除，RestoreForCopy 时恢复）
    /// </summary>
    private ContextMenu? _savedContextMenu;

    /// <summary>保存的 Image.Source（Detach 时清除，RestoreForCopy 时恢复）</summary>
    private ImageSource? _savedImageSource;

    /// <summary>
    /// 解除事件订阅、ContextMenu、Image.Source（用于删除/剪切/复制前，使 XamlWriter.Save 能成功序列化）。
    /// - lambda 闭包（事件 + ContextMenu）无法序列化
    /// - DrawingImage（Image.Source）可能无法序列化或导致粘贴出重复图片
    /// 保留 SerializedEditData（string）作为唯一数据载体，粘贴后用它恢复 Drawing。
    /// </summary>
    public void Detach()
    {
        // 清空所有订阅（lambda 闭包会导致 XamlWriter.Save 失败）
        _requestEdit = null;

        // 保存并清除 ContextMenu（含 lambda 闭包，会导致 XamlWriter.Save 失败）
        _savedContextMenu = ContextMenu;
        ContextMenu = null;

        // 保存并清除 Image.Source（DrawingImage 可能无法序列化，且会导致粘贴重复图片）
        _savedImageSource = _image.Source;
        _image.Source = null;
    }

    /// <summary>
    /// Copy 后恢复 ContextMenu 和 Image.Source（Detach 清除了它们）。
    /// </summary>
    public void RestoreForCopy()
    {
        if (_savedContextMenu != null && ContextMenu == null)
            ContextMenu = _savedContextMenu;
        _savedContextMenu = null;

        if (_savedImageSource != null && _image.Source == null)
            _image.Source = _savedImageSource;
        _savedImageSource = null;
    }

    /// <summary>
    /// 确保有 ContextMenu（粘贴后容器可能丢失 ContextMenu）。
    /// 如果 ContextMenu 为 null，重新创建。
    /// </summary>
    public void EnsureContextMenu()
    {
        if (ContextMenu != null) return;
        CreateContextMenu();
    }

    /// <summary>创建右键菜单（可重复调用）</summary>
    private void CreateContextMenu()
    {
        var menu = new ContextMenu();
        var miEdit = new MenuItem { Header = "编辑图形(_E)", InputGestureText = "双击" };
        miEdit.Click += (s, e) => RaiseRequestEdit();
        menu.Items.Add(miEdit);
        menu.Items.Add(new Separator());

        var miCopy = new MenuItem { Header = "复制(_C)", InputGestureText = "Ctrl+C" };
        miCopy.Click += (s, e) => ManualCopy();
        var miCut = new MenuItem { Header = "剪切(_T)", InputGestureText = "Ctrl+X" };
        miCut.Click += (s, e) => ManualCut();
        menu.Items.Add(miCopy);
        menu.Items.Add(miCut);
        menu.Items.Add(new Separator());

        var miNextPage = new MenuItem { Header = "置于下一页(_N)" };
        miNextPage.Click += (s, e) => MoveToNextPage();
        menu.Items.Add(miNextPage);
        menu.Items.Add(new Separator());

        var miDelete = new MenuItem { Header = "删除(_D)", InputGestureText = "Delete" };
        miDelete.Click += (s, e) => DeleteFromDocument();
        menu.Items.Add(miDelete);
        ContextMenu = menu;
    }

    /// <summary>
    /// 恢复内部 _image 作为 Child。
    /// XamlReader.Parse 加载工程文件时，可能用 XAML 中的空 Image 替换了构造函数创建的 _image，
    /// 导致后续 Drawing 属性设置（_image.Source = value）无法更新显示。
    /// 此方法确保 _image 是当前 Child。
    /// </summary>
    public void EnsureInternalImage()
    {
        if (!ReferenceEquals(Child, _image))
            Child = _image;
    }

    /// <summary>
    /// 粘贴后恢复：从 Tag/SerializedEditData 恢复 EditData 和 DrawingImage。
    /// 复制前 Detach 清除了 Image.Source，粘贴后容器的 Tag（依赖属性）保留了 JSON 数据。
    /// 此方法检测 Image.Source 为空时，从 Tag 恢复 SerializedEditData，再重新渲染 Drawing。
    /// </summary>
    public void RestoreAfterPaste()
    {
        EnsureInternalImage();

        // 如果 Image.Source 已存在则不需要恢复
        if (_image.Source != null) return;

        // 粘贴后 SerializedEditData 可能为 null，从 Tag（依赖属性，被 XamlWriter.Save 序列化）恢复
        if (string.IsNullOrEmpty(_serializedEditData) && Tag is string tagStr)
        {
            _serializedEditData = tagStr;
        }

        // 尝试从 SerializedEditData 恢复 EditData
        if (_editData == null && !string.IsNullOrEmpty(_serializedEditData))
        {
            try { _editData = JsonSerializer.Deserialize<GeometryEditData>(_serializedEditData, GeometryEditData.JsonOptions); }
            catch { }
        }

        // 用 EditData 重新渲染 Drawing
        if (_editData != null)
        {
            try { ReRenderFromEditData(_editData); }
            catch { }
        }
    }

    /// <summary>用 EditData 重新渲染几何图片（与 ProjectService.ReRenderGeoContainer 共用 GeoRenderHelper）</summary>
    private void ReRenderFromEditData(GeometryEditData ed)
    {
        Drawing = GeoRenderHelper.Render(ed, null, 700, 500);
    }

    /// <summary>选中所在此容器（用于右键菜单复制/剪切前选中）</summary>
    public void SelectThisContainer()
    {
        var rtb = GetParentRichTextBox();
        if (rtb == null) return;

        // 确保 RichTextBox 有焦点（否则 Selection.Select 和 Copy 命令不工作）
        Keyboard.Focus(rtb);
        rtb.Focus();

        // 向上找 InlineUIContainer
        var uic = FindParentInlineUIContainer();
        if (uic != null)
            rtb.Selection.Select(uic.ContentStart, uic.ContentEnd);
    }

    /// <summary>向上查找包含此容器的 InlineUIContainer（用逻辑树，不用视觉树）</summary>
    private InlineUIContainer? FindParentInlineUIContainer()
    {
        DependencyObject? cur = this;
        while (cur != null)
        {
            if (cur is InlineUIContainer uic) return uic;
            cur = LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    /// <summary>
    /// 手动复制此容器到剪贴板（不依赖 rtb.Copy 命令路由）。
    /// 把 SerializedEditData JSON 用 #geodata{...} 标记包裹，作为纯文本放入剪贴板。
    /// 粘贴时 RichTextBoxEx 检测标记并用 CreateFromJson 重建容器。
    /// 完全不修改原容器，不依赖 WPF XAML 序列化。
    /// </summary>
    public void ManualCopy()
    {
        var rtb = GetParentRichTextBox();
        if (rtb == null) return;

        var uic = FindParentInlineUIContainer();
        if (uic == null) return;

        // 选中容器（视觉反馈）
        Keyboard.Focus(rtb);
        rtb.Focus();
        rtb.Selection.Select(uic.ContentStart, uic.ContentEnd);

        try
        {
            var json = _serializedEditData;
            if (string.IsNullOrEmpty(json)) return;

            // 用 #geodata{JSON} 标记文本放入剪贴板
            var markedText = "#geodata{" + json + "}";
            Clipboard.SetData(DataFormats.Text, markedText);
        }
        catch { }
    }

    /// <summary>
    /// 手动剪切此容器到剪贴板（不依赖 rtb.Cut 命令路由）。
    /// 用 #geodata{...} 标记文本放入剪贴板后删除原容器。
    /// </summary>
    public void ManualCut()
    {
        var rtb = GetParentRichTextBox();
        if (rtb == null) return;

        var uic = FindParentInlineUIContainer();
        if (uic == null) return;

        // 选中容器（视觉反馈）
        Keyboard.Focus(rtb);
        rtb.Focus();
        rtb.Selection.Select(uic.ContentStart, uic.ContentEnd);

        try
        {
            var json = _serializedEditData;
            if (string.IsNullOrEmpty(json)) return;

            var markedText = "#geodata{" + json + "}";
            Clipboard.SetData(DataFormats.Text, markedText);

            // 从文档中只删除 InlineUIContainer（保留段落和其他文字）
            RemoveContainerOnly();
        }
        catch { }
    }

    /// <summary>
    /// 只从文档中删除此容器的 InlineUIContainer，保留所在段落和其他内容。
    /// </summary>
    private void RemoveContainerOnly()
    {
        var uic = FindParentInlineUIContainer();
        if (uic?.Parent is Paragraph para)
            para.Inlines.Remove(uic);
    }

    /// <summary>
    /// 从 JSON 创建新的 GeoImageContainer（用于粘贴）。
    /// 创建容器并设置数据，但不立即渲染——渲染延迟到 Dispatcher Idle 时执行，
    /// 避免大量粘贴时同步调用 Measure/Arrange/UpdateLayout 阻塞主线程导致闪退。
    /// </summary>
    public static GeoImageContainer? CreateFromJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            var ed = JsonSerializer.Deserialize<GeometryEditData>(json, GeometryEditData.JsonOptions);
            if (ed == null) return null;

            var container = new GeoImageContainer();
            container.EditData = ed;
            container.SerializedEditData = json;
            // 延迟渲染：避免大量粘贴时同步 Measure/Arrange 阻塞主线程
            container.ScheduleDeferredRender();
            return container;
        }
        catch { return null; }
    }

    /// <summary>是否已计划延迟渲染（避免重复调度）</summary>
    private bool _deferredRenderScheduled;

    /// <summary>
    /// 在 Dispatcher Idle 时异步渲染 Drawing。
    /// 用于粘贴场景：先创建容器插入文档，渲染在 UI 空闲时批量执行。
    /// </summary>
    private void ScheduleDeferredRender()
    {
        if (_deferredRenderScheduled) return;
        _deferredRenderScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _deferredRenderScheduled = false;
            if (_editData != null && _image.Source == null)
            {
                try { ReRenderFromEditData(_editData); }
                catch { }
            }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>ReRenderFromEditData 的公开包装（用于粘贴后渲染）</summary>
    public void ReRenderFromEditDataPublic(GeometryEditData ed) => ReRenderFromEditData(ed);

    /// <summary>向上查找父级 RichTextBox（用逻辑树）</summary>
    private RichTextBox? GetParentRichTextBox()
    {
        DependencyObject? cur = this;
        while (cur != null)
        {
            if (cur is RichTextBox rtb) return rtb;
            cur = LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }

    /// <summary>
    /// Drawing 属性：设置时同步到内部 Image.Source。
    /// 标记为 Hidden + ShouldSerialize 避免序列化时与 Image.Source 重复输出。
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [System.Xml.Serialization.XmlIgnore]
    public DrawingImage Drawing
    {
        get => _drawing;
        set
        {
            _drawing = value;
            _image.Source = value;
            // 按 GeometryCanvas.GetDisplaySize 的统一规则设置显示尺寸。
            // 导出端会用同一规则反推"字号/线宽补偿系数"，两处必须共用同一规则，
            // 否则就会出现"图画得越大、点标越小"。
            if (value?.Drawing != null)
            {
                var b = value.Drawing.Bounds;
                if (b.Width > 0 && b.Height > 0)
                {
                    var (width, height) = GeometryCanvas.GetDisplaySize(b.Width, b.Height);
                    _currentWidth = width;
                    _currentHeight = height;
                    _image.Width = width;
                    _image.Height = height;
                }
            }
        }
    }

    /// <summary>阻止 Drawing 属性被 XamlWriter.Save 序列化（Image.Source 已保存）</summary>
    public bool ShouldSerializeDrawing() => false;

    public GeoImageContainer()
    {
        _drawing = new DrawingImage();
        _currentWidth = 250;
        _currentHeight = 160;

        _image = new Image
        {
            Stretch = Stretch.Fill,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Width = 250,
            Height = 160,
        };

        Background = new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x9A, 0xCC));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x9A, 0xCC));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        Padding = new Thickness(2);
        Cursor = Cursors.Hand;
        Child = _image;

        // 右键菜单（Word 风格）
        CreateContextMenu();

        // 双击重新编辑
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
    }

    /// <summary>
    /// 将此图片置于下一页（在图片段落上设置BreakPageBefore）
    /// </summary>
    private void MoveToNextPage()
    {
        var para = FindAncestorParagraph();
        if (para != null)
            para.BreakPageBefore = true;
    }

    /// <summary>
    /// 从文档中删除此图片
    /// </summary>
    private void DeleteFromDocument()
    {
        var para = FindAncestorParagraph();
        if (para?.Parent is FlowDocument doc)
            doc.Blocks.Remove(para);
    }

    /// <summary>
    /// 向上查找包含此容器的 Paragraph。
    /// 父级链：GeoImageContainer → InlineUIContainer → Paragraph
    /// InlineUIContainer 不是 FrameworkElement，需用 LogicalTreeHelper 获取父级。
    /// </summary>
    private Paragraph? FindAncestorParagraph()
    {
        DependencyObject? cur = this;
        while (cur != null)
        {
            if (cur is Paragraph p) return p;
            cur = cur is ContentElement ce
                ? LogicalTreeHelper.GetParent(ce)
                : VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            // 双击进入编辑
            RaiseRequestEdit();
            e.Handled = true;
            return;
        }

        // 单击：检查缩放区域
        var pos = e.GetPosition(this);
        double rightEdge = ActualWidth;
        double bottomEdge = ActualHeight;
        double handleSize = 12; // 缩放手柄区域大小

        bool onRight = pos.X > rightEdge - handleSize;
        bool onBottom = pos.Y > bottomEdge - handleSize;

        if (onRight && onBottom)
        {
            _resizeMode = ResizeMode.Both;
        }
        else if (onRight)
        {
            _resizeMode = ResizeMode.Width;
        }
        else if (onBottom)
        {
            _resizeMode = ResizeMode.Height;
        }
        else
        {
            _resizeMode = ResizeMode.None;
        }

        if (_resizeMode != ResizeMode.None)
        {
            // 边缘：开始缩放 - 记录起始值（基于起始值计算，不累积）
            _isResizing = true;
            _resizeStart = pos;
            _resizeStartWidth = _image.Width > 0 ? _image.Width : _currentWidth;
            _resizeStartHeight = _image.Height > 0 ? _image.Height : _currentHeight;
            CaptureMouse();
            e.Handled = true;
        }
        else
        {
            // 非边缘：准备拖动位置
            _isDragging = true;
            _dragStarted = false;
            var rtb = GetParentRichTextBox();
            _dragStart = e.GetPosition(rtb ?? (IInputElement)this);
            CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            var pos = e.GetPosition(this);

            if (_isResizing)
            {
                // 缩放模式：基于起始值+偏移量计算新尺寸（不累积，避免误差和NaN）
                double dx = pos.X - _resizeStart.X;
                double dy = pos.Y - _resizeStart.Y;

                if (_resizeMode == ResizeMode.Both || _resizeMode == ResizeMode.Width)
                {
                    double newWidth = _resizeStartWidth + dx;
                    newWidth = Math.Max(60, Math.Min(newWidth, 1000));
                    if (IsValid(newWidth))
                    {
                        _image.Width = newWidth;
                        _currentWidth = newWidth;
                    }
                }

                if (_resizeMode == ResizeMode.Both || _resizeMode == ResizeMode.Height)
                {
                    double newHeight = _resizeStartHeight + dy;
                    newHeight = Math.Max(40, Math.Min(newHeight, 1000));
                    if (IsValid(newHeight))
                    {
                        _image.Height = newHeight;
                        _currentHeight = newHeight;
                    }
                }
            }
            else if (_isDragging)
            {
                // 拖动位置模式：移动光标到鼠标位置，显示插入点
                var rtb = GetParentRichTextBox();
                if (rtb != null)
                {
                    var mousePos = e.GetPosition(rtb);
                    double dist = Math.Sqrt(
                        Math.Pow(mousePos.X - _dragStart.X, 2) +
                        Math.Pow(mousePos.Y - _dragStart.Y, 2));

                    if (dist > 3)
                    {
                        _dragStarted = true;
                    }

                    if (_dragStarted)
                    {
                        // 移动光标到鼠标所在位置，让用户看到图片将插入的位置
                        var targetPos = rtb.GetPositionFromPoint(mousePos, true);
                        if (targetPos != null)
                        {
                            rtb.CaretPosition = targetPos;
                        }
                    }
                }
            }
            else
            {
                // 更新光标提示
                double rightEdge = ActualWidth;
                double bottomEdge = ActualHeight;
                double handleSize = 12;
                bool onRight = pos.X > rightEdge - handleSize;
                bool onBottom = pos.Y > bottomEdge - handleSize;

                if (onRight && onBottom)
                    Cursor = Cursors.SizeNWSE;
                else if (onRight)
                    Cursor = Cursors.SizeWE;
                else if (onBottom)
                    Cursor = Cursors.SizeNS;
                else
                    Cursor = Cursors.SizeAll;
            }
        }
        catch
        {
            _isResizing = false;
            _isDragging = false;
            _dragStarted = false;
            _resizeMode = ResizeMode.None;
            ReleaseMouseCapture();
        }
    }

    private static bool IsValid(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v > 0;

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isResizing)
        {
            _isResizing = false;
            _resizeMode = ResizeMode.None;
            ReleaseMouseCapture();
            return;
        }

        if (_isDragging)
        {
            bool wasDragStarted = _dragStarted;
            _isDragging = false;
            _dragStarted = false;
            ReleaseMouseCapture();

            if (wasDragStarted)
            {
                // 拖动完成：将图片移动到当前光标位置
                MoveToCaretPosition();
            }
        }
    }

    /// <summary>
    /// 将此容器移动到当前光标位置（拖动完成后调用）。
    /// 用 JSON 创建新容器插入目标位置，再删除旧容器。
    /// 不复用原容器实例——WPF 不允许一个元素有多个逻辑父级，复用会导致闪退。
    /// </summary>
    private void MoveToCaretPosition()
    {
        var rtb = GetParentRichTextBox();
        if (rtb == null) return;

        var oldUic = FindParentInlineUIContainer();
        if (oldUic == null) return;

        if (string.IsNullOrEmpty(_serializedEditData))
        {
            // 没有可用的几何数据就无法重建到新位置。过去这里完全静默，
            // 表现为"拖动后图形没动"，用户无从判断原因。
            AppLog.Warn("拖动几何图失败：该图形没有可用的编辑数据");
            MainWindow.NotifyStatus("移动图形失败：该图形缺少可重建的数据，请双击图形重新编辑");
            return;
        }

        var targetPos = rtb.CaretPosition;
        if (targetPos == null) return;

        try
        {
            rtb.Focus();

            // 1. 用 JSON 创建新容器（避免复用原容器导致多父级异常）
            var newContainer = CreateFromJson(_serializedEditData);
            if (newContainer == null)
            {
                AppLog.Warn($"拖动几何图失败：无法从已保存数据重建图形（数据长度 {_serializedEditData.Length}）");
                MainWindow.NotifyStatus("移动图形失败：图形数据无法解析");
                return;
            }

            newContainer.RequestEdit += (c) =>
            {
                if (Application.Current.MainWindow is MainWindow mw)
                    mw.HandleGeoEditRequest(c);
            };

            // 2. 先在目标位置插入新容器
            InlineUIContainer newUic;
            var para = targetPos.Paragraph;
            if (para != null)
            {
                newUic = new InlineUIContainer(newContainer, targetPos);
                new Run(" ", newUic.ContentEnd);
            }
            else
            {
                var newPara = new Paragraph();
                newUic = new InlineUIContainer(newContainer);
                newPara.Inlines.Add(newUic);
                newPara.Inlines.Add(new Run(" "));
                rtb.Document.Blocks.Add(newPara);
            }

            // 3. 删除旧容器（只删除 InlineUIContainer，保留段落和其他文字）
            if (oldUic.Parent is Paragraph oldPara)
                oldPara.Inlines.Remove(oldUic);

            rtb.CaretPosition = newUic.ContentEnd;
        }
        catch (Exception ex)
        {
            // 过去是静默失败：拖动几何图后它"留在原处"，用户不知道发生了什么。
            AppLog.Warn("拖动几何图到新位置失败，图形留在原处", ex);
            MainWindow.NotifyStatus($"移动图形失败：{ex.Message}");
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_isResizing)
        {
            _isResizing = false;
            _resizeMode = ResizeMode.None;
            ReleaseMouseCapture();
        }
        // 拖动不在 MouseLeave 时取消（DragDrop.DoDragDrop 会接管）
    }
}


/// <summary>
/// 用于在FlowDocument中承载GeoImageContainer的Inline容器
/// </summary>
public class GeoImageRun : InlineUIContainer
{
    // 用 as 而非强制转换：XAML 反序列化出的结构可能异常（Child 为 null 或类型不符），
    // 直接强制转换会抛 InvalidCastException。
    public GeoImageContainer? Container => Child as GeoImageContainer;

    public GeoImageContainer? GeoContainer => Container;

    /// <summary>无参构造函数（XamlReader.Parse 需要）</summary>
    public GeoImageRun() : base() { }

    public GeoImageRun(GeoImageContainer container, TextPointer insertionPosition)
        : base(container, insertionPosition)
    {
    }
}
