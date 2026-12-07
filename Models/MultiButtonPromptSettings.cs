using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json.Serialization;
using ClassIsland.Core.Icons;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using InquiryWindow.Services;

namespace InquiryWindow.Models;

/// <summary>
/// 多按钮询问 Action 的设置。
/// </summary>
public partial class MultiButtonPromptSettings : ObservableObject, IJsonOnDeserialized
{
    /// <summary>
    /// 窗口标题：显示在弹窗顶部的小标题，同时作为 OS 窗口标题。
    /// </summary>
    [ObservableProperty]
    private string _title = "ClassIsland - 多按钮询问";

    /// <summary>窗口内主提示文本。</summary>
    [ObservableProperty]
    private string _prompt = "请选择";

    /// <summary>副提示文本（可空）。</summary>
    [ObservableProperty]
    private string _subPrompt = string.Empty;

    /// <summary>
    /// 窗口图标表达式（宿主协议）：<c>fluent("…")</c> / <c>lucide("…")</c> / <c>img("…")</c>，
    /// 显示在弹窗主标题左侧。与 InquiryWindowActionSettings 的 ShowIcon 无关，MultiButtonPrompt 总显示。
    /// 历史数据里的单个字形字符同样可用，由 <see cref="IconExpressionService"/> 兼容解析。
    /// </summary>
    [ObservableProperty]
    private string _icon = IconExpressionService.FormatExpression("fluent", FluentIcons.ChatMultipleRegular);

    /// <summary>由 <see cref="Icon"/> 解析出的图标源，供 XAML 直接绑定渲染。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FAIconSource? IconSource => IconExpressionService.Resolve(Icon);

    partial void OnIconChanged(string? oldValue, string newValue)
    {
        OnPropertyChanged(nameof(IconSource));
        IconExpressionService.LogIconChange("多按钮询问·弹窗图标", oldValue, newValue);
    }

    /// <summary>
    /// JSON 反序列化完成后迁移旧版本写入的 Segoe 码点（窗口图标与各按钮图标）。
    /// 按钮自身的 <see cref="MultiButtonPromptButton.OnDeserialized"/> 已处理过一次，
    /// 这里再走一遍是为了兼容旧数据里按钮集合被整体赋值、未触发回调的情况。
    /// </summary>
    public void OnDeserialized()
    {
        // 手改 JSON 可能留下 null 项，先剔除，避免后续遍历 / 下拉框构建空引用。
        for (var i = Buttons.Count - 1; i >= 0; i--)
        {
            if (Buttons[i] is null)
            {
                Buttons.RemoveAt(i);
            }
        }

        if (IconMigration.TryMigrate(Icon, out var migratedIcon))
        {
            Icon = migratedIcon;
        }

        foreach (var button in Buttons)
        {
            if (IconMigration.TryMigrate(button.Icon, out var migratedButtonIcon))
            {
                button.Icon = migratedButtonIcon;
            }
        }
    }

    /// <summary>
    /// 是否强制使用自定义窗口大小。默认 false（沿用默认 500×280）。
    /// 开启后 <see cref="CustomWindowWidth"/> / <see cref="CustomWindowHeight"/> 生效。
    /// </summary>
    [ObservableProperty]
    private bool _useCustomWindowSize;

    /// <summary>自定义窗口宽度（DIP）。仅在 <see cref="UseCustomWindowSize"/> 为 true 时生效。</summary>
    [ObservableProperty]
    private double _customWindowWidth = 500;

    /// <summary>自定义窗口高度（DIP）。仅在 <see cref="UseCustomWindowSize"/> 为 true 时生效。</summary>
    [ObservableProperty]
    private double _customWindowHeight = 280;

    /// <summary>
    /// 窗口是否置顶（始终位于最上层）。默认 true。
    /// </summary>
    [ObservableProperty]
    private bool _isTopmost = true;

    /// <summary>
    /// 窗口文本是否按 Markdown 渲染（主提示、副提示、按钮副提示等）。
    /// 默认 true。
    /// </summary>
    [ObservableProperty]
    private bool _isMarkdownRendered = true;

    private ObservableCollection<MultiButtonPromptButton> _buttons = new();

    /// <summary>已订阅 Name 变化、用于同步自动执行下拉显示名的按钮。</summary>
    private readonly HashSet<MultiButtonPromptButton> _trackedTargetButtons = new();

    /// <summary>
    /// 按钮集合（按显示顺序）。
    /// setter 仍保留以兼容 ConfigureFileHelper 的 JSON 反序列化（整体赋值）。
    /// 反序列化之外请通过 Add/Remove 变更集合，**不要**整体替换，否则持旧引用的代码
    /// （包括弹窗 ViewModel）会看不到新数据。
    /// </summary>
    public ObservableCollection<MultiButtonPromptButton> Buttons
    {
        get => _buttons;
        set
        {
            if (ReferenceEquals(_buttons, value)) return;

            // 反序列化会走 setter 整体替换集合，必须把 CollectionChanged 订阅迁移到新集合，
            // 否则 AutoExecuteTargets 无法随按钮增删自动刷新。
            if (_buttons is not null)
            {
                _buttons.CollectionChanged -= OnButtonsCollectionChanged;
            }
            _buttons = value ?? new ObservableCollection<MultiButtonPromptButton>();
            for (var i = _buttons.Count - 1; i >= 0; i--)
            {
                if (_buttons[i] is null)
                {
                    _buttons.RemoveAt(i);
                }
            }
            _buttons.CollectionChanged += OnButtonsCollectionChanged;

            // 整体替换后重建"自动执行"目标下拉，并把索引夹到合法范围。
            OnButtonsCollectionChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 是否启用自动执行（到时间后自动触发指定按钮的 Action 链或"无事发生"）。默认 false。
    /// </summary>
    [ObservableProperty]
    private bool _isAutoExecuteEnabled;

    /// <summary>
    /// 自动执行等待秒数。需与 <see cref="IsAutoExecuteEnabled"/> 配合使用。
    /// </summary>
    [ObservableProperty]
    private double _autoExecuteSeconds = 5;

    /// <summary>
    /// 自动执行下拉框中当前选中项在 <see cref="AutoExecuteTargets"/> 里的索引。
    /// 取值范围 [0, Buttons.Count]：
    /// <list type="bullet">
    ///   <item>[0, Buttons.Count - 1]：对应 <see cref="Buttons"/> 中的真实按钮</item>
    ///   <item>Buttons.Count：末尾的"无事发生"占位</item>
    /// </list>
    /// </summary>
    [ObservableProperty]
    private int _autoExecuteTargetIndex;

    /// <summary>
    /// 自动执行倒计时的进度条样式（0=线性条，1=环形，2=隐藏）。默认 0（线性条）。
    /// 与「详细设置」中进度条样式下拉框的 SelectedIndex 直接绑定。
    /// </summary>
    [ObservableProperty]
    private int _countdownBarStyleIndex;

    /// <summary>
    /// 窗口背景图片绝对路径；空字符串 / null 表示不使用图片背景（使用纯色背景）。
    /// 支持 PNG / JPG / JPEG / WEBP / BMP。文件不存在或加载失败时降级到纯色背景。
    /// </summary>
    [ObservableProperty]
    private string _backgroundImagePath = string.Empty;

    /// <summary>
    /// 背景图片缩放模式（0=Cover 覆盖，1=Contain 包含，2=Stretch 拉伸，3=Tile 平铺）。
    /// 存为 int 索引方便 XAML 的 ComboBox SelectedIndex 直接绑定。
    /// </summary>
    [ObservableProperty]
    private int _backgroundImageMode;

    /// <summary>
    /// 自动执行下拉框的可选项集合（运行时由 <see cref="Buttons"/> + 末尾"无事发生"占位生成）。
    /// 运行时派生数据，不参与 JSON 持久化；反序列化后由 <see cref="Buttons"/> 的 setter 重建，
    /// 若序列化/反序列化会追加导致下拉重复错位，故标记 [JsonIgnore]。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ObservableCollection<AutoExecuteTarget> AutoExecuteTargets { get; } = new();

    /// <summary>
    /// 是否启用「交互融合」显示模式：开启后把多按钮询问内容融合到 ClassIsland 主界面
    /// 覆盖层显示（而非打开独立窗口）。默认 false。该开关在「详细设置」窗口中配置。
    /// </summary>
    [ObservableProperty]
    private bool _isInteractiveFusion;

    public MultiButtonPromptSettings()
    {
        Buttons.CollectionChanged += OnButtonsCollectionChanged;
        PropertyChanged += OnSelfPropertyChanged;
        Buttons.Add(new MultiButtonPromptButton
        {
            Name = "执行",
            Icon = IconExpressionService.FormatExpression("fluent", FluentIcons.CheckmarkRegular)
        });
        Buttons.Add(new MultiButtonPromptButton
        {
            Name = "取消",
            Icon = IconExpressionService.FormatExpression("fluent", FluentIcons.DismissRegular)
        });
        RebuildAutoExecuteTargets();
        AutoExecuteTargetIndex = 0;
    }

    /// <summary>
    /// 启用自动执行时，自动选一个真实按钮（如果存在），保证下拉框不会是"无事发生"。
    /// 之后用户可以再手动改成"无事发生"。
    /// </summary>
    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsAutoExecuteEnabled) && IsAutoExecuteEnabled)
        {
            // 如果当前选中的是"无事发生"（索引 == Buttons.Count），或者索引越界，
            // 就回退到第一个真实按钮（索引 0）。Buttons 为空时仍然会选到"无事发生"占位。
            if (AutoExecuteTargetIndex < 0 || AutoExecuteTargetIndex >= Buttons.Count)
            {
                AutoExecuteTargetIndex = 0;
            }
        }
    }

    /// <summary>
    /// 当 <see cref="Buttons"/> 集合变化时，刷新 <see cref="AutoExecuteTargets"/>，
    /// 并把 <see cref="AutoExecuteTargetIndex"/> 夹到 [0, Buttons.Count] 合法范围。
    /// </summary>
    private void OnButtonsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildAutoExecuteTargets();

        if (AutoExecuteTargetIndex < 0 || AutoExecuteTargetIndex > Buttons.Count)
        {
            // 集合清空时唯一可选的就是"无事发生"（索引 0）；非空时默认选第一个真实按钮。
            AutoExecuteTargetIndex = 0;
        }
    }

    private void RebuildAutoExecuteTargets()
    {
        foreach (var button in _trackedTargetButtons)
        {
            button.PropertyChanged -= OnTargetButtonPropertyChanged;
        }
        _trackedTargetButtons.Clear();

        AutoExecuteTargets.Clear();
        for (int i = 0; i < Buttons.Count; i++)
        {
            var button = Buttons[i];
            if (_trackedTargetButtons.Add(button))
            {
                button.PropertyChanged += OnTargetButtonPropertyChanged;
            }

            AutoExecuteTargets.Add(new AutoExecuteTarget
            {
                Name = button.Name,
                IsNoAction = false,
                ButtonIndex = i,
            });
        }
        AutoExecuteTargets.Add(new AutoExecuteTarget
        {
            Name = "无事发生",
            IsNoAction = true,
            ButtonIndex = -1,
        });
    }

    /// <summary>
    /// 按钮重命名时同步下拉框里的显示名，避免「自动执行目标」仍显示旧名称。
    /// </summary>
    private void OnTargetButtonPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MultiButtonPromptButton.Name) ||
            sender is not MultiButtonPromptButton button)
        {
            return;
        }

        var index = Buttons.IndexOf(button);
        if (index >= 0 && index < AutoExecuteTargets.Count)
        {
            AutoExecuteTargets[index].Name = button.Name;
        }
    }
}
