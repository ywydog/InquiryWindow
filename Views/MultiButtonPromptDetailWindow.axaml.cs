using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Controls;
using ClassIsland.Shared;
using ClassIsland.Shared.Helpers;
using FluentAvalonia.UI.Controls;
using InquiryWindow.Helpers;
using InquiryWindow.Models;
using InquiryWindow.Services;
using InquiryWindow.Views;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.Views;

/// <summary>
/// 多按钮询问 · 详细设置（独立窗口）。
/// 参照 <c>multi-button-prompt-detailed-window.html</c> 设计稿：
/// <list type="bullet">
///   <item>左侧：窗口设置（弹窗基础 / 倒计时 / 弹窗行为 / 窗口大小 / 交互融合）</item>
///   <item>中间：按钮列表</item>
///   <item>右侧：按钮详情（Action 链）</item>
/// </list>
/// 触发方式参考 <c>YesNoDialogRuleSettingsControl.ShowSettingsButton_OnClick</c>：
/// 由设置面板里的"打开详细设置"按钮通过 <see cref="OpenAsync"/> 弹出本窗口。
/// </summary>
public partial class MultiButtonPromptDetailWindow : MyWindow, INotifyPropertyChanged
{
    /// <summary>
    /// 当前正在编辑的设置对象（与 <see cref="MultiButtonPromptSettingsControl"/> 共享同一实例，
    /// 因此窗口内的修改会自动反映回原设置的"打开"按钮所在的抽屉中）。
    /// </summary>
    public MultiButtonPromptSettings Settings { get; private set; } = null!;

    private readonly ILogger? _logger;

    /// <summary>
    /// 打开窗口时的设置快照。用户点「取消」（或直接关闭窗口）时用它回滚，
    /// 让本窗口内的修改不残留到共享的 <see cref="MultiButtonPromptSettings"/> 实例。
    /// </summary>
    private MultiButtonPromptSettings? _snapshot;

    /// <summary>用户是否点了「保存」。未保存时窗口关闭会触发快照回滚。</summary>
    private bool _committed;

    /// <summary>窗口已关闭，忽略延迟回调。</summary>
    private bool _closed;

    private MultiButtonPromptButton? _activeButton;

    /// <summary>
    /// 当前选中的按钮（供右侧详情面板绑定）。
    /// 由于本类继承自 <see cref="MyWindow"/>（非 <c>ObservableObject</c>），
    /// 不能用 <c>[ObservableProperty]</c>，这里手动实现 <see cref="INotifyPropertyChanged"/>。
    /// </summary>
    public MultiButtonPromptButton? ActiveButton
    {
        get => _activeButton;
        set
        {
            if (ReferenceEquals(_activeButton, value)) return;
            _activeButton = value;
            OnPropertyChanged(nameof(ActiveButton));
        }
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    // ===== 弹窗图标：转发到 Settings.Icon，供本页 XAML 双向绑定 =====
    /// <summary>
    /// 弹窗图标表达式。直接转发 <see cref="Settings"/> 的 <c>Icon</c>，
    /// 避免 XAML 里对 <c>Settings.Icon</c> 的深层路径双向绑定失效。
    /// </summary>
    public string WindowIcon
    {
        get => Settings?.Icon ?? string.Empty;
        set
        {
            if (Settings is null || Settings.Icon == value) return;
            Settings.Icon = value;
        }
    }

    /// <summary>由 <see cref="IconExpressionService"/> 解析出的图标，供预览渲染。</summary>
    public FAIconSource? WindowIconSource => IconExpressionService.Resolve(WindowIcon);

    // ===== 窗口背景：缩略图预览 =====
    private Bitmap? _backgroundPreview;

    /// <summary>被替换下来的旧预览图，统一在窗口关闭时释放。</summary>
    private readonly List<Bitmap> _retiredBackgroundPreviews = new();

    /// <summary>
    /// 窗口背景的缩略图（用于"窗口背景"卡片内的预览）。路径为空或加载失败时为 null。
    /// 监听 <see cref="Settings"/> 的 <c>BackgroundImagePath</c> 变化自动刷新。
    /// </summary>
    public Bitmap? BackgroundPreview
    {
        get => _backgroundPreview;
        private set
        {
            if (ReferenceEquals(_backgroundPreview, value)) return;
            if (_backgroundPreview is not null)
            {
                _retiredBackgroundPreviews.Add(_backgroundPreview);
            }
            _backgroundPreview = value;
            OnPropertyChanged(nameof(BackgroundPreview));
            OnPropertyChanged(nameof(HasBackgroundPreview));
        }
    }

    /// <summary>是否有可用的背景预览图（用于 Image 控件的 IsVisible 绑定）。</summary>
    public bool HasBackgroundPreview => _backgroundPreview is not null;

    // ===== 拖拽排序：实现见 ButtonDragDropHandler（与设置面板共用） =====
    private ButtonDragDropHandler? _buttonDragDrop;

    public MultiButtonPromptDetailWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 用指定的设置构造窗口。窗口的 <see cref="DataContext"/> 设为自身，
    /// 方便 XAML 直接 <c>{Binding Settings.Title}</c>。
    /// </summary>
    public MultiButtonPromptDetailWindow(MultiButtonPromptSettings settings) : this()
    {
        _logger = IAppHost.GetService<ILoggerFactory>().CreateLogger("InquiryWindow.MultiButtonPromptDetailWindow");
        Settings = settings;
        _snapshot = TryCreateSnapshot(settings);
        _buttonDragDrop = new ButtonDragDropHandler(
            () => Settings.Buttons,
            ex => _logger?.LogError(ex, "[多按钮详细设置] 按钮列表拖拽排序失败。"));
        // 监听 BackgroundImagePath 变化，刷新缩略图
        Settings.PropertyChanged += OnSettingsPropertyChanged;
        Settings.Buttons.CollectionChanged += OnButtonsCollectionChanged;
        DataContext = this;
    }

    /// <summary>
    /// 深拷贝一份设置用于「取消」回滚。拷贝失败时返回 null（此时取消只关闭窗口，不回滚）。
    /// </summary>
    private MultiButtonPromptSettings? TryCreateSnapshot(MultiButtonPromptSettings settings)
    {
        try
        {
            return ConfigureFileHelper.CopyObject(settings);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[多按钮详细设置] 创建设置快照失败，「取消」将无法回滚修改。");
            return null;
        }
    }

    /// <summary>
    /// 把共享设置恢复到打开窗口时的状态。
    /// 只逐项赋值，不整体替换 <see cref="MultiButtonPromptSettings.Buttons"/> 集合实例，
    /// 避免仍在绑定旧集合的 UI 失联。
    /// </summary>
    private void RestoreSnapshot()
    {
        if (_snapshot is null) return;

        var snapshot = _snapshot;
        Settings.Title = snapshot.Title;
        Settings.Prompt = snapshot.Prompt;
        Settings.SubPrompt = snapshot.SubPrompt;
        Settings.Icon = snapshot.Icon;
        Settings.UseCustomWindowSize = snapshot.UseCustomWindowSize;
        Settings.CustomWindowWidth = snapshot.CustomWindowWidth;
        Settings.CustomWindowHeight = snapshot.CustomWindowHeight;
        Settings.IsTopmost = snapshot.IsTopmost;
        Settings.IsMarkdownRendered = snapshot.IsMarkdownRendered;
        Settings.IsAutoExecuteEnabled = snapshot.IsAutoExecuteEnabled;
        Settings.AutoExecuteSeconds = snapshot.AutoExecuteSeconds;
        Settings.CountdownBarStyleIndex = snapshot.CountdownBarStyleIndex;
        Settings.BackgroundImagePath = snapshot.BackgroundImagePath;
        Settings.BackgroundImageMode = snapshot.BackgroundImageMode;
        Settings.IsInteractiveFusion = snapshot.IsInteractiveFusion;

        Settings.Buttons.Clear();
        foreach (var button in snapshot.Buttons)
        {
            Settings.Buttons.Add(button);
        }

        // 按钮集合重建后会夹紧索引，需要在最后恢复自动执行目标。
        Settings.AutoExecuteTargetIndex = Math.Clamp(
            snapshot.AutoExecuteTargetIndex, 0, Settings.Buttons.Count);

        _logger?.LogInformation("[多按钮详细设置] 已放弃未保存的修改，设置恢复为打开窗口时的快照。");
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;

        switch (e.PropertyName)
        {
            case nameof(MultiButtonPromptSettings.BackgroundImagePath):
                ReloadBackgroundPreview();
                break;
            case nameof(MultiButtonPromptSettings.Icon):
                // 图标表达式变化 → 刷新本页预览（选择器自身预览由控件内部维护）。
                OnPropertyChanged(nameof(WindowIcon));
                OnPropertyChanged(nameof(WindowIconSource));
                break;
        }
    }

    private void ReloadBackgroundPreview()
    {
        BackgroundPreview = LoadBitmapFromPath(Settings.BackgroundImagePath);
    }

    /// <summary>
    /// 从绝对路径加载图片用于预览。返回 null 表示无图 / 加载失败。
    /// 预览图最大宽度 480 DIP，避免加载超大原图拖慢设置页。
    /// </summary>
    private static Bitmap? LoadBitmapFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            using var stream = System.IO.File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, 480);
        }
        catch
        {
            return null;
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _logger?.LogInformation("[多按钮详细设置] 显示「多按钮询问 · 详细设置」窗口，开始加载按钮列表。");
        // 窗口加载时刷新一次列表 + 背景预览
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            RefreshList();
            ReloadBackgroundPreview();
        }, DispatcherPriority.Background);
    }

    private void RefreshList()
    {
        _logger?.LogInformation("[多按钮详细设置] 开始刷新按钮列表，Buttons.Count={Count}, ButtonList={ButtonList}, ButtonCountLabel={ButtonCountLabel}",
            Settings.Buttons.Count, ButtonList is null ? "null" : "ok", ButtonCountLabel is null ? "null" : "ok");
        if (ButtonList is null)
        {
            _logger?.LogWarning("[多按钮详细设置] ButtonList 为 null，无法加载按钮列表（x:Name 字段未被生成/绑定）。");
            return;
        }
        // 列表源用 Settings.Buttons（同一个 ObservableCollection）
        ButtonList.ItemsSource = Settings.Buttons;
        UpdateButtonCount();
        if (Settings.Buttons.Count > 0)
        {
            ButtonList.SelectedIndex = 0;
        }
        _logger?.LogInformation("[多按钮详细设置] 按钮列表刷新完成，共 {Count} 个按钮。", Settings.Buttons.Count);
    }

    private void UpdateButtonCount()
    {
        if (ButtonCountLabel is not null)
        {
            ButtonCountLabel.Text = $"({Settings.Buttons.Count})";
        }
    }

    private void OnButtonsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_closed) return;

        UpdateButtonCount();

        if (ActiveButton is not null && !Settings.Buttons.Contains(ActiveButton))
        {
            ShowEmptyDetail();
        }

        // 搜索框有内容时列表源是过滤后的快照，集合增删后必须重新生成。
        ApplySearchFilter();
    }

    private void ShowEmptyDetail()
    {
        ActiveButton = null;
        if (ButtonList is not null)
        {
            ButtonList.SelectedItem = null;
        }
        if (PlaceholderView is not null) PlaceholderView.IsVisible = true;
        if (DetailView is not null) DetailView.IsVisible = false;
    }

    private void ApplySearchFilter()
    {
        if (ButtonList is null || Settings is null) return;

        var q = (SearchBox?.Text ?? string.Empty).Trim();
        IReadOnlyList<MultiButtonPromptButton> items = string.IsNullOrEmpty(q)
            ? Settings.Buttons
            : Settings.Buttons
                .Where(b => b.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();

        ButtonList.ItemsSource = items;

        if (ActiveButton is not null && items.Contains(ActiveButton))
        {
            ButtonList.SelectedItem = ActiveButton;
        }
        else if (ActiveButton is not null)
        {
            // 当前详情不在这批筛选结果里：清空选中，避免右侧仍显示被过滤掉的按钮。
            ShowEmptyDetail();
        }
    }

    private void OnButtonListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ButtonList?.SelectedItem is MultiButtonPromptButton btn)
        {
            ActiveButton = btn;
            if (PlaceholderView is not null) PlaceholderView.IsVisible = false;
            if (DetailView is not null) DetailView.IsVisible = true;
            _logger?.LogInformation("[多按钮详细设置] 选中按钮 \"{Name}\"，已切换到按钮详情视图。", btn.Name);
        }
        else
        {
            ActiveButton = null;
            if (PlaceholderView is not null) PlaceholderView.IsVisible = true;
            if (DetailView is not null) DetailView.IsVisible = false;
            _logger?.LogDebug("[多按钮详细设置] 未选中任何按钮，显示空状态占位视图。");
        }
    }

    private void OnAddButtonClick(object? sender, RoutedEventArgs e)
    {
        var id = Settings.Buttons.Count + 1;
        var btn = new MultiButtonPromptButton
        {
            Name = "新按钮 " + id,
            Icon = IconExpressionService.DefaultExpression
        };
        Settings.Buttons.Add(btn);
        if (ButtonCountLabel is not null)
        {
            ButtonCountLabel.Text = $"({Settings.Buttons.Count})";
        }
        _logger?.LogInformation("[多按钮详细设置] 添加按钮 \"{Name}\"，当前共 {Count} 个按钮，ButtonList={ButtonList}。",
            btn.Name, Settings.Buttons.Count, ButtonList is null ? "null" : "ok");
        // ButtonList 为 null 时 SelectedItem 赋值会抛 NullReferenceException，这里防御一下。
        if (ButtonList is null)
        {
            _logger?.LogWarning("[多按钮详细设置] 添加按钮时 ButtonList 为 null，无法选中新按钮。");
            return;
        }

        // 新建按钮通常不匹配当前搜索词；清空搜索，保证新按钮可见并被选中。
        if (!string.IsNullOrEmpty(SearchBox?.Text))
        {
            SearchBox.Text = string.Empty;
        }
        ButtonList.SelectedItem = btn;
    }

    private void OnDeleteButtonClick(object? sender, RoutedEventArgs e)
    {
        if (ActiveButton is null) return;
        if (Settings.Buttons.Count <= 1) return;
        var removedName = ActiveButton.Name;
        Settings.Buttons.Remove(ActiveButton);
        ShowEmptyDetail();
        _logger?.LogInformation("[多按钮详细设置] 删除按钮 \"{Name}\"，剩余 {Count} 个按钮。", removedName, Settings.Buttons.Count);
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        ApplySearchFilter();
    }

    // ===== 窗口背景：浏览 / 清除 =====

    private async void OnBrowseBackgroundImageClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Control control) return;
            var topLevel = TopLevel.GetTopLevel(control);
            if (topLevel is null) return;

            var storage = topLevel.StorageProvider;
            var startLocation = await TryGetStartLocationAsync(storage, Settings.BackgroundImagePath);

            var fileType = new FilePickerFileType("图片")
            {
                Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" },
                AppleUniformTypeIdentifiers = new[] { "public.image" },
                MimeTypes = new[] { "image/png", "image/jpeg", "image/webp", "image/bmp" }
            };

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景图片",
                AllowMultiple = false,
                FileTypeFilter = new[] { fileType },
                SuggestedStartLocation = startLocation
            });

            if (files.Count > 0)
            {
                var path = files[0].TryGetLocalPath();
                if (!string.IsNullOrEmpty(path))
                {
                    Settings.BackgroundImagePath = path;
                    // PropertyChanged 监听会自动刷新预览
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[多按钮详细设置] 选择背景图片失败。");
        }
    }

    private void OnClearBackgroundImageClick(object? sender, RoutedEventArgs e)
    {
        Settings.BackgroundImagePath = string.Empty;
    }

    /// <summary>
    /// 尝试把已有路径所在的目录作为文件选择器的起始位置。
    /// 路径无效时返回 null（让系统决定起始目录）。
    /// </summary>
    private static async Task<IStorageFolder?> TryGetStartLocationAsync(IStorageProvider storage, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return null;
            return await storage.TryGetFolderFromPathAsync(new Uri(dir));
        }
        catch
        {
            return null;
        }
    }

    // ===== 按钮列表拖拽：实现见 ButtonDragDropHandler（与设置面板共用） =====

    private void OnButtonDragHandlePressed(object? sender, PointerPressedEventArgs e) =>
        _buttonDragDrop?.OnHandlePressed(sender, e);

    private void OnButtonDragHandleReleased(object? sender, PointerReleasedEventArgs e) =>
        _buttonDragDrop?.OnHandleReleased(sender, e);

    private void OnButtonDragHandleMoved(object? sender, PointerEventArgs e) =>
        _buttonDragDrop?.OnHandleMoved(sender, e);

    private void OnButtonListDragOver(object? sender, DragEventArgs e) =>
        _buttonDragDrop?.OnListDragOver(sender, e);

    private void OnButtonListDrop(object? sender, DragEventArgs e) =>
        _buttonDragDrop?.OnListDrop(sender, e);

    private void OnButtonItemDragOver(object? sender, DragEventArgs e) =>
        _buttonDragDrop?.OnItemDragOver(sender, e);

    private void OnButtonItemDrop(object? sender, DragEventArgs e) =>
        _buttonDragDrop?.OnItemDrop(sender, e);

    /// <summary>
    /// 「操作验证」里"配置/修改凭据"按钮：调用 ClassIsland 的 AuthorizeService 创建/修改本按钮的凭据。
    /// 使用 AuthorizeService 内置的 AuthorizeWindow（桌面端支持，Android 不支持创建 Window）。
    /// </summary>
    private async void OnConfigureVerificationClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (ActiveButton is null) return;

            // 桌面端：AuthorizeService 用 AuthorizeWindow（Window）承载，owner 取当前详情窗口。
            var authorizeService = IAppHost.TryGetService<ClassIsland.Core.Abstractions.Services.IAuthorizeService>();
            if (authorizeService is null)
            {
                await CommonTaskDialogs.ShowDialog(
                    "无法使用操作验证",
                    "ClassIsland 的 AuthorizeService 不可用，请确认运行环境支持。",
                    this);
                return;
            }

            try
            {
                var credential = await authorizeService.SetupCredentialStringAsync(
                    string.IsNullOrWhiteSpace(ActiveButton.CredentialString) ? null : ActiveButton.CredentialString,
                    this);
                if (!string.IsNullOrEmpty(credential))
                {
                    ActiveButton.CredentialString = credential;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[多按钮详细设置] 配置操作验证凭据失败，按钮={Button}。", ActiveButton.Name);
                await CommonTaskDialogs.ShowDialog(
                    "配置凭据失败",
                    $"配置操作验证凭据时发生错误：{ex.Message}",
                    this);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[多按钮详细设置] 打开操作验证配置时发生未处理异常。");
        }
    }

    private async void OnPreviewClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            // 预览模式：复用运行时窗口，但由 ViewModel 保证只关闭窗口、不执行 Action / 倒计时。
            var vm = new ViewModels.MultiButtonPromptViewModel(
                Settings,
                IAppHost.GetService<ClassIsland.Core.Abstractions.Services.IActionService>(),
                IAppHost.GetService<Microsoft.Extensions.Logging.ILogger<ViewModels.MultiButtonPromptViewModel>>(),
                isPreviewMode: true);

            var win = new MultiButtonPromptWindow
            {
                WindowTitle = "预览 - 多按钮询问",
                DataContext = vm
            };
            try
            {
                await win.ShowDialogCompat(this);
            }
            finally
            {
                // 正常关闭时 OnClosed 已清理；这里兜底显示失败的情况。
                vm.Cleanup();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[多按钮详细设置] 打开多按钮询问预览失败。");
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        // 设置页保存机制由 ActionSettingsControlBase / SettingsPageBase 统一处理，
        // 本窗口内的修改是 in-place 改的（共享同一 Settings 实例），所以这里仅标记提交并关闭。
        _committed = true;
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        // 不提交，OnClosed 会用打开窗口时的快照恢复设置。
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        // 未点「保存」就关闭（取消 / 标题栏 X）时，放弃本次窗口内的全部修改。
        if (!_committed)
        {
            try
            {
                RestoreSnapshot();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "[多按钮详细设置] 回滚未保存的设置修改失败。");
            }
        }

        // 解除订阅，避免 Settings 持有本窗口引用导致泄漏
        if (Settings is not null)
        {
            Settings.PropertyChanged -= OnSettingsPropertyChanged;
            Settings.Buttons.CollectionChanged -= OnButtonsCollectionChanged;
        }
        _backgroundPreview?.Dispose();
        _backgroundPreview = null;
        foreach (var retired in _retiredBackgroundPreviews)
        {
            retired.Dispose();
        }
        _retiredBackgroundPreviews.Clear();
        base.OnClosed(e);
    }

    /// <summary>
    /// 弹出本窗口。owner 不存在时回退到 Show()。
    /// </summary>
    public async Task ShowDialogCompat()
    {
        var owner = AppBase.Current.GetRootWindow();
        ClampToWorkingArea(owner as Window);
        if (owner is Window windowOwner)
        {
            await ShowDialog<object?>(windowOwner);
        }
        else
        {
            var tcs = new TaskCompletionSource<object?>();
            void OnClosed(object? s, EventArgs e)
            {
                Closed -= OnClosed;
                tcs.TrySetResult(null);
            }
            Closed += OnClosed;
            Show();
            await tcs.Task;
        }
    }

    /// <summary>
    /// 初始宽高（1240×550）在 1080p 高缩放或小屏幕上可能超出工作区，
    /// 打开前按屏幕工作区收缩，避免窗口一出现就有一部分在屏幕外。
    /// </summary>
    private void ClampToWorkingArea(Window? reference)
    {
        try
        {
            var screen = (reference is not null ? Screens.ScreenFromWindow(reference) : null) ?? Screens.Primary;
            if (screen is null)
            {
                return;
            }

            var scaling = reference?.RenderScaling ?? RenderScaling;
            if (scaling <= 0)
            {
                scaling = 1.0;
            }

            var maxWidth = screen.WorkingArea.Width / scaling;
            var maxHeight = screen.WorkingArea.Height / scaling;

            // 最小尺寸也不能超过工作区，否则窗口无法完整显示。
            MinWidth = Math.Min(MinWidth, maxWidth);
            MinHeight = Math.Min(MinHeight, maxHeight);
            Width = Math.Min(Width, maxWidth);
            Height = Math.Min(Height, maxHeight);
        }
        catch (Exception)
        {
            // 取屏幕信息失败时保持 XAML 默认尺寸。
        }
    }
}
