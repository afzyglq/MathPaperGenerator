using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MathPaperGenerator.Services;
using MathPaperGenerator.Services.Ai;

namespace MathPaperGenerator.Editor;

/// <summary>
/// 服务商配置对话框。流程对齐 opencode 的「选厂商 → 填密钥 → 列出全部可用模型」：
/// <list type="number">
/// <item>上方厂商卡片：点击后自动带出协议、端点与思考模式；</item>
/// <item>填入 API Key 后（或点击「获取模型列表」）向该厂商查询可调用模型；</item>
/// <item>清单里勾选要用的模型，也可手工填写清单里没有的模型；</item>
/// <item>保存后返回 <see cref="SavedProvider"/>，取消返回 null。</item>
/// </list>
/// 模型清单获取失败时会自动回退到内置/在线目录，并在界面上标注来源。
/// </summary>
public class AddModelDialog : Window
{
    /// <summary>用户保存的服务商（点击保存后赋值；取消则为 null）。</summary>
    public SavedProvider? Result { get; private set; }

    private readonly TextBox _nameBox;
    private readonly ComboBox _protocolCombo;
    private readonly TextBox _endpointBox;
    private readonly PasswordBox _apiKeyBox;
    private readonly ComboBox _thinkingSpecCombo;
    private readonly TextBlock _descText;
    private readonly TextBlock _apiKeyLink;

    /// <summary>模型清单区。</summary>
    private readonly StackPanel _modelListPanel;

    /// <summary>最近一次的清单来源 / 失败信息，与勾选数同行渲染（整行覆盖，不追加）。</summary>
    private string _modelStatusMessage = "尚未获取模型清单";

    private readonly TextBlock _modelStatusText;
    private readonly TextBox _modelSearchBox;
    private readonly CheckBox _showAllCheck;
    private readonly TextBox _manualModelBox;
    private readonly Button _fetchButton;

    private readonly string _providerId;
    private readonly List<ModelInfo> _manualModels;
    private readonly HashSet<string> _selectedModels;
    private readonly List<ModelRow> _modelRows = new();

    private string _registryId;
    private string _apiKeyUrl = "";
    private ModelListCache? _discovered;
    private bool _busy;

    // 记录上次由模板填充的值，便于切换厂商时覆盖
    private string _previousName = "";
    private string _previousEndpoint = "";
    private string _selectedTemplateId = "";

    /// <param name="editProvider">编辑模式：传入要修改的服务商；新建模式传 null</param>
    public AddModelDialog(SavedProvider? editProvider = null)
    {
        var isEdit = editProvider != null;

        _providerId = editProvider?.Id ?? Guid.NewGuid().ToString("N");
        _registryId = editProvider?.RegistryId ?? "custom";
        _manualModels = editProvider?.ManualModels.ToList() ?? new List<ModelInfo>();
        _selectedModels = new HashSet<string>(editProvider?.EnabledModels ?? new List<string>(), StringComparer.Ordinal);
        _discovered = editProvider?.Discovered;

        Title = isEdit ? "编辑服务商" : "添加服务商";
        Width = 640;
        Height = 800;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 560;
        MinHeight = 600;
        Background = FindResource("BackgroundBrush") as Brush;

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.Margin = new Thickness(20);

        var panel = new StackPanel();

        // ===== 标题 =====
        panel.Children.Add(new TextBlock
        {
            Text = isEdit ? $"编辑服务商「{editProvider!.DisplayName}」" : "添加 AI 服务商",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = FindResource("TextBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 4),
        });

        panel.Children.Add(new TextBlock
        {
            Text = "选择厂商并填入一次 API Key，即可自动列出该厂商全部可调用的模型",
            FontSize = 12,
            Foreground = FindResource("TextMutedBrush") as Brush,
            Margin = new Thickness(0, 0, 0, 14),
        });

        // ===== 厂商卡片 =====
        panel.Children.Add(SectionLabel("选择厂商"));
        panel.Children.Add(CreateTemplateScroller());

        // ===== 表单 =====
        panel.Children.Add(SectionLabel("服务商配置"));

        _nameBox = AddFormField(panel, "名称:", "显示在服务商列表中的名称，如「我的 DeepSeek」");
        _protocolCombo = AddComboField(panel, "协议:", new[]
        {
            "OpenAI 兼容（绝大多数厂商）",
            "Anthropic 原生 Messages",
            "Gemini 原生 generateContent",
        });
        _endpointBox = AddFormField(panel, "端点:", "聊天接口的完整 URL");
        _apiKeyBox = AddPasswordField(panel, "API Key:", "sk-xxx 格式的密钥");

        _apiKeyLink = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = FindResource("PrimaryBrush") as Brush,
            Margin = new Thickness(0, -6, 0, 10),
            Cursor = Cursors.Hand,
            TextDecorations = TextDecorations.Underline,
        };
        _apiKeyLink.MouseLeftButtonUp += (s, e) => OpenApiKeyPage();
        panel.Children.Add(_apiKeyLink);

        _thinkingSpecCombo = AddComboField(panel, "思考模式:",
            AiThinkingSpecs.All.Select(e => e.DisplayName).ToArray());

        _descText = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = FindResource("TextMutedBrush") as Brush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        };
        panel.Children.Add(_descText);

        // ===== 模型清单 =====
        panel.Children.Add(SectionLabel("模型清单"));

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };

        _fetchButton = new Button
        {
            Content = "获取模型列表",
            Style = FindResource("PrimaryButton") as Style,
            Padding = new Thickness(12, 4, 12, 4),
            FontSize = 11,
        };
        _fetchButton.Click += async (s, e) => await FetchModelsAsync(showFailure: true);
        actionRow.Children.Add(_fetchButton);

        actionRow.Children.Add(SmallButton("全选", () => SetAllChecked(true)));
        actionRow.Children.Add(SmallButton("全不选", () => SetAllChecked(false)));

        _showAllCheck = new CheckBox
        {
            Content = "显示全部",
            FontSize = 11,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "默认会隐藏 embedding / 语音 / 图像生成等不能用于对话的模型",
        };
        _showAllCheck.Checked += (s, e) => ApplyModelFilter();
        _showAllCheck.Unchecked += (s, e) => ApplyModelFilter();
        actionRow.Children.Add(_showAllCheck);

        panel.Children.Add(actionRow);

        _modelSearchBox = new TextBox
        {
            FontSize = 11,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 0, 0, 6),
            ToolTip = "输入关键字过滤模型",
        };
        _modelSearchBox.TextChanged += (s, e) => ApplyModelFilter();
        panel.Children.Add(_modelSearchBox);

        _modelStatusText = new TextBlock
        {
            Text = "尚未获取模型清单",
            FontSize = 11,
            Foreground = FindResource("TextMutedBrush") as Brush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        };
        panel.Children.Add(_modelStatusText);

        _modelListPanel = new StackPanel();
        var listScroll = new ScrollViewer
        {
            MaxHeight = 220,
            MinHeight = 90,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = FindResource("SurfaceBrush") as Brush,
            Padding = new Thickness(8, 6, 8, 6),
        };
        listScroll.Content = _modelListPanel;
        panel.Children.Add(listScroll);

        // 手工添加清单里没有的模型
        var manualRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        manualRow.Children.Add(new TextBlock
        {
            Text = "手工添加:",
            FontSize = 11,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });

        _manualModelBox = new TextBox
        {
            FontSize = 11,
            Width = 220,
            Padding = new Thickness(6, 4, 6, 4),
            ToolTip = "清单里找不到时可直接填写模型 ID",
        };
        manualRow.Children.Add(_manualModelBox);
        manualRow.Children.Add(SmallButton("添加", AddManualModel));

        panel.Children.Add(manualRow);

        // 让整块内容可滚动（窗口高度有限）
        var contentScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 12),
        };
        contentScroll.Content = panel;
        Grid.SetRow(contentScroll, 0);
        rootGrid.Children.Add(contentScroll);

        // ===== 底部按钮 =====
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetRow(btnPanel, 1);

        var cancelBtn = new Button
        {
            Content = "取消",
            Style = FindResource("ToolButton") as Style,
            Padding = new Thickness(20, 8, 20, 8),
            Margin = new Thickness(0, 0, 8, 0),
        };
        cancelBtn.Click += (s, e) => { DialogResult = false; };
        btnPanel.Children.Add(cancelBtn);

        var saveBtn = new Button
        {
            Content = "保存",
            Style = FindResource("PrimaryButton") as Style,
            Padding = new Thickness(24, 8, 24, 8),
        };
        saveBtn.Click += (s, e) => OnSave();
        btnPanel.Children.Add(saveBtn);

        rootGrid.Children.Add(btnPanel);
        Content = rootGrid;

        // ===== 编辑模式：回填原有数据 =====
        if (isEdit && editProvider != null)
        {
            _nameBox.Text = editProvider.Name;
            _protocolCombo.SelectedIndex = ProtocolIndex(editProvider.ProtocolKind);
            _endpointBox.Text = editProvider.Endpoint;
            _apiKeyBox.Password = editProvider.ApiKey;
            _thinkingSpecCombo.SelectedIndex = ThinkingSpecIndex(editProvider.ThinkingSpecId);

            var registry = AiProviderRegistry.Find(editProvider.RegistryId);
            _apiKeyUrl = registry?.ApiKeyUrl ?? "";
            _descText.Text = registry?.Description ?? editProvider.Description ?? "";
            UpdateApiKeyLink();

            RebuildModelRows();

            if (_discovered is { } cache && cache.Models.Count > 0)
            {
                SetModelStatusMessage($"已载入上次的清单 {cache.Models.Count} 个（{DescribeSource(cache.Source)}），"
                    + "可点「获取模型列表」刷新");
            }

            // 打开即尝试刷新一次（网络失败会静默回退，不打扰用户）
            Loaded += async (s, e) => await FetchModelsAsync(showFailure: false);
        }
        else
        {
            _thinkingSpecCombo.SelectedIndex = 0;
            _protocolCombo.SelectedIndex = 0;

            // 新建时先弹出已有清单（若有上游缓存），再在选中厂商后刷新
            RebuildModelRows();
        }

        // 关闭时若已无输入焦点问题，直接保存
        PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && !_busy)
                OnSave();
        };
    }

    /// <summary>模型行：勾选框 + 能力信息，便于按关键字过滤显示。</summary>
    private sealed class ModelRow
    {
        public required CheckBox Box { get; init; }
        public required ModelInfo Info { get; init; }
    }

    // ==================== 界面搭建小工具 ====================

    private TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = FontWeights.Medium,
        Foreground = FindResource("TextSecondaryBrush") as Brush,
        Margin = new Thickness(0, 6, 0, 8),
    };

    private Button SmallButton(string content, Action onClick)
    {
        var button = new Button
        {
            Content = content,
            Style = FindResource("ToolButton") as Style,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
        };
        button.Click += (s, e) => onClick();
        return button;
    }

    /// <summary>厂商卡片区域（横向换行 + 垂直滚动）。</summary>
    private ScrollViewer CreateTemplateScroller()
    {
        var wrap = new WrapPanel();

        foreach (var descriptor in AiProviderRegistry.All)
            wrap.Children.Add(CreateTemplateCard(descriptor));

        return new ScrollViewer
        {
            MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 14),
            Content = wrap,
        };
    }

    /// <summary>创建厂商卡片：点击后填充协议、端点、思考模式与说明。</summary>
    private Border CreateTemplateCard(AiProviderDescriptor descriptor)
    {
        var card = new Border
        {
            Background = FindResource("SurfaceBrush") as Brush,
            BorderBrush = FindResource("BorderBrush") as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = Cursors.Hand,
            Width = 148,
            Tag = descriptor.Id,
        };

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = descriptor.DisplayName,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = FindResource("TextBrush") as Brush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var hint = descriptor.SuggestedModels.Count > 0
            ? $"{descriptor.SuggestedModels.Count} 个内置模型"
            : descriptor.SupportsModelList ? "可自动获取模型" : "需手工填写模型";

        text.Children.Add(new TextBlock
        {
            Text = hint,
            FontSize = 10,
            Foreground = FindResource("TextMutedBrush") as Brush,
            Margin = new Thickness(0, 2, 0, 0),
        });

        card.Child = text;

        card.MouseEnter += (s, e) =>
        {
            if (_selectedTemplateId != descriptor.Id)
                card.BorderBrush = FindResource("BorderHoverBrush") as Brush;
        };
        card.MouseLeave += (s, e) =>
        {
            if (_selectedTemplateId != descriptor.Id)
                card.BorderBrush = FindResource("BorderBrush") as Brush;
        };

        card.MouseLeftButtonUp += async (s, e) => await ApplyTemplateAsync(descriptor, card);
        return card;
    }

    /// <summary>应用厂商模板：填充表单并尝试拉取模型清单。</summary>
    private async Task ApplyTemplateAsync(AiProviderDescriptor descriptor, Border card)
    {
        // 清除上一个选中卡片的样式
        if (card.Parent is WrapPanel parent && _selectedTemplateId.Length > 0)
        {
            foreach (var child in parent.Children)
            {
                if (child is Border other && other.Tag as string == _selectedTemplateId)
                {
                    other.BorderBrush = FindResource("BorderBrush") as Brush;
                    other.Background = FindResource("SurfaceBrush") as Brush;
                }
            }
        }

        _selectedTemplateId = descriptor.Id;
        card.BorderBrush = FindResource("PrimaryBrush") as Brush;
        card.Background = new SolidColorBrush(Color.FromArgb(0x20, 0x4D, 0x9D, 0xFF));

        _registryId = descriptor.Id;

        // 仅在字段为空或仍是上一个模板带入的值时才覆盖，避免冲掉用户已填内容
        if (string.IsNullOrEmpty(_nameBox.Text) || _nameBox.Text == _previousName)
        {
            _nameBox.Text = descriptor.DisplayName;
            _previousName = descriptor.DisplayName;
        }

        if (string.IsNullOrEmpty(_endpointBox.Text) || _endpointBox.Text == _previousEndpoint)
        {
            _endpointBox.Text = descriptor.Endpoint ?? "";
            _previousEndpoint = descriptor.Endpoint ?? "";
        }

        _protocolCombo.SelectedIndex = ProtocolIndex(descriptor.ProtocolKind);
        _thinkingSpecCombo.SelectedIndex = ThinkingSpecIndex(descriptor.ThinkingSpecId);
        _descText.Text = descriptor.Description ?? "";
        _apiKeyUrl = descriptor.ApiKeyUrl ?? "";
        UpdateApiKeyLink();

        // 先清空清单，随后由网络探测（或目录回退）填充
        _discovered = null;
        RebuildModelRows();

        await FetchModelsAsync(showFailure: false);
    }

    /// <summary>添加带标签的文本输入字段。</summary>
    private TextBox AddFormField(StackPanel parent, string label, string placeholder)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 2, 0, 4),
        });

        var box = new TextBox
        {
            FontSize = 12,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 10),
            ToolTip = placeholder,
        };
        parent.Children.Add(box);
        return box;
    }

    /// <summary>添加密码输入字段。</summary>
    private PasswordBox AddPasswordField(StackPanel parent, string label, string placeholder)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 2, 0, 4),
        });

        var box = new PasswordBox
        {
            FontSize = 12,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 4),
            ToolTip = placeholder,
        };

        // 失焦时若还没有清单且已填密钥，自动尝试获取一次（避免按键即发请求）
        box.LostFocus += async (s, e) =>
        {
            if (_modelRows.Count == 0 && box.Password.Length > 0)
                await FetchModelsAsync(showFailure: false);
        };

        parent.Children.Add(box);
        return box;
    }

    /// <summary>添加下拉字段。</summary>
    private ComboBox AddComboField(StackPanel parent, string label, string[] items)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = FindResource("TextSecondaryBrush") as Brush,
            Margin = new Thickness(0, 2, 0, 4),
        });

        var combo = new ComboBox
        {
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10),
        };
        foreach (var item in items)
            combo.Items.Add(item);

        parent.Children.Add(combo);
        return combo;
    }

    private void UpdateApiKeyLink()
        => _apiKeyLink.Text = string.IsNullOrEmpty(_apiKeyUrl)
            ? ""
            : $"点击前往官网获取 API Key →";

    private void OpenApiKeyPage()
    {
        if (string.IsNullOrEmpty(_apiKeyUrl)) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _apiKeyUrl,
                UseShellExecute = true,
            });
        }
        catch { /* 打不开浏览器不影响使用 */ }
    }

    private static int ProtocolIndex(AiProtocolKind kind) => kind switch
    {
        AiProtocolKind.AnthropicMessages => 1,
        AiProtocolKind.GeminiGenerateContent => 2,
        _ => 0,
    };

    private static AiProtocolKind ProtocolFromIndex(int index) => index switch
    {
        1 => AiProtocolKind.AnthropicMessages,
        2 => AiProtocolKind.GeminiGenerateContent,
        _ => AiProtocolKind.OpenAiCompat,
    };

    private static int ThinkingSpecIndex(string? specId)
    {
        var all = AiThinkingSpecs.All;
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Id == specId) return i;
        }
        return 0;
    }

    private string SelectedThinkingSpecId()
    {
        var index = _thinkingSpecCombo.SelectedIndex;
        var all = AiThinkingSpecs.All;
        return index >= 0 && index < all.Count ? all[index].Id : AiThinkingSpecs.NoneId;
    }

    // ==================== 模型清单 ====================

    /// <summary>获取模型清单：实时优先，失败自动回退内置/在线目录。</summary>
    private async Task FetchModelsAsync(bool showFailure)
    {
        if (_busy) return;

        if (string.IsNullOrWhiteSpace(_apiKeyBox.Password))
        {
            SetModelStatusMessage("请先填写 API Key，再获取模型列表");
            return;
        }

        var endpoint = _endpointBox.Text.Trim();
        if (!EndpointSecurity.TryValidate(endpoint, out var endpointError))
        {
            SetModelStatusMessage(endpointError);
            return;
        }

        SetBusy(true);
        SetModelStatusMessage("正在获取模型清单…");

        try
        {
            // 用一个临时配置承载查询所需的上下文
            var probe = new SavedProvider
            {
                Id = _providerId,
                Name = _nameBox.Text.Trim(),
                RegistryId = _registryId,
                Protocol = ProtocolFromIndex(_protocolCombo.SelectedIndex).ToId(),
                Endpoint = endpoint,
                ApiKey = _apiKeyBox.Password,
            };

            var result = await AiModelDiscovery.DiscoverAsync(probe, forceRefresh: true);

            _discovered = probe.Discovered;

            // 新建服务商：给出一份可用的默认勾选，避免保存后下拉是空的
            if (_selectedModels.Count == 0 && result.Models.Count > 0)
                SeedDefaultSelection(result.Models);

            RebuildModelRows();

            var sourceText = DescribeSource(result.Source);
            var message = $"已获取 {result.Models.Count} 个模型（{sourceText}）";
            // 用分号而不是换行拼接：状态行保持单行呈现，不堆成多条
            if (!string.IsNullOrWhiteSpace(result.Note)) message += $"；{result.Note}";
            SetModelStatusMessage(message);

            if (showFailure && result.Models.Count == 0 && !string.IsNullOrWhiteSpace(result.Note))
                MessageBox.Show(result.Note, "未能获取模型清单", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            SetModelStatusMessage($"获取模型清单失败：{ex.Message}");
            if (showFailure)
                MessageBox.Show($"获取模型清单失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>新服务商的默认勾选：优先厂商推荐模型，否则勾选第一个可用模型。</summary>
    private void SeedDefaultSelection(IReadOnlyList<ModelInfo> models)
    {
        var registry = AiProviderRegistry.Find(_registryId);

        if (!string.IsNullOrWhiteSpace(registry?.DefaultModel))
        {
            var preferred = models.FirstOrDefault(m =>
                string.Equals(m.Id, registry!.DefaultModel, StringComparison.Ordinal));
            if (preferred != null)
            {
                _selectedModels.Add(preferred.Id);
                return;
            }
        }

        var first = models.FirstOrDefault(m => ModelNameFilter.IsLikelyChatModel(m.Id));
        if (first != null)
            _selectedModels.Add(first.Id);
    }

    /// <summary>重建勾选列表。</summary>
    private void RebuildModelRows()
    {
        _modelRows.Clear();
        _modelListPanel.Children.Clear();

        var models = BuildModelList();

        if (models.Count == 0)
        {
            _modelListPanel.Children.Add(new TextBlock
            {
                Text = "（暂无可选模型）\n填写 API Key 后点「获取模型列表」，或直接在下方手工添加模型 ID",
                FontSize = 11,
                Foreground = FindResource("TextMutedBrush") as Brush,
                TextWrapping = TextWrapping.Wrap,
            });
            UpdateSelectionStatus();
            return;
        }

        foreach (var model in models)
        {
            var box = new CheckBox
            {
                Content = DescribeModel(model),
                FontSize = 11,
                Foreground = FindResource("TextBrush") as Brush,
                IsChecked = _selectedModels.Contains(model.Id),
                Margin = new Thickness(0, 1, 0, 1),
                Tag = model.Id,
                ToolTip = model.Id,
            };
            box.Checked += (s, e) => OnModelToggled(box, true);
            box.Unchecked += (s, e) => OnModelToggled(box, false);

            _modelRows.Add(new ModelRow { Box = box, Info = model });
            _modelListPanel.Children.Add(box);
        }

        ApplyModelFilter();
        UpdateSelectionStatus();
    }

    /// <summary>清单缓存 ∪ 手工模型（手工优先），保证手填的模型永远在列。</summary>
    private List<ModelInfo> BuildModelList()
    {
        var result = new List<ModelInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var manual in _manualModels)
        {
            if (string.IsNullOrWhiteSpace(manual.Id)) continue;
            if (seen.Add(manual.Id)) result.Add(manual);
        }

        if (_discovered?.Models != null)
        {
            foreach (var model in _discovered.Models)
            {
                if (string.IsNullOrWhiteSpace(model.Id)) continue;
                if (seen.Add(model.Id)) result.Add(model);
            }
        }

        // 已勾选但清单里没有的（例如上游删除过缓存）也要显示出来，否则用户会以为丢了
        foreach (var id in _selectedModels)
        {
            if (seen.Add(id)) result.Add(ModelInfo.Manual(id));
        }

        return result;
    }

    private void OnModelToggled(CheckBox box, bool isChecked)
    {
        var id = box.Tag as string;
        if (string.IsNullOrEmpty(id)) return;

        if (isChecked) _selectedModels.Add(id);
        else _selectedModels.Remove(id);

        UpdateSelectionStatus();
    }

    /// <summary>按搜索关键字与"显示全部"开关控制每一行的可见性（保留勾选状态）。</summary>
    private void ApplyModelFilter()
    {
        var keyword = _modelSearchBox.Text?.Trim() ?? "";
        var showAll = _showAllCheck.IsChecked == true;

        foreach (var row in _modelRows)
        {
            var matchesKeyword = keyword.Length == 0 ||
                row.Info.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (row.Info.DisplayName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false);

            var visible = matchesKeyword &&
                (showAll || row.Info.IsUserAdded || ModelNameFilter.IsLikelyChatModel(row.Info.Id));

            row.Box.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetAllChecked(bool isChecked)
    {
        // 只作用于当前可见的行，避免"全选"把被过滤隐藏的模型也勾上
        foreach (var row in _modelRows.Where(r => r.Box.Visibility == Visibility.Visible))
            row.Box.IsChecked = isChecked;

        UpdateSelectionStatus();
    }

    private void AddManualModel()
    {
        var id = _manualModelBox.Text.Trim();
        if (string.IsNullOrEmpty(id)) return;

        if (_manualModels.All(m => !string.Equals(m.Id, id, StringComparison.Ordinal)))
            _manualModels.Add(ModelInfo.Manual(id));

        _selectedModels.Add(id);
        _manualModelBox.Clear();
        RebuildModelRows();
    }

    /// <summary>
    /// 渲染清单状态行。整行覆盖式更新，绝不逐条追加——
    /// 状态是"当前情况"而不是"历史记录"。
    /// </summary>
    private void RenderModelStatus()
    {
        var selection = $"已勾选 {_selectedModels.Count} / {_modelRows.Count} 个模型";

        // 清单来源 / 失败原因与勾选数合并到同一行
        _modelStatusText.Text = string.IsNullOrWhiteSpace(_modelStatusMessage)
            ? selection
            : $"{_modelStatusMessage}　·　{selection}";
    }

    /// <summary>勾选数变化时刷新状态行。</summary>
    private void UpdateSelectionStatus() => RenderModelStatus();

    /// <summary>设置清单来源 / 失败信息（与勾选数同行显示，覆盖上一次的内容）。</summary>
    private void SetModelStatusMessage(string text)
    {
        _modelStatusMessage = text;
        _modelStatusText.Foreground = FindResource("TextMutedBrush") as Brush;
        RenderModelStatus();
    }

    private static string DescribeSource(ModelListSource source) => source switch
    {
        ModelListSource.Live => "实时获取",
        ModelListSource.OnlineCatalog => "在线目录，非实时",
        ModelListSource.BuiltInCatalog => "内置目录，非实时",
        ModelListSource.Manual => "手动添加",
        _ => "未知来源",
    };

    private static string DescribeModel(ModelInfo model)
    {
        var hints = new List<string>();

        if (model.SupportsReasoning == true) hints.Add("支持思考");
        if (model.ContextLength is int context && context > 0) hints.Add($"{context / 1024}K");
        if (model.IsUserAdded) hints.Add("手填");

        return hints.Count == 0
            ? model.Id
            : $"{model.Id}    [{string.Join(" · ", hints)}]";
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _fetchButton.IsEnabled = !busy;
        _fetchButton.Content = busy ? "获取中…" : "获取模型列表";
    }

    // ==================== 保存 ====================

    private void OnSave()
    {
        var name = _nameBox.Text.Trim();
        var endpoint = _endpointBox.Text.Trim();
        var apiKey = _apiKeyBox.Password.Trim();

        if (string.IsNullOrEmpty(name))
        {
            MessageBox.Show("请填写名称", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            _nameBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(endpoint))
        {
            MessageBox.Show("请填写端点 URL", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            _endpointBox.Focus();
            return;
        }

        // 端点必须通过安全校验：公网地址用明文 HTTP 会把密钥暴露在网络上
        if (!EndpointSecurity.TryValidate(endpoint, out var endpointError))
        {
            MessageBox.Show(endpointError, "端点不合法", MessageBoxButton.OK, MessageBoxImage.Warning);
            _endpointBox.Focus();
            return;
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            MessageBox.Show("请填写 API Key", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            _apiKeyBox.Focus();
            return;
        }

        if (_selectedModels.Count == 0)
        {
            var r = MessageBox.Show(
                "还没有勾选任何模型。\n\n保存后对话页的模型下拉会是空的，需要再回来勾选。确定保存吗？",
                "尚未选择模型", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        // 勾选顺序：先按清单顺序，再补上清单里没有但被勾选的
        var enabled = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in _modelRows)
        {
            if (!_selectedModels.Contains(row.Info.Id)) continue;
            if (seen.Add(row.Info.Id)) enabled.Add(row.Info.Id);
        }

        foreach (var id in _selectedModels)
        {
            if (seen.Add(id)) enabled.Add(id);
        }

        Result = new SavedProvider
        {
            Id = _providerId,
            Name = name,
            RegistryId = _registryId,
            Protocol = ProtocolFromIndex(_protocolCombo.SelectedIndex).ToId(),
            Endpoint = endpoint,
            ApiKey = apiKey,
            ThinkingSpecId = SelectedThinkingSpecId(),
            Description = _descText.Text,
            EnabledModels = enabled,
            ManualModels = _manualModels,
            Discovered = _discovered,
        };

        DialogResult = true;
    }
}
