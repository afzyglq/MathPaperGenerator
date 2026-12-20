using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MathPaperGenerator.Services;
using MathPaperGenerator.Services.Ai;

namespace MathPaperGenerator.Editor;

/// <summary>
/// AI 对话气泡项（实现 INotifyPropertyChanged 以支持运行时更新文本）
/// </summary>
public class ChatBubble : INotifyPropertyChanged
{
    private string _text = "";
    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value; OnChanged(); } }
    }

    private string _thinking = "";
    /// <summary>思考过程（reasoning_content），无则为空</summary>
    public string Thinking
    {
        get => _thinking;
        set { if (_thinking != value) { _thinking = value; OnChanged(); OnChanged(nameof(HasThinking)); } }
    }

    /// <summary>是否有思考过程</summary>
    public bool HasThinking => !string.IsNullOrWhiteSpace(_thinking);

    public Style? BubbleStyle { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public partial class DocScriptImportWindow : Window
{
    public FlowDocument? ResultDocument { get; private set; }
    private readonly RichTextBoxEx? _targetEditor;

    // AI 对话
    private readonly AiService _ai = new();
    private readonly List<ChatMessage> _messages = new();   // 完整对话历史（发给API）
    private readonly ObservableCollection<ChatBubble> _bubbles = new(); // UI 显示
    private string _lastGeneratedScript = "";                // AI 最近生成的脚本
    private bool _aiBusy;
    private CancellationTokenSource? _aiCts;

    // 实时预览防抖
    private DispatcherTimer? _previewTimer;

    public DocScriptImportWindow()
    {
        InitializeComponent();
        Loaded += DocScriptImportWindow_Loaded;
        Closing += DocScriptImportWindow_Closing;
    }

    public DocScriptImportWindow(RichTextBoxEx editor) : this()
    {
        _targetEditor = editor;
    }

    private void DocScriptImportWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 服务商下拉：从持久化的 AiSettingsService 加载已保存服务商（并联动模型下拉）
        RefreshProviderCombo(selectSavedSelected: true);

        // 绑定对话列表
        ChatList.ItemsSource = _bubbles;

        // 载入默认示例
        TxtScript.Text = DocScriptPrompt.GetExampleScript();

        // 预览防抖
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _previewTimer.Tick += (s, e) => { _previewTimer.Stop(); UpdateLivePreview(); };
    }

    /// <summary>模型显示标签中"模型 Id"与"能力提示"之间的分隔符。</summary>
    private const string ModelLabelSeparator = "    [";

    /// <summary>模型下拉的实际条目：承载能力信息，便于把能力直接显示在下拉里。</summary>
    private sealed class ModelChoice
    {
        public ModelInfo Info { get; }

        public ModelChoice(ModelInfo info) => Info = info;

        /// <summary>
        /// 下拉列表里的显示文本：模型 Id 后面跟能力提示
        /// （支持思考 / 上下文长度 / 手填标注），便于挑选时判断。
        /// </summary>
        public string Label
        {
            get
            {
                var hints = new List<string>();

                if (Info.SupportsReasoning == true) hints.Add("支持思考");
                if (Info.ContextLength is int context && context > 0) hints.Add($"{context / 1024}K");
                if (Info.IsUserAdded || Info.Source == ModelListSource.Manual) hints.Add("手填");

                return hints.Count == 0
                    ? Info.Id
                    : $"{Info.Id}    [{string.Join(" · ", hints)}]";
            }
        }

        public override string ToString() => Label;
    }

    /// <summary>
    /// 刷新服务商下拉（从 AiSettingsService 加载已保存的服务商）。
    /// </summary>
    /// <param name="selectSavedSelected">是否自动选中上次使用的服务商</param>
    private void RefreshProviderCombo(bool selectSavedSelected = false)
    {
        // 暂时移除 SelectionChanged 处理，避免填充过程中触发
        CmbProvider.SelectionChanged -= CmbProvider_SelectionChanged;
        try
        {
            CmbProvider.Items.Clear();
            var providers = AiSettingsService.Current.Providers;

            if (providers.Count == 0)
            {
                // 没有已保存服务商：字段保持空白并给出引导
                TxtEndpoint.Text = "";
                TxtApiKey.Password = "";
                CmbModel.Items.Clear();
                CmbModel.Text = "";
                TxtProviderDesc.Text = "尚未添加服务商。点击「+ 添加」选择厂商并填入 API Key，"
                    + "之后即可自动列出该服务商的全部可用模型";
                SetThinkingRowVisible(false);
                return;
            }

            foreach (var p in providers)
                CmbProvider.Items.Add(p.DisplayName);

            var index = 0;
            if (selectSavedSelected)
            {
                var saved = providers.FindIndex(p => p.Id == AiSettingsService.Current.SelectedProviderId);
                if (saved >= 0) index = saved;
            }

            CmbProvider.SelectedIndex = index;
        }
        finally
        {
            CmbProvider.SelectionChanged += CmbProvider_SelectionChanged;
            // 手动触发一次以填充字段
            CmbProvider_SelectionChanged(this, new SelectionChangedEventArgs(ComboBox.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
        }
    }

    /// <summary>服务商切换：填充端点/密钥/说明，并联动刷新模型下拉与思考设置</summary>
    private void CmbProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;

        var provider = GetSelectedProvider();
        if (provider == null)
        {
            SetThinkingRowVisible(false);
            return;
        }

        TxtEndpoint.Text = provider.Endpoint;
        TxtApiKey.Password = provider.ApiKey;
        TxtProviderDesc.Text = BuildProviderDescription(provider);

        // 先刷新模型下拉，思考设置依赖"当前选中的模型"
        RefreshModelCombo(provider);
        UpdateThinkingRow(provider);

        // 记录当前选择并持久化
        AiSettingsService.SetSelection(provider.Id, GetSelectedModelId());

        ApplyAiConfig();
    }

    /// <summary>模型切换：能力不同（是否支持思考、支持哪种强度）会改变思考设置区</summary>
    private void CmbModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 用户从列表里选择时同样需要回显（下拉列表显示标签，输入框显示模型 Id）。
        // 立即设一次避免闪烁；同时排到本次选择处理之后再设一次——
        // WPF 有可能在本事件返回后用自己的规则覆盖输入框文本，导致又变回空白。
        SyncModelComboText();
        Dispatcher.BeginInvoke(new Action(SyncModelComboText), DispatcherPriority.Background);

        if (!IsLoaded) return;

        var provider = GetSelectedProvider();
        if (provider == null) return;

        UpdateThinkingRow(provider);
        AiSettingsService.SetSelection(provider.Id, GetSelectedModelId());
        ApplyAiConfig();
    }

    /// <summary>用某个服务商下"已勾选启用"的模型填充模型下拉</summary>
    private void RefreshModelCombo(SavedProvider provider)
    {
        CmbModel.SelectionChanged -= CmbModel_SelectionChanged;
        try
        {
            CmbModel.Items.Clear();

            var models = AiSettingsService.GetEnabledModels(provider);
            foreach (var model in models)
                CmbModel.Items.Add(new ModelChoice(model));

            if (models.Count == 0)
            {
                // 该服务商还没有勾选任何模型：留空并提示去配置
                CmbModel.Text = "";
                TxtProviderDesc.Text = BuildProviderDescription(provider)
                    + "\n该服务商尚未勾选任何模型，请点「管理 → 编辑服务商」勾选要用的模型";
                return;
            }

            var targetId = AiSettingsService.Current.SelectedModelId;
            var index = 0;
            if (!string.IsNullOrEmpty(targetId))
            {
                var found = models.ToList().FindIndex(m => m.Id == targetId);
                if (found >= 0) index = found;
            }

            CmbModel.SelectedIndex = index;

            // 可编辑下拉在以编程方式设置选中项时不会回显文本，必须显式同步，
            // 否则会出现"已经选中但显示空白"。
            SyncModelComboText();
        }
        finally
        {
            CmbModel.SelectionChanged += CmbModel_SelectionChanged;
        }
    }

    /// <summary>
    /// 把模型下拉输入框的文本同步为当前选中项的显示标签。
    /// <para>
    /// 可编辑 ComboBox 的显示文本来自 <c>Text</c>：选项是自定义对象时，
    /// 它在"程序设置选中项"与"用户从列表选择"两条路径下都可能不被写入，从而显示空白。
    /// 这里显式同步一次，且取值与 XAML 上 <c>TextSearch.TextPath="Label"</c> 的解析结果一致，
    /// 避免两套机制互相覆盖成不同文本。
    /// </para>
    /// </summary>
    private void SyncModelComboText()
    {
        if (CmbModel.SelectedItem is ModelChoice choice)
            CmbModel.Text = choice.Label;
    }

    /// <summary>获取当前下拉选中的服务商；未选中返回 null</summary>
    private SavedProvider? GetSelectedProvider()
    {
        var providers = AiSettingsService.Current.Providers;
        var index = CmbProvider.SelectedIndex;
        if (index < 0 || index >= providers.Count) return null;
        return providers[index];
    }

    /// <summary>取模型下拉当前的选择；支持用户手动输入任意模型 Id</summary>
    private string? GetSelectedModelId()
    {
        if (CmbModel.SelectedItem is ModelChoice choice)
            return choice.Info.Id;

        var text = CmbModel.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;

        // 手动输入通常就是纯模型 Id；万一输入框里回显的是带提示的标签，取分隔符之前的部分
        var separator = text.IndexOf(ModelLabelSeparator, StringComparison.Ordinal);
        return separator > 0 ? text[..separator].Trim() : text;
    }

    /// <summary>取当前选中模型的能力信息；找不到时返回 null（界面按"能力未知"处理）</summary>
    private ModelInfo? GetSelectedModelInfo()
    {
        var provider = GetSelectedProvider();
        if (provider == null) return null;
        return AiSettingsService.GetEnabledModel(provider, GetSelectedModelId());
    }

    /// <summary>按 Id 选中某个服务商（刷新下拉后恢复选中状态用）</summary>
    private void SelectProviderById(string providerId)
    {
        var index = AiSettingsService.Current.Providers.FindIndex(p => p.Id == providerId);
        if (index < 0) return;

        CmbProvider.SelectionChanged -= CmbProvider_SelectionChanged;
        CmbProvider.SelectedIndex = index;
        CmbProvider.SelectionChanged += CmbProvider_SelectionChanged;

        CmbProvider_SelectionChanged(this, new SelectionChangedEventArgs(ComboBox.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
    }

    /// <summary>添加服务商：打开配置对话框（选厂商 → 填密钥 → 拉取清单 → 勾选模型）</summary>
    private void BtnAddModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddModelDialog(editProvider: null) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;

        AiSettingsService.UpsertProvider(dialog.Result);
        RefreshProviderCombo(selectSavedSelected: true);
        SelectProviderById(dialog.Result.Id);
    }

    /// <summary>管理服务商：弹出菜单（编辑 / 重新获取模型清单 / 删除）</summary>
    private void BtnManageModel_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedProvider();
        if (selected == null)
        {
            MessageBox.Show("请先在上方下拉中选择一个服务商。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 弹出操作菜单
        var menu = new ContextMenu
        {
            Background = FindResource("SurfaceBrush") as Brush,
            BorderBrush = FindResource("BorderBrush") as Brush,
        };

        var miEdit = new MenuItem
        {
            Header = $"编辑「{selected.DisplayName}」（密钥 / 模型勾选）",
            Padding = new Thickness(12, 6, 12, 6),
        };
        miEdit.Click += (s, e2) =>
        {
            var dialog = new AddModelDialog(editProvider: selected) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                AiSettingsService.UpsertProvider(dialog.Result);
                RefreshProviderCombo(selectSavedSelected: true);
                SelectProviderById(dialog.Result.Id);
            }
        };
        menu.Items.Add(miEdit);

        var miRefresh = new MenuItem
        {
            Header = "重新获取模型清单",
            Padding = new Thickness(12, 6, 12, 6),
        };
        miRefresh.Click += async (s, e2) => await RefreshProviderModelsAsync(selected);
        menu.Items.Add(miRefresh);

        var miUpdateCatalog = new MenuItem
        {
            Header = "在线更新模型目录",
            Padding = new Thickness(12, 6, 12, 6),
            ToolTip = "从 models.dev 拉取最新的模型清单与能力信息；失败会继续使用内置目录",
        };
        miUpdateCatalog.Click += async (s, e2) => await RefreshOnlineCatalogAsync();
        menu.Items.Add(miUpdateCatalog);

        var miDelete = new MenuItem
        {
            Header = $"删除「{selected.DisplayName}」",
            Padding = new Thickness(12, 6, 12, 6),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47)),
        };
        miDelete.Click += (s, e2) =>
        {
            var r = MessageBox.Show(
                $"确定删除服务商「{selected.DisplayName}」吗？\n\n"
                + "该服务商下的模型勾选与密钥都会一并删除，删除后无法恢复。",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;

            AiSettingsService.DeleteProvider(selected.Id);
            RefreshProviderCombo(selectSavedSelected: true);
        };
        menu.Items.Add(miDelete);

        // 在按钮下方显示菜单
        menu.PlacementTarget = BtnManageModel;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>
    /// 重新获取某个服务商的模型清单（实时探测优先，失败自动回退内置/在线目录）。
    /// </summary>
    private async Task RefreshProviderModelsAsync(SavedProvider provider)
    {
        TxtProviderDesc.Text = "正在获取模型清单…";

        try
        {
            var result = await AiModelDiscovery.DiscoverAsync(provider, forceRefresh: true);
            AiSettingsService.Save();

            RefreshProviderCombo(selectSavedSelected: true);
            SelectProviderById(provider.Id);

            // 回退或失败时必须告诉用户清单从哪来，否则会被误以为"模型变少了"
            if (!string.IsNullOrWhiteSpace(result.Note))
                MessageBox.Show(result.Note, "模型清单", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            TxtProviderDesc.Text = $"获取模型清单失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 在线更新模型目录（数据源 models.dev）。
    /// 失败时静默降级回内置目录，绝不因为网络问题影响正常使用。
    /// </summary>
    private async Task RefreshOnlineCatalogAsync()
    {
        TxtProviderDesc.Text = "正在在线更新模型目录…";

        try
        {
            var success = await AiModelCatalog.RefreshOnlineAsync();

            MessageBox.Show(
                success
                    ? "模型目录已更新。\n\n之后在「添加/编辑服务商」里获取模型列表时，会优先使用这份在线目录。"
                    : "在线更新失败（可能是网络不可用或数据源变更）。\n\n程序会继续使用内置目录，不影响正常使用。",
                "模型目录",
                MessageBoxButton.OK,
                success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"在线更新模型目录失败：{ex.Message}\n\n将继续使用内置目录。",
                "模型目录", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            var provider = GetSelectedProvider();
            TxtProviderDesc.Text = provider == null ? "" : BuildProviderDescription(provider);
        }
    }

    // ==================== 思考设置区 ====================
    // 显示与否、用哪种控件，全部由「厂商的思考形态（ThinkingSpec）」与「模型能力（ModelInfo）」
    // 共同决定，不再依赖 ThinkingStyle == "deepseek" 这类硬编码判断。

    /// <summary>三态开关控件（支持"自动"的厂商使用）。</summary>
    private ComboBox? _cmbThinkingMode;

    /// <summary>二态开关控件（其余厂商使用）。</summary>
    private CheckBox? _chkThinking;

    /// <summary>强度档位下拉（强度型思考，如 low/medium/high）。</summary>
    private ComboBox? _cmbLevel;

    /// <summary>思考预算输入框（预算型思考，如 thinking_budget）。</summary>
    private TextBox? _txtBudget;

    /// <summary>重建思考设置区。</summary>
    private void UpdateThinkingRow(SavedProvider provider)
    {
        _cmbThinkingMode = null;
        _chkThinking = null;
        _cmbLevel = null;
        _txtBudget = null;
        PnlThinking.Children.Clear();

        if (!IsLoaded) return;

        var spec = AiThinkingSpecs.GetOrDefault(provider.ThinkingSpecId);
        var model = GetSelectedModelInfo();

        // 该厂商形态不支持思考参数，或该模型明确声明不支持思考 → 整行隐藏
        if (!spec.IsEnabled || model?.SupportsReasoning == false)
        {
            SetThinkingRowVisible(false);
            return;
        }

        SetThinkingRowVisible(true);

        BuildThinkingModeControl(spec);
        BuildThinkingStrengthControl(spec, model);
        SyncThinkingControlsEnabled();
    }

    /// <summary>构建开关控件：支持"自动"的厂商用三态下拉，其余用复选框。</summary>
    private void BuildThinkingModeControl(ThinkingSpec spec)
    {
        if (spec.SupportsAuto)
        {
            var combo = new ComboBox
            {
                FontSize = 11,
                Width = 76,
                Background = FindResource("SurfaceBrush") as Brush,
                Foreground = FindResource("TextBrush") as Brush,
                Padding = new Thickness(6, 3, 6, 3),
                ToolTip = "复杂问题建议「开启」；简单问题可用「自动」交给模型自行判断",
            };
            combo.Items.Add("关闭");
            combo.Items.Add("开启");
            combo.Items.Add("自动");
            combo.SelectedIndex = 0;

            combo.SelectionChanged += (s, e) => { SyncThinkingControlsEnabled(); ApplyAiConfig(); };
            _cmbThinkingMode = combo;
            PnlThinking.Children.Add(combo);
            return;
        }

        var checkBox = new CheckBox
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Content = "开启",
            Foreground = FindResource("TextBrush") as Brush,
            ToolTip = "开启后模型先进行思维链推理再作答；复杂问题效果更好，但更慢也更费 token",
            IsChecked = false,
        };
        checkBox.Checked += (s, e) => { SyncThinkingControlsEnabled(); ApplyAiConfig(); };
        checkBox.Unchecked += (s, e) => { SyncThinkingControlsEnabled(); ApplyAiConfig(); };

        _chkThinking = checkBox;
        PnlThinking.Children.Add(checkBox);
    }

    /// <summary>构建强度控件：档位下拉或预算数值框，取值优先采用模型自带的能力信息。</summary>
    private void BuildThinkingStrengthControl(ThinkingSpec spec, ModelInfo? model)
    {
        switch (spec.Strength)
        {
            case ThinkingStrengthKind.Effort:
            {
                // 模型清单若声明了可选档位，以模型为准；否则用厂商默认档位表
                var levels = model?.ReasoningEfforts is { Count: > 0 } fromModel
                    ? fromModel
                    : spec.EffortOrder.ToList();

                if (levels.Count == 0) return;

                PnlThinking.Children.Add(new TextBlock
                {
                    Text = "强度:",
                    FontSize = 11,
                    Foreground = FindResource("TextBrush") as Brush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 4, 0),
                });

                var combo = new ComboBox
                {
                    FontSize = 11,
                    Width = 72,
                    Background = FindResource("SurfaceBrush") as Brush,
                    Foreground = FindResource("TextBrush") as Brush,
                    Padding = new Thickness(6, 3, 6, 3),
                    ToolTip = $"思考强度（下发给服务商的原生取值）：{string.Join(" / ", levels)}",
                };

                foreach (var level in levels)
                    combo.Items.Add(new ComboBoxItem { Content = ThinkingLevelDisplay.NameOf(level), Tag = level });

                var defaultIndex = levels.IndexOf(spec.ResolveDefaultLevel());
                combo.SelectedIndex = defaultIndex >= 0 ? defaultIndex : levels.Count - 1;

                combo.SelectionChanged += (s, e) => ApplyAiConfig();
                _cmbLevel = combo;
                PnlThinking.Children.Add(combo);
                return;
            }

            case ThinkingStrengthKind.BudgetTokens:
            {
                var min = model?.ReasoningBudget?.Min ?? spec.BudgetMin ?? 0;
                var max = model?.ReasoningBudget?.Max ?? spec.BudgetMax ?? 32768;
                var fallback = model?.ReasoningBudget?.Default ?? spec.BudgetDefault ?? min;

                PnlThinking.Children.Add(new TextBlock
                {
                    Text = "预算:",
                    FontSize = 11,
                    Foreground = FindResource("TextBrush") as Brush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 4, 0),
                });

                var box = new TextBox
                {
                    FontSize = 11,
                    Width = 66,
                    Background = FindResource("SurfaceBrush") as Brush,
                    Foreground = FindResource("TextBrush") as Brush,
                    BorderBrush = FindResource("BorderBrush") as Brush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(4, 3, 4, 3),
                    Text = Math.Clamp(fallback, min, max).ToString(),
                    ToolTip = "思考过程可用的最大 token 数。设得越大思考越充分，但更慢也更费 token",
                };
                box.TextChanged += (s, e) => ApplyAiConfig();

                PnlThinking.Children.Add(box);

                PnlThinking.Children.Add(new TextBlock
                {
                    Text = $"({min}~{max})",
                    FontSize = 10,
                    Foreground = FindResource("TextMutedBrush") as Brush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0),
                });

                _txtBudget = box;
                return;
            }
        }
    }

    /// <summary>思考关闭时把强度控件置灰，避免用户以为设了却没生效。</summary>
    private void SyncThinkingControlsEnabled()
    {
        var thinkingOn = _cmbThinkingMode != null
            ? _cmbThinkingMode.SelectedIndex > 0
            : _chkThinking?.IsChecked == true;

        if (_cmbLevel != null) _cmbLevel.IsEnabled = thinkingOn;
        if (_txtBudget != null)
        {
            _txtBudget.IsEnabled = thinkingOn;
            _txtBudget.Opacity = thinkingOn ? 1.0 : 0.4;
        }
    }

    /// <summary>显示 / 隐藏整行思考设置。</summary>
    private void SetThinkingRowVisible(bool visible)
    {
        var value = visible ? Visibility.Visible : Visibility.Collapsed;
        LblThinking.Visibility = value;
        PnlThinking.Visibility = value;
    }

    /// <summary>读取用户在思考设置区里的当次选择。</summary>
    private ThinkingRequest ReadThinkingRequest(SavedProvider provider)
    {
        var spec = AiThinkingSpecs.GetOrDefault(provider.ThinkingSpecId);
        if (!spec.IsEnabled) return ThinkingRequest.Off;

        ThinkingMode mode;
        if (_cmbThinkingMode != null)
        {
            mode = _cmbThinkingMode.SelectedIndex switch
            {
                1 => ThinkingMode.Enabled,
                2 => ThinkingMode.Auto,
                _ => ThinkingMode.Disabled,
            };
        }
        else
        {
            mode = _chkThinking?.IsChecked == true ? ThinkingMode.Enabled : ThinkingMode.Disabled;
        }

        var level = (_cmbLevel?.SelectedItem as ComboBoxItem)?.Tag as string;

        int? budget = null;
        if (_txtBudget != null && int.TryParse(_txtBudget.Text?.Trim(), out var parsed))
        {
            // 超出厂商允许范围时收敛到边界值，避免把请求打成 400
            budget = Math.Clamp(parsed, spec.BudgetMin ?? 0, spec.BudgetMax ?? int.MaxValue);
        }

        return new ThinkingRequest(mode, level, budget);
    }

    /// <summary>拼装说明文字：厂商说明 + 思考形态提示 + 模型清单来源与勾选数。</summary>
    private static string BuildProviderDescription(SavedProvider provider)
    {
        var parts = new List<string>();

        var registry = AiProviderRegistry.Find(provider.RegistryId);
        if (!string.IsNullOrWhiteSpace(registry?.Description))
            parts.Add(registry!.Description!);

        var spec = AiThinkingSpecs.GetOrDefault(provider.ThinkingSpecId);
        if (!string.IsNullOrWhiteSpace(spec.Note))
            parts.Add(spec.Note!);

        if (provider.Discovered is { } cache)
        {
            var sourceText = cache.Source switch
            {
                ModelListSource.Live => "实时获取",
                ModelListSource.OnlineCatalog => "在线目录",
                ModelListSource.BuiltInCatalog => "内置目录",
                ModelListSource.Manual => "手动添加",
                _ => "未知来源",
            };

            var text = $"模型清单 {cache.Models.Count} 个（{sourceText}）";
            if (!string.IsNullOrWhiteSpace(cache.FailureReason))
                text += $"；{cache.FailureReason}";
            parts.Add(text);
        }

        parts.Add($"已勾选 {provider.EnabledModels.Count} 个模型");

        return string.Join("\n", parts);
    }

    /// <summary>
    /// 确保委托在 UI 线程上执行。
    /// <para>
    /// 聊天管道内部使用 <c>ConfigureAwait(false)</c> 以避免在 I/O 上挂着 UI 上下文，
    /// 因此流式回调<b>可能在线程池线程上触发</b>；而这里累积增量用的 <see cref="StringBuilder"/>
    /// 与界面对应的折叠面板都只能在 UI 线程访问。
    /// </para>
    /// <para>
    /// 曾经因此出现过概率性崩溃：线程池线程在 <c>Append</c> 扩容的同时，
    /// UI 线程在 <c>ToString</c> 拷贝，抛 <c>ArgumentOutOfRangeException(chunkLength)</c>。
    /// 用<b>同步</b>方式切回（而不是 BeginInvoke），是为了保证回调返回时状态已更新完毕，
    /// 不会在流结束后还留下"迟到的"增量去覆盖最终结果。
    /// </para>
    /// </summary>
    private void RunOnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action(); // 常见路径：本就在 UI 线程，零开销
            return;
        }

        Dispatcher.Invoke(action);
    }

    /// <summary>把界面选择同步到 AiService</summary>
    private void ApplyAiConfig()
    {
        var provider = GetSelectedProvider();
        if (provider == null)
        {
            _ai.ApiKey = "";
            _ai.Endpoint = "";
            _ai.Model = "";
            return;
        }

        _ai.ApiKey = TxtApiKey.Password;
        _ai.Endpoint = TxtEndpoint.Text;
        _ai.Model = GetSelectedModelId() ?? "";

        // 协议与思考形态来自服务商，而不是散落的字符串判断
        _ai.Protocol = provider.ProtocolKind;
        _ai.ThinkingSpecId = provider.ThinkingSpecId;

        // 模型能力位：决定温度是否下发
        _ai.SupportsTemperature = GetSelectedModelInfo()?.SupportsTemperature;

        // 用户当次选择的思考设置
        _ai.Thinking = ReadThinkingRequest(provider);
    }

    /// <summary>退出时清空会话以节省Token</summary>
    private void DocScriptImportWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _previewTimer?.Stop();
        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _aiCts = null;
        _messages.Clear();
        _bubbles.Clear();
        _lastGeneratedScript = "";
    }

    #region 预览

    private void TxtScript_TextChanged(object sender, TextChangedEventArgs e)
    {
        _previewTimer?.Stop();
        _previewTimer?.Start();
    }

    /// <summary>上一次已渲染预览的"脚本内容 + 样式"指纹，用于跳过无变化的重复解析。</summary>
    private string? _lastPreviewKey;

    /// <summary>实时预览：解析当前脚本并渲染到左侧</summary>
    private void UpdateLivePreview()
    {
        var script = TxtScript.Text ?? "";

        // 无变化则跳过：整篇重新解析 + 重建 FlowDocument（内含逐块几何渲染）是这条链路里最贵的一步。
        //
        // 样式也一并计入指纹——预览的字体/字号/前景色取自目标编辑器，
        // 若只比较文本，主编辑器改了字体后预览就不会跟着更新。
        var styleKey = _targetEditor == null
            ? "<none>"
            : $"{_targetEditor.Document.FontFamily}|{_targetEditor.Document.FontSize}|{_targetEditor.Document.Foreground}";
        var previewKey = script + "\u0000" + styleKey;

        if (string.Equals(previewKey, _lastPreviewKey, StringComparison.Ordinal)) return;
        _lastPreviewKey = previewKey;

        try
        {
            var parser = new DocScriptParser();
            var (doc, errors) = parser.Parse(script, _targetEditor);
            // 复制基础样式
            if (_targetEditor != null)
            {
                doc.FontFamily = _targetEditor.Document.FontFamily;
                doc.FontSize = _targetEditor.Document.FontSize;
                doc.Foreground = _targetEditor.Document.Foreground;
            }
            LivePreview.Document = doc;

            if (errors.Count > 0)
            {
                TxtStatus.Text = $"⚠ {errors.Count}个错误";
                TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47));
            }
            else
            {
                TxtStatus.Text = "✓ 语法正确";
                TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55));
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "预览异常: " + ex.Message;
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47));
        }
    }

    private void BtnPreview_Click(object sender, RoutedEventArgs e)
    {
        DoParse(showPreview: true);
    }

    #endregion

    #region 导入

    private void BtnInsert_Click(object sender, RoutedEventArgs e)
    {
        DoParse(showPreview: false);
    }

    private void DoParse(bool showPreview)
    {
        var parser = new DocScriptParser();
        var (doc, errors) = parser.Parse(TxtScript.Text, _targetEditor);

        if (errors.Count > 0)
        {
            TxtStatus.Text = $"⚠ {errors.Count}个错误";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x47, 0x47));
            if (showPreview)
                MessageBox.Show($"有{errors.Count}个错误:\n\n{string.Join("\n", errors)}",
                    "预览错误", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            TxtStatus.Text = "✓ 语法正确";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55));
        }

        ResultDocument = doc;

        if (!showPreview)
        {
            if (errors.Count > 0)
            {
                var r = MessageBox.Show($"脚本有{errors.Count}个错误，仍要导入吗？\n\n{string.Join("\n", errors)}",
                    "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }
            DialogResult = true;
        }
        else
        {
            var previewWin = new DocumentPreviewWindow(doc) { Owner = this };
            previewWin.ShowDialog();
        }
    }

    #endregion

    #region AI 对话

    private void TxtUserInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            BtnSend_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void BtnSend_Click(object? sender, RoutedEventArgs e)
    {
        if (_aiBusy) return;
        try
        {
            await SendMessageAsync();
        }
        catch (Exception ex)
        {
            // async void 中未捕获的异常会直达全局未处理异常处理器，这里兜底
            SetBusy(false);
            MessageBox.Show($"发送失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>执行一次发送（流式接收并实时更新气泡）</summary>
    private async Task SendMessageAsync()
    {
        var input = TxtUserInput.Text.Trim();
        if (string.IsNullOrEmpty(input)) return;

        // 同步配置（从界面读取最新的提供商/端点/模型/Key）
        ApplyAiConfig();

        if (string.IsNullOrWhiteSpace(_ai.ApiKey))
        {
            MessageBox.Show("请先填写 API Key", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 首次发送：注入 system prompt（脚本API教程 + 行为约束）
        if (_messages.Count == 0)
        {
            _messages.Add(new ChatMessage
            {
                Role = "system",
                Content = DocScriptPrompt.BuildSystemPrompt(),
            });
        }

        // 附带当前脚本作为上下文（让AI能"保留或修改"）
        var currentScript = TxtScript.Text;
        var userContent = string.IsNullOrEmpty(currentScript)
            ? input
            : $"{input}\n\n[当前编辑区脚本，供参考/修改]\n```\n{currentScript}\n```";
        _messages.Add(new ChatMessage { Role = "user", Content = userContent });

        // UI: 用户气泡
        _bubbles.Add(new ChatBubble
        {
            Text = input,
            BubbleStyle = (Style)FindResource("UserBubble"),
        });
        TxtUserInput.Clear();
        SetBusy(true);
        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _aiCts = new CancellationTokenSource();

        // 助手气泡：流式接收，实时追加内容
        var placeholder = new ChatBubble
        {
            Text = "…",
            BubbleStyle = (Style)FindResource("AiBubble"),
        };
        _bubbles.Add(placeholder);
        ScrollChatToEnd();

        // 流式累积缓冲；UI 更新合并调度（多个增量只在一次调度中刷新，避免绑定频繁重排）
        var reasoningSb = new StringBuilder();
        var contentSb = new StringBuilder();
        var updateQueued = false;
        var streamFinished = false;

        void QueueBubbleUpdate()
        {
            if (streamFinished || updateQueued) return;
            updateQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                updateQueued = false;
                placeholder.Thinking = reasoningSb.ToString();
                placeholder.Text = contentSb.ToString();
                ScrollChatToEnd();
            }));
        }

        try
        {
            var result = await _ai.ChatAsync(
                _messages,
                onReasoningDelta: d => RunOnUiThread(() =>
                {
                    reasoningSb.Append(d);
                    QueueBubbleUpdate();
                }),
                onContentDelta: d => RunOnUiThread(() =>
                {
                    contentSb.Append(d);
                    QueueBubbleUpdate();
                }),
                onNotice: n => RunOnUiThread(() => UpdateStatusHint($"⚠ {n}", success: false)),
                ct: _aiCts.Token);

            streamFinished = true;
            _messages.Add(new ChatMessage { Role = "assistant", Content = result.Content });

            // 提取代码块并自动应用
            // 提取规则在内核（DocScriptExtractor）—— 手机端也要用同一份 ✓
            var code = DocScriptExtractor.ExtractScriptCode(result.Content);
            placeholder.Thinking = result.Reasoning;

            if (!string.IsNullOrEmpty(code))
            {
                _lastGeneratedScript = code;
                TxtScript.Text = code;
                placeholder.Text = $"已生成脚本并应用到编辑区。\n\n{Truncate(result.Content, 600)}";
                UpdateStatusHint($"✓ 已应用脚本（{code.Length} 字符）", success: true);
            }
            else
            {
                // 不再"静默不应用"：明确告知为什么没应用，避免用户以为功能坏了
                placeholder.Text = result.Content + "\n\n⚠ 未识别到脚本内容，已跳过自动应用。";
                UpdateStatusHint(
                    "⚠ 未识别到脚本内容：模型可能未按 ```script 格式输出，或回复被截断。可让模型重新输出，或手动复制到脚本区。",
                    success: false);
            }
            ScrollChatToEnd();
        }
        catch (OperationCanceledException)
        {
            streamFinished = true;
            placeholder.Text = contentSb.Length > 0 ? contentSb.ToString() + "\n\n(已取消)" : "(已取消)";
        }
        catch (Exception ex)
        {
            streamFinished = true;
            placeholder.Text = contentSb.Length > 0 ? contentSb.ToString() + "\n\n❌ " + ex.Message : "❌ " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }


    // 脚本提取（ExtractScriptCode / TrimToScriptBody / IsScriptMarkerLine / LooksLikeScript）
    // 已搬进内核 DocScriptExtractor —— 手机端要共用同一份规则，而它原本是这里的私有静态方法，
    // 手机端拿不到 ✗。行为逐字保留，只改位置与可见性 ✓

    private void BtnApplyCode_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastGeneratedScript))
        {
            MessageBox.Show("暂无可应用的AI生成脚本。请先与AI对话生成内容。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        TxtScript.Text = _lastGeneratedScript;
    }

    private void BtnClearChat_Click(object sender, RoutedEventArgs e)
    {
        _messages.Clear();
        _bubbles.Clear();
        _lastGeneratedScript = "";
        MessageBox.Show("已清空会话，下次发送将开始全新对话（节省Token）。", "提示",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetBusy(bool busy)
    {
        _aiBusy = busy;
        BtnSend.Content = busy ? "生成中…" : "发送";
        BtnSend.IsEnabled = !busy;
        TxtUserInput.IsEnabled = !busy;
    }

    /// <summary>更新状态栏提示（成功=绿，异常=红）</summary>
    private void UpdateStatusHint(string text, bool success)
    {
        TxtStatus.Text = text;
        TxtStatus.Foreground = new SolidColorBrush(success
            ? Color.FromRgb(0x6A, 0x99, 0x55)
            : Color.FromRgb(0xF4, 0x47, 0x47));
    }

    /// <summary>
    /// 让只读气泡文本框不吞掉鼠标滚轮。
    /// TextBox 内部有自己的 ScrollViewer，会把滚轮事件处理掉，
    /// 导致鼠标停在消息上时无法滚动对话记录。这里把滚轮事件转发给上层控件。
    /// </summary>
    private void ChatSelectableText_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;

        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        };
        ((FrameworkElement)sender).RaiseEvent(forwarded);
    }

    /// <summary>复制单条消息的全部文本</summary>
    private void BtnCopyBubble_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ChatBubble bubble)
            return;

        var text = bubble.Text ?? "";
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            Clipboard.SetText(text);
            UpdateStatusHint("✓ 已复制该条消息", true);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ScrollChatToEnd()
    {
        // 等布局更新后滚动到底部
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ChatScroll.ScrollToBottom();
        }), DispatcherPriority.Background);
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";

    #endregion

    #region 其他按钮

    private void BtnLoadExample_Click(object sender, RoutedEventArgs e)
    {
        TxtScript.Text = DocScriptPrompt.GetExampleScript();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void BtnCopyApi_Click(object sender, RoutedEventArgs e)
    {
        var text = DocScriptPrompt.GetApiTutorialText();
        try
        {
            Clipboard.SetText(text);
            TxtStatus.Text = "✓ API教程已复制到剪贴板";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55));
        }
        catch
        {
            MessageBox.Show("复制失败，请手动选择文本复制。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    #endregion

}
