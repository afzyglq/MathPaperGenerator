using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using Microsoft.Win32;
using MathPaperGenerator.Editor;
using MathPaperGenerator.GeometryEditor;
using MathPaperGenerator.Services;

namespace MathPaperGenerator;

public partial class MainWindow : Window
{
    private double _zoom = 1.0;

    /// <summary>当前工程文件路径（已保存过的工程）。为 null 表示尚未保存过。</summary>
    private string? _currentProjectPath;

    /// <summary>文档是否有未保存的修改。初始文档视为已保存状态。</summary>
    private bool _isDirty;

    /// <summary>标记文档为已修改（脏）。编辑器任何内容变化都会调用。</summary>
    private void MarkDirty()
    {
        _isDirty = true;
        UpdateTitle();
    }

    /// <summary>标记文档为已保存状态（清除脏标记）。</summary>
    private void MarkClean()
    {
        _isDirty = false;
        UpdateTitle();
    }

    /// <summary>更新窗口标题，显示工程名和修改标记（*表示未保存）。</summary>
    private void UpdateTitle()
    {
        string projectName = string.IsNullOrEmpty(_currentProjectPath)
            ? "未命名"
            : System.IO.Path.GetFileNameWithoutExtension(_currentProjectPath);
        Title = $"{projectName}{(_isDirty ? "*" : "")} - 数学试卷生成工具";
    }

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 用持久化的开关状态初始化"帮助 - 日志 - 记录调试日志"的勾选态
        MenuItemDebugLog.IsChecked = AppLog.Enabled;

        // 初始化文档 - 添加标题
        var doc = MainEditor.Document;
        doc.PageWidth = 800;
        
        var titlePara = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 20),
        };
        titlePara.Inlines.Add(new Run("数学试卷")
        {
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            Foreground = FindResource("PaperTextBrush") as Brush,
        });
        doc.Blocks.Add(titlePara);

        var infoPara = new Paragraph
        {
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 30),
        };
        infoPara.Inlines.Add(new Run("姓名：__________  班级：__________  得分：__________")
        {
            FontSize = 14,
            Foreground = FindResource("PaperTextBrush") as Brush,
        });
        doc.Blocks.Add(infoPara);

        // 初始提示段落
        var hintPara = new Paragraph();
        hintPara.Inlines.Add(new Run("提示：输入 ")
        {
            Foreground = FindResource("TextMutedBrush") as Brush,
            FontSize = 13,
        });
        hintPara.Inlines.Add(new Run("$x^2 + y^2 = r^2$")
        {
            Foreground = FindResource("FormulaBrush") as Brush,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
        });
        hintPara.Inlines.Add(new Run(" 后再输入 $ 即可渲染公式。点击公式可查看/编辑代码。")
        {
            Foreground = FindResource("TextMutedBrush") as Brush,
            FontSize = 13,
        });
        doc.Blocks.Add(hintPara);

        doc.Blocks.Add(new Paragraph(new Run("")));

        // 初始文档视为已保存状态，但加载完后需要重新挂载 TextChanged 监听。
        // Loaded 阶段先标记为 clean（避免下方 UpdateStatus 触发 TextChanged 时误标记为脏）。
        MarkClean();

        UpdateStatus("就绪");
    }

    /// <summary>编辑器内容变化时标记文档为已修改</summary>
    private void MainEditor_TextChanged(object? sender, TextChangedEventArgs e)
    {
        // 文档加载阶段会产生多次 TextChanged，此时 _suppressDirty=true 跳过标记。
        // 但 MarkClean 会将 _isDirty 置 false，后续真实修改会重新标记为脏。
        MarkDirty();
    }

    /// <summary>
    /// 关闭窗口前检查文档是否有未保存修改，类似 Word 弹出"是否保存"对话框。
    /// </summary>
    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isDirty) return;

        var result = MessageBox.Show(this,
            "文档已修改，是否保存工程文件？",
            "数学试卷生成工具",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Yes);

        switch (result)
        {
            case MessageBoxResult.Yes:
                if (!SaveProjectWithPromptIfNeeded())
                {
                    // 用户取消了保存对话框，取消关闭
                    e.Cancel = true;
                }
                break;
            case MessageBoxResult.No:
                // 不保存，直接关闭
                break;
            case MessageBoxResult.Cancel:
                e.Cancel = true;
                break;
        }
    }

    /// <summary>
    /// 保存工程文件。若已有路径则直接覆盖保存；否则弹出"另存为"对话框。
    /// 返回 true 表示已成功保存（或用户选择保存并完成），false 表示用户取消了保存对话框。
    /// </summary>
    private bool SaveProjectWithPromptIfNeeded()
    {
        // 已有路径：直接覆盖保存
        if (!string.IsNullOrEmpty(_currentProjectPath))
        {
            try
            {
                ProjectService.Save(_currentProjectPath, MainEditor);
                MarkClean();
                UpdateStatus($"已保存工程文件: {_currentProjectPath}");
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        // 没有路径：弹出"另存为"对话框
        var dlg = new SaveFileDialog
        {
            Filter = ProjectService.SaveFilter,
            Title = "保存为工程文件",
            FileName = ProjectService.DefaultFileName
        };
        if (dlg.ShowDialog() != true)
            return false;

        try
        {
            ProjectService.Save(dlg.FileName, MainEditor);
            _currentProjectPath = dlg.FileName;
            MarkClean();
            UpdateStatus($"已保存工程文件: {dlg.FileName}");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>
    /// 加载工程文件（供 App.xaml.cs 命令行参数调用，以及双击 .mtg 文件打开）。
    /// 会先清空当前文档再加载。
    /// </summary>
    public void LoadProjectFile(string filePath)
    {
        try
        {
            ProjectService.Load(filePath, MainEditor);
            _currentProjectPath = filePath;
            // 加载过程中 TextChanged 会被触发并标记为脏，加载完成后重置为 clean
            MarkClean();
            UpdateStatus($"已打开工程文件: {filePath}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateStatus(string text)
    {
        StatusText.Text = text;

        // 清除上一次可能残留的警示色：常规状态消息应恢复主题默认前景色
        StatusText.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>
    /// 在状态栏显示一行警示信息。
    ///
    /// <para>供子控件在"操作没成功但没崩溃"时调用（例如粘贴时几何数据解析失败被丢弃）——
    /// 这类情况过去是完全静默的，用户只看到结果缺失却毫无线索。</para>
    ///
    /// <para>刻意不弹窗：粘贴、拖动都是高频操作，弹窗会严重打扰。
    /// 下一条常规状态消息会覆盖这里的内容。</para>
    /// </summary>
    public void ShowTransientStatus(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowTransientStatus(message));
            return;
        }

        StatusText.Text = message;
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47));
    }

    /// <summary>静态入口：解析当前主窗口后推送状态栏提示；窗口不存在时静默忽略。</summary>
    public static void NotifyStatus(string message)
    {
        if (Application.Current?.MainWindow is MainWindow window)
            window.ShowTransientStatus(message);
    }

    /// <summary>光标位置变化时更新状态栏的行列显示</summary>
    private void MainEditor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        var caret = MainEditor.CaretPosition;
        if (caret == null) return;

        // 行号：光标所在段落是文档第几个块（从1开始）
        int line = 1;
        var para = caret.Paragraph;
        if (para != null)
        {
            line = 1;
            var ptr = MainEditor.Document.ContentStart;
            while (ptr != null)
            {
                var p = ptr.Paragraph;
                if (p != null && p == para) break;
                line++;
                ptr = ptr.GetNextContextPosition(LogicalDirection.Forward);
                if (ptr == null || ptr.CompareTo(MainEditor.Document.ContentEnd) >= 0) break;
            }
            if (ptr == null) line = 1; // 未找到则回退
        }

        // 列号：光标在当前段落中的字符偏移（从1开始）
        int column = 1;
        if (para != null)
        {
            var range = new TextRange(para.ContentStart, caret);
            column = range.Text.Length + 1;
        }

        CursorPos.Text = $"行 {line}, 列 {column}";
    }

    private void UpdateZoomText()
    {
        ZoomText.Text = $"{_zoom * 100:F0}%";
        var scale = new ScaleTransform(_zoom, _zoom);
        MainEditor.LayoutTransform = scale;
    }

    // ===== 菜单事件 =====

    /// <summary>
    /// 检查文档是否有未保存修改，弹出 Word 风格的"是否保存"对话框。
    /// 返回 true 表示可以继续操作（已保存/选择不保存），false 表示用户取消了操作。
    /// </summary>
    private bool CheckSaveBeforeDiscard(string actionName)
    {
        if (!_isDirty) return true;

        var result = MessageBox.Show(this,
            "文档已修改，是否保存工程文件？",
            actionName,
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Yes);

        switch (result)
        {
            case MessageBoxResult.Yes:
                return SaveProjectWithPromptIfNeeded();
            case MessageBoxResult.No:
                return true; // 不保存，继续操作
            case MessageBoxResult.Cancel:
            default:
                return false;
        }
    }

    private void MenuItem_New(object sender, RoutedEventArgs e)
    {
        if (!CheckSaveBeforeDiscard("新建")) return;

        MainEditor.Document = new FlowDocument();
        _currentProjectPath = null;
        MainWindow_Loaded(sender, e);
    }

    private void MenuItem_Open(object sender, RoutedEventArgs e)
    {
        if (!CheckSaveBeforeDiscard("打开")) return;

        var dlg = new OpenFileDialog
        {
            Filter = "XAML文档|*.xaml|所有文件|*.*",
            Title = "打开文档"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                MainEditor.LoadDocument(dlg.FileName);
                _currentProjectPath = null; // .xaml 不算工程文件，重置路径
                MarkClean();
                UpdateStatus($"已打开: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"打开失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void MenuItem_Save(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "XAML文档|*.xaml|所有文件|*.*",
            Title = "保存文档",
            FileName = "数学试卷.xaml"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                MainEditor.SaveDocument(dlg.FileName);
                MarkClean();
                UpdateStatus($"已保存: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    /// <summary>保存为工程文件（.mtg），完整保留文档+几何编辑数据，可重新打开继续编辑</summary>
    private void MenuItem_SaveProject(object sender, RoutedEventArgs e)
    {
        // 已有路径：直接覆盖保存；否则弹出"另存为"
        if (!string.IsNullOrEmpty(_currentProjectPath))
        {
            try
            {
                ProjectService.Save(_currentProjectPath, MainEditor);
                MarkClean();
                UpdateStatus($"已保存工程文件: {_currentProjectPath}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }

        // 弹出"另存为"对话框
        var dlg = new SaveFileDialog
        {
            Filter = ProjectService.SaveFilter,
            Title = "保存为工程文件",
            FileName = ProjectService.DefaultFileName
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                ProjectService.Save(dlg.FileName, MainEditor);
                _currentProjectPath = dlg.FileName;
                MarkClean();
                UpdateStatus($"已保存工程文件: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    /// <summary>打开工程文件（.mtg；也接受历史的 .mpg），恢复完整文档+几何编辑数据</summary>
    private void MenuItem_OpenProject(object sender, RoutedEventArgs e)
    {
        if (!CheckSaveBeforeDiscard("打开工程")) return;

        var dlg = new OpenFileDialog
        {
            Filter = ProjectService.OpenFilter,
            Title = "打开工程文件"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                ProjectService.Load(dlg.FileName, MainEditor);
                _currentProjectPath = dlg.FileName;
                MarkClean();
                UpdateStatus($"已打开工程文件: {dlg.FileName}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"打开失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void MenuItem_ExportImage(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "PNG图像|*.png",
            Title = "导出为图片",
            FileName = "数学试卷.png"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                // 隐藏光标和公式框背景
                bool wasFocused = MainEditor.IsKeyboardFocused;
                Keyboard.ClearFocus();
                bool wasReadOnly = MainEditor.IsReadOnly;
                MainEditor.IsReadOnly = true;

                try
                {
                    // 公式框半透明底、几何图蓝框、光标等编辑态装饰，
                    // 由 PngExporter 内部的 DocumentRenderScope 统一摘除并在结束时还原，
                    // 这里不再手工处理。
                    int pages = PngExporter.ExportPaged(MainEditor, dlg.FileName);
                    UpdateStatus(pages > 1
                        ? $"已导出 {pages} 张图片：{System.IO.Path.GetFileNameWithoutExtension(dlg.FileName)}_第1页.png 起"
                        : $"已导出: {dlg.FileName}");
                }
                finally
                {
                    MainEditor.IsReadOnly = wasReadOnly;
                    if (wasFocused) MainEditor.Focus();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }



    /// <summary>
    /// 导出为 PDF。
    ///
    /// <para>事件处理器声明为 <c>async void</c> 是这里唯一可行的写法（WPF 事件签名固定为 void），
    /// 整个方法体都在 try/catch 内，异常不会逸出到 Dispatcher。</para>
    ///
    /// <para>导出本身是异步的：渲染在 UI 线程逐页进行，而耗时的无损编码在后台线程执行，
    /// 期间弹出进度对话框显示进度并支持取消，界面不再像以前那样整段时间无响应。</para>
    /// </summary>
    private async void MenuItem_ExportPdf(object sender, RoutedEventArgs e)
    {
        // 弹出亮色/暗色选择对话框
        var dlg = new PdfExportDialog { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var saveDlg = new SaveFileDialog
        {
            Filter = "PDF文档|*.pdf",
            Title = "导出为PDF",
            FileName = "数学试卷.pdf"
        };
        if (saveDlg.ShowDialog() != true) return;

        var progressDialog = new ExportProgressDialog("正在导出 PDF") { Owner = this };
        var progress = new Progress<Services.PdfExporter.ExportProgress>(
            p => progressDialog.Report(p.CompletedPages, p.TotalPages));

        try
        {
            // 用 Show（非模态）而不是 ShowDialog：
            // 模态对话框会阻塞调用线程，那样这里的等待同样会把界面冻住，等于白改。
            progressDialog.Show();

            await Services.PdfExporter.ExportToPdfAsync(
                MainEditor, saveDlg.FileName, dlg.LightMode, dlg.PageSize,
                progress, progressDialog.Cancellation.Token);

            UpdateStatus($"已导出PDF: {saveDlg.FileName}");
            MessageBox.Show($"PDF已成功导出到:\n{saveDlg.FileName}", "导出成功",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            UpdateStatus("已取消导出 PDF");
        }
        catch (Exception ex)
        {
            AppLog.Error("导出 PDF 失败", ex);
            MessageBox.Show($"导出PDF失败: {ex.Message}\n\n{ex.StackTrace}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            progressDialog.MarkFinished();

            // 用户可能已经用窗口的 × 关掉了它，重复 Close 会抛异常
            if (progressDialog.IsVisible)
                progressDialog.Close();
        }
    }

    /// <summary>
    /// 打印当前文档。
    ///
    /// 关键点：编辑器使用深色主题，正文是浅灰（#E8E8F0 等）、内联公式与几何图也都是
    /// 浅色位图。直接打印到白纸上文字与图形几乎不可见——这正是"直接打印看不清"的原因。
    /// 因此这里先临时把文档切为"白底黑字"（公式与几何图用黑色重新渲染），
    /// 并把页宽/页高切到打印机实际可打印区域（避免 800 DIP 的屏幕页宽超出 A4 可打印宽度而被裁切），
    /// 打印结束后由作用域完整还原。
    /// </summary>
    private void MenuItem_Print(object sender, RoutedEventArgs e)
    {
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return;

        var doc = MainEditor.Document;
        double printableWidth = dlg.PrintableAreaWidth;
        double printableHeight = dlg.PrintableAreaHeight;
        if (printableWidth <= 0 || printableHeight <= 0)
        {
            MessageBox.Show("无法获取打印机可打印区域，请检查打印机与纸张设置。", "打印",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                // 白底黑字 + 按可打印区域重排页面；using 结束时完整还原文档状态
                using var themeScope = DocumentRenderScope.Apply(
                    doc, lightMode: true, printableWidth, printableHeight, new Thickness(12));

                var pageSize = new Size(printableWidth, printableHeight);
                var source = ((IDocumentPaginatorSource)doc).DocumentPaginator;
                source.PageSize = pageSize;
                source.ComputePageCount();

                // 预检：WPF 打印内部先把文档序列化为 XPS，矢量文字需要嵌入字体子集。
                // 若某字体无法嵌入（典型：cambria.ttc 中的 Cambria Math），
                // 这一步就会失败——提前探测可避免把半成品任务提交给打印机。
                if (CanSerializeToXps(source))
                {
                    // 矢量打印：文字最清晰、数据量最小
                    dlg.PrintDocument(source, "数学试卷");
                    UpdateStatus($"已发送到打印机（矢量，{source.PageCount} 页）");
                }
                else
                {
                    // 兜底：改用高清位图打印（位图不带字体引用，必然可打）
                    var raster = new RasterPagePaginator(source, 300, Brushes.White) { PageSize = pageSize };
                    dlg.PrintDocument(raster, "数学试卷");
                    UpdateStatus($"已发送到打印机（位图 300 DPI，{source.PageCount} 页：检测到字体无法嵌入，已自动改用位图模式）");
                }
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打印失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 预检：能否把文档序列化为 XPS（即矢量打印是否可行）。
    /// 写入临时文件探测，无论成功失败都会清理该文件。
    /// </summary>
    private static bool CanSerializeToXps(DocumentPaginator paginator)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"mpg_print_preflight_{Guid.NewGuid():N}.xps");
        try
        {
            using (var xps = new XpsDocument(tempPath, FileAccess.ReadWrite))
            {
                XpsDocument.CreateXpsDocumentWriter(xps).Write(paginator);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private void MenuItem_Exit(object sender, RoutedEventArgs e) => Close();

    private void MenuItem_Undo(object sender, RoutedEventArgs e) => MainEditor.Undo();
    private void MenuItem_Redo(object sender, RoutedEventArgs e) => MainEditor.Redo();
    private void MenuItem_Cut(object sender, RoutedEventArgs e) => MainEditor.Cut();
    private void MenuItem_Copy(object sender, RoutedEventArgs e) => MainEditor.Copy();
    private void MenuItem_Paste(object sender, RoutedEventArgs e) => MainEditor.Paste();

    private void MenuItem_InsertFormula(object sender, RoutedEventArgs e) => ShowFormulaDialog();
    private void MenuItem_InsertImage(object sender, RoutedEventArgs e) => ShowImageDialog();
    private void MenuItem_InsertGeometry(object sender, RoutedEventArgs e) => ShowGeometryEditor();
    private void MenuItem_InsertScript(object sender, RoutedEventArgs e) => ShowScriptImport();
    private void BtnInsertScript_Click(object sender, RoutedEventArgs e) => ShowScriptImport();
    private void MenuItem_InsertGeometry3D(object sender, RoutedEventArgs e) => ShowGeometry3DEditor();
    private void MenuItem_InsertScript3D(object sender, RoutedEventArgs e) => ShowScriptImport3D();
    private void BtnInsertGeometry3D_Click(object sender, RoutedEventArgs e) => ShowGeometry3DEditor();
    private void BtnInsertScript3D_Click(object sender, RoutedEventArgs e) => ShowScriptImport3D();
    private void MenuItem_InsertDocScript(object sender, RoutedEventArgs e) => ShowDocScriptImport();
    private void BtnInsertDocScript_Click(object sender, RoutedEventArgs e) => ShowDocScriptImport();

    private void ShowDocScriptImport()
    {
        var win = new DocScriptImportWindow(MainEditor) { Owner = this };
        if (win.ShowDialog() == true && win.ResultDocument != null)
        {
            // 将解析后的文档内容插入到当前编辑器
            var sourceDoc = win.ResultDocument;
            // 复制所有块到当前文档
            var blocksCopy = new List<System.Windows.Documents.Block>();
            foreach (var block in sourceDoc.Blocks.ToList())
            {
                sourceDoc.Blocks.Remove(block);
                blocksCopy.Add(block);
            }
            foreach (var block in blocksCopy)
            {
                MainEditor.Document.Blocks.Add(block);
            }
            UpdateStatus("已通过文档脚本导入内容");
        }
    }

    private void ShowScriptImport()
    {
        var win = new ScriptImportWindow { Owner = this };
        if (win.ShowDialog() == true && win.ResultImage != null)
        {
            MainEditor.InsertDrawing(win.ResultImage, win.ResultWidth, win.EditData);
            UpdateStatus("已通过脚本导入几何图形");
        }
    }

    private void MenuItem_InsertPageBreak(object sender, RoutedEventArgs e)
    {
        // 插入真正的分页符：在新段落上设置BreakPageBefore
        var currentPara = MainEditor.CaretPosition.Paragraph;
        if (currentPara != null)
        {
            var newPara = new Paragraph { BreakPageBefore = true };
            MainEditor.Document.Blocks.InsertAfter(currentPara, newPara);
            MainEditor.CaretPosition = newPara.ContentStart;
        }
        else
        {
            var para = new Paragraph { BreakPageBefore = true };
            MainEditor.Document.Blocks.Add(para);
            MainEditor.CaretPosition = para.ContentStart;
        }
        MainEditor.Focus();
    }

    private void MenuItem_AlignLeft(object sender, RoutedEventArgs e) => MainEditor.AlignLeft();
    private void MenuItem_AlignCenter(object sender, RoutedEventArgs e) => MainEditor.AlignCenter();
    private void MenuItem_AlignRight(object sender, RoutedEventArgs e) => MainEditor.AlignRight();
    private void MenuItem_AlignJustify(object sender, RoutedEventArgs e) => MainEditor.AlignJustify();

    private void MenuItem_IncreaseIndent(object sender, RoutedEventArgs e)
    {
        EditingCommands.IncreaseIndentation.Execute(null, MainEditor);
    }

    private void MenuItem_DecreaseIndent(object sender, RoutedEventArgs e)
    {
        EditingCommands.DecreaseIndentation.Execute(null, MainEditor);
    }

    private void MenuItem_Zoom100(object sender, RoutedEventArgs e) { _zoom = 1.0; UpdateZoomText(); }
    private void MenuItem_ZoomIn(object sender, RoutedEventArgs e) { _zoom = Math.Min(3.0, _zoom + 0.1); UpdateZoomText(); }
    private void MenuItem_ZoomOut(object sender, RoutedEventArgs e) { _zoom = Math.Max(0.3, _zoom - 0.1); UpdateZoomText(); }

    /// <summary>切换调试日志开关（勾选态即开关状态，变更会立即持久化）。</summary>
    private void MenuItem_ToggleDebugLog(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item) return;

        AppLog.Enabled = item.IsChecked;

        UpdateStatus(AppLog.Enabled
            ? $"已开启调试日志：{AppLog.LogFilePath}"
            : "已关闭调试日志");
    }

    /// <summary>打开日志所在文件夹（目录可能尚未创建，先建出来再打开）。</summary>
    private void MenuItem_OpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);

            Process.Start(new ProcessStartInfo
            {
                FileName = AppLog.LogDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("打开日志文件夹失败", ex);
            MessageBox.Show($"打开日志文件夹失败: {ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>清空当前与历史日志。</summary>
    private void MenuItem_ClearLog(object sender, RoutedEventArgs e)
    {
        AppLog.Clear();
        AppLog.Info("日志已由用户手动清空");
        UpdateStatus($"日志已清空: {AppLog.LogFilePath}");
    }

    private void MenuItem_About(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "考试标准数学试卷生成工具\n\n" +
            "功能：\n" +
            "• Word风格编辑器，深色主题\n" +
            "• 支持 $LaTeX$ 内联公式渲染\n" +
            "• 支持图像插入（透明背景融合）\n" +
            "• 内置几何图形编辑器（坐标系、函数、几何工具）\n\n" +
            "版本: 1.0",
            "关于", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===== 工具栏事件 =====

    private void FontFamily_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MainEditor == null) return;
        var item = FontFamilyCombo.SelectedItem as ComboBoxItem;
        if (item?.Content is string family)
        {
            MainEditor.SetFontFamily(family);
        }
    }

    private void FontSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MainEditor == null) return;
        var item = FontSizeCombo.SelectedItem as ComboBoxItem;
        if (item?.Content is string sizeStr && double.TryParse(sizeStr, out double size))
        {
            MainEditor.SetFontSize(size);
        }
        else if (FontSizeCombo.Text is string text && double.TryParse(text, out double size2))
        {
            MainEditor.SetFontSize(size2);
        }
    }

    private void BtnBold_Click(object sender, RoutedEventArgs e) => MainEditor.ToggleBold();
    private void BtnItalic_Click(object sender, RoutedEventArgs e) => MainEditor.ToggleItalic();
    private void BtnUnderline_Click(object sender, RoutedEventArgs e) => MainEditor.ToggleUnderline();

    private void BtnAlignLeft_Click(object sender, RoutedEventArgs e) => MainEditor.AlignLeft();
    private void BtnAlignCenter_Click(object sender, RoutedEventArgs e) => MainEditor.AlignCenter();
    private void BtnAlignRight_Click(object sender, RoutedEventArgs e) => MainEditor.AlignRight();

    private void BtnBulletList_Click(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleBullets.Execute(null, MainEditor);
    }

    private void BtnNumberList_Click(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleNumbering.Execute(null, MainEditor);
    }

    private void BtnInsertFormula_Click(object sender, RoutedEventArgs e) => ShowFormulaDialog();
    private void BtnInsertImage_Click(object sender, RoutedEventArgs e) => ShowImageDialog();
    private void BtnInsertGeometry_Click(object sender, RoutedEventArgs e) => ShowGeometryEditor();

    private void BtnInsertLine_Click(object sender, RoutedEventArgs e)
    {
        var para = new Paragraph
        {
            BorderBrush = FindResource("BorderBrush") as Brush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 5, 0, 5),
        };

        // 空文档时 LastBlock 为 null，且 CaretPosition 可能尚未建立，
        // 直接 InsertBefore(null, ...) 会抛异常。
        var anchor = MainEditor.CaretPosition?.Paragraph ?? MainEditor.Document.Blocks.LastBlock;
        if (anchor != null)
            MainEditor.Document.Blocks.InsertBefore(anchor, para);
        else
            MainEditor.Document.Blocks.Add(para);
    }

    // ===== 对话框 =====

    private void ShowFormulaDialog()
    {
        var dlg = new FormulaDialog
        {
            Owner = this,
        };
        if (dlg.ShowDialog() == true)
        {
            MainEditor.InsertFormula(dlg.LatexCode);
            UpdateStatus("已插入公式");
        }
    }

    private void ShowImageDialog()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "图像文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            Title = "选择图像"
        };
        if (dlg.ShowDialog() == true)
        {
            MainEditor.InsertImage(dlg.FileName);
            UpdateStatus("已插入图像");
        }
    }

    private void ShowGeometryEditor(GeoImageContainer? existingContainer = null)
    {
        var editor = new GeometryEditorWindow
        {
            Owner = this,
        };

        // 如果是双击编辑现有图形，加载已有数据
        if (existingContainer?.EditData != null)
        {
            editor.LoadEditData(existingContainer.EditData);
        }

        if (editor.ShowDialog() == true)
        {
            if (editor.ResultImage != null)
            {
                if (existingContainer != null)
                {
                    // 更新现有容器的内容
                    existingContainer.Drawing = editor.ResultImage;
                    existingContainer.EditData = editor.GetEditData();
                    UpdateStatus("已更新几何图形");
                }
                else
                {
                    // 插入新图形
                    MainEditor.InsertDrawing(editor.ResultImage, editor.ResultWidth, editor.GetEditData());
                    UpdateStatus("已插入几何图形");
                }
            }
        }
    }

    /// <summary>
    /// 处理文档中几何图形的双击编辑请求。
    ///
    /// <para><b>必须按维度分派</b>：把 3D 数据交给 2D 编辑器只会得到一张空白图
    /// （2D 解析器读不懂三元坐标与场景负载），而用户看到的是"图没了"，
    /// 完全联想不到是"打开错了编辑器"。</para>
    /// </summary>
    public void HandleGeoEditRequest(GeoImageContainer container)
    {
        if (container.EditData is { Dimension: GeometryDimension.ThreeD })
            ShowGeometry3DEditor(container);
        else
            ShowGeometryEditor(container);
    }

    /// <summary>打开 3D 几何编辑器（新建或双击回编）。</summary>
    private void ShowGeometry3DEditor(GeoImageContainer? existingContainer = null)
    {
        var editor = new GeometryEditor3D.GeometryEditor3DWindow
        {
            Owner = this,
        };

        if (existingContainer?.EditData is { } data)
            editor.LoadEditData(data);

        if (editor.ShowDialog() != true || editor.ResultImage == null) return;

        if (existingContainer != null)
        {
            existingContainer.Drawing = editor.ResultImage;
            existingContainer.EditData = editor.GetEditData();
            UpdateStatus("已更新 3D 几何图形");
        }
        else
        {
            MainEditor.InsertDrawing(editor.ResultImage, editor.ResultWidth, editor.GetEditData());
            UpdateStatus("已插入 3D 几何图形");
        }
    }

    /// <summary>打开 3D 脚本导入窗口。</summary>
    private void ShowScriptImport3D()
    {
        var win = new GeometryEditor3D.ScriptImportWindow3D { Owner = this };

        if (win.ShowDialog() == true && win.ResultImage != null && win.EditData != null)
        {
            MainEditor.InsertDrawing(win.ResultImage, win.ResultWidth, win.EditData);
            UpdateStatus("已通过 3D 脚本导入图形");
        }
    }
}

/// <summary>
/// LaTeX公式输入对话框
/// </summary>
public class FormulaDialog : Window
{
    public string LatexCode { get; private set; } = "";
    private readonly TextBox _input;
    private readonly Image _preview;
    private readonly Services.LatexRenderService _renderer;

    public FormulaDialog()
    {
        Title = "插入LaTeX公式";
        Width = 500;
        Height = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = FindResource("BackgroundBrush") as Brush;

        _renderer = new Services.LatexRenderService(24);

        var panel = new DockPanel { Margin = new Thickness(16) };

        // 预览
        var previewBorder = new Border
        {
            Background = FindResource("SurfaceBrush") as Brush,
            BorderBrush = FindResource("BorderBrush") as Brush,
            BorderThickness = new Thickness(1),
            Height = 100,
            Margin = new Thickness(0, 0, 0, 10),
        };
        _preview = new Image
        {
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        previewBorder.Child = _preview;
        DockPanel.SetDock(previewBorder, Dock.Top);
        panel.Children.Add(previewBorder);

        // 输入
        var inputLabel = new TextBlock
        {
            Text = "LaTeX代码（不含$符号）：",
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 4),
        };
        DockPanel.SetDock(inputLabel, Dock.Top);
        panel.Children.Add(inputLabel);

        _input = new TextBox
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 10),
            Height = 60,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
        };
        _input.TextChanged += (s, e) => UpdatePreview();
        DockPanel.SetDock(_input, Dock.Top);
        panel.Children.Add(_input);

        // 示例提示
        var hint = new TextBlock
        {
            Text = "示例：\\frac{a}{b}  x^2  \\sqrt{2}  \\alpha+\\beta  \\sum_{i=1}^{n}",
            Foreground = FindResource("TextMutedBrush") as Brush,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 10),
        };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);

        // 按钮
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var okBtn = new Button
        {
            Content = "确定",
            Style = FindResource("PrimaryButton") as Style,
            Padding = new Thickness(20, 6, 20, 6),
            Margin = new Thickness(0, 0, 8, 0),
        };
        okBtn.Click += (s, e) =>
        {
            LatexCode = _input.Text.Trim();
            DialogResult = true;
        };
        var cancelBtn = new Button
        {
            Content = "取消",
            Style = FindResource("ToolButton") as Style,
            Padding = new Thickness(20, 6, 20, 6),
        };
        cancelBtn.Click += (s, e) => { DialogResult = false; };
        btnPanel.Children.Add(okBtn);
        btnPanel.Children.Add(cancelBtn);
        DockPanel.SetDock(btnPanel, Dock.Bottom);
        panel.Children.Add(btnPanel);

        Content = panel;

        _input.Focus();
    }

    private void UpdatePreview()
    {
        try
        {
            var code = _input.Text.Trim();
            if (string.IsNullOrEmpty(code))
            {
                _preview.Source = null;
                return;
            }
            _preview.Source = _renderer.RenderToImage(code);
        }
        catch
        {
            _preview.Source = null;
        }
    }
}
