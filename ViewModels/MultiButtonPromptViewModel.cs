using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using InquiryWindow.Models;
using InquiryWindow.Services;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.ViewModels;

/// <summary>
/// 多按钮询问弹窗的 ViewModel。
/// 按下任一按钮 → 关闭弹窗并按顺序执行该按钮的 Action 链（过程不再向用户询问）。
/// </summary>
public partial class MultiButtonPromptViewModel : CountdownPresentation
{
    public ObservableCollection<MultiButtonPromptButton> Buttons { get; }

    public string Title { get; }

    public string Prompt { get; }

    public string SubPrompt { get; }

    /// <summary>
    /// 弹窗图标（由 <see cref="MultiButtonPromptSettings.Icon"/> 表达式经
    /// <see cref="IconExpressionService"/> 解析），为空时弹窗不显示图标。
    /// </summary>
    public FAIconSource? IconSource => IconExpressionService.Resolve(_settings.Icon);

    private readonly IActionService _actionService;
    private readonly ILogger<MultiButtonPromptViewModel> _logger;
    private readonly MultiButtonPromptSettings _settings;
    private readonly bool _isPreviewMode;

    /// <summary>
    /// 是否为设置页的纯预览模式。预览只展示外观，点击按钮只关闭预览窗口，
    /// 不执行 Action 链、不进行身份验证，也不启动任何倒计时。
    /// </summary>
    public bool IsPreviewMode => _isPreviewMode;

    private SmoothCountdown? _autoExecuteCountdown;

    /// <summary>交互倒计时计时器（弹窗打开后统一递减各按钮的剩余锁定秒数）。</summary>
    private DispatcherTimer? _interactionCountdownTimer;

    /// <summary>正在执行某个按钮（含操作验证 / Action 链），防止自动执行与手动点击并发。</summary>
    private bool _isExecuting;

    /// <summary>窗口已关闭，忽略延迟回调与后续执行请求。</summary>
    private bool _isCleanedUp;

    // ===== 窗口背景 =====
    private Bitmap? _backgroundImage;

    /// <summary>被新背景替换下来的旧位图，统一在窗口关闭时释放，避免渲染线程仍在使用时提前 Dispose。</summary>
    private readonly List<Bitmap> _retiredBackgroundImages = new();

    /// <summary>窗口背景图片。null 时弹窗降级为纯色背景。</summary>
    public Bitmap? BackgroundImage
    {
        get => _backgroundImage;
        set
        {
            if (ReferenceEquals(_backgroundImage, value)) return;
            var old = _backgroundImage;
            _backgroundImage = value;
            if (old is not null)
            {
                _retiredBackgroundImages.Add(old);
            }
            UpdateBackgroundTileBrush();
            OnPropertyChanged(nameof(BackgroundImage));
            OnPropertyChanged(nameof(HasBackgroundImage));
        }
    }

    /// <summary>是否有可用的背景图片（用于 Image 控件的 IsVisible 绑定与蒙层显隐）。</summary>
    public bool HasBackgroundImage => _backgroundImage is not null;

    private Stretch _backgroundImageStretch = Stretch.UniformToFill;

    /// <summary>背景图片的缩放模式（来自 Settings.BackgroundImageMode）。</summary>
    public Stretch BackgroundImageStretch
    {
        get => _backgroundImageStretch;
        set
        {
            if (_backgroundImageStretch == value) return;
            _backgroundImageStretch = value;
            OnPropertyChanged(nameof(BackgroundImageStretch));
            OnPropertyChanged(nameof(IsTileBackground));
            OnPropertyChanged(nameof(IsNonTileBackground));
        }
    }

    /// <summary>平铺模式使用的画刷；其他模式为 null。</summary>
    public ImageBrush? BackgroundTileBrush { get; private set; }

    /// <summary>当前是否处于真正重复铺满的平铺模式。</summary>
    public bool IsTileBackground =>
        _backgroundImage is not null && _backgroundImageStretch == Stretch.None;

    /// <summary>当前是否使用普通 Image 渲染背景（非平铺）。</summary>
    public bool IsNonTileBackground =>
        _backgroundImage is not null && _backgroundImageStretch != Stretch.None;

    // ===== 自动执行倒计时进度条样式由 CountdownPresentation 提供 =====

    public MultiButtonPromptViewModel(
        MultiButtonPromptSettings settings,
        IActionService actionService,
        ILogger<MultiButtonPromptViewModel> logger,
        bool isPreviewMode = false)
    {
        _settings = settings;
        Buttons = settings.Buttons;
        Title = settings.Title;
        Prompt = settings.Prompt;
        SubPrompt = settings.SubPrompt;
        _actionService = actionService;
        _logger = logger;
        _isPreviewMode = isPreviewMode;
        CountdownBarStyleIndex = settings.CountdownBarStyleIndex;

        // 初始化背景并监听变化
        _backgroundImage = LoadBackgroundBitmap(settings.BackgroundImagePath);
        _backgroundImageStretch = MapStretch(settings.BackgroundImageMode);
        UpdateBackgroundTileBrush();
        settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    /// <summary>
    /// 为平铺模式构建 ImageBrush。Avalonia 12 的无参 ImageBrush 构造在运行时不可用，
    /// 这里始终使用带 Bitmap 源的重载，避免 MissingMethodException。
    /// </summary>
    private void UpdateBackgroundTileBrush()
    {
        BackgroundTileBrush = _backgroundImage is null
            ? null
            : new ImageBrush(_backgroundImage)
            {
                TileMode = TileMode.Tile,
                Stretch = Stretch.None,
                DestinationRect = new RelativeRect(
                    0, 0,
                    _backgroundImage.Size.Width,
                    _backgroundImage.Size.Height,
                    RelativeUnit.Absolute),
            };

        OnPropertyChanged(nameof(BackgroundTileBrush));
        OnPropertyChanged(nameof(IsTileBackground));
        OnPropertyChanged(nameof(IsNonTileBackground));
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MultiButtonPromptSettings.BackgroundImagePath))
        {
            // 路径变化时在 UI 线程加载图片，避免阻塞调用方
            Dispatcher.UIThread.Post(() =>
            {
                if (_isCleanedUp) return;
                BackgroundImage = LoadBackgroundBitmap(_settings.BackgroundImagePath);
            });
        }
        else if (e.PropertyName == nameof(MultiButtonPromptSettings.BackgroundImageMode))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isCleanedUp) return;
                BackgroundImageStretch = MapStretch(_settings.BackgroundImageMode);
            });
        }
        else if (e.PropertyName == nameof(MultiButtonPromptSettings.Icon))
        {
            OnPropertyChanged(nameof(IconSource));
        }
        else if (e.PropertyName == nameof(MultiButtonPromptSettings.CountdownBarStyleIndex))
        {
            CountdownBarStyleIndex = _settings.CountdownBarStyleIndex;
        }
        else if (e.PropertyName == nameof(MultiButtonPromptSettings.IsMarkdownRendered))
        {
            OnPropertyChanged(nameof(IsMarkdownRendered));
        }
    }

    /// <summary>从绝对路径加载背景图片。失败 / 路径为空时返回 null（弹窗降级为纯色背景）。</summary>
    private static Bitmap? LoadBackgroundBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            // 保留原始像素尺寸：平铺模式按原图尺寸重复，不能为省内存擅自缩放。
            return new Bitmap(path);
        }
        catch (Exception)
        {
            // 图片格式不支持或文件损坏：返回 null 让 XAML 不显示 Image
            return null;
        }
    }

    /// <summary>把枚举值映射到 Avalonia <see cref="Stretch"/>。</summary>
    private static Stretch MapStretch(int mode)
    {
        return mode switch
        {
            (int)BackgroundImageMode.Cover => Stretch.UniformToFill,
            (int)BackgroundImageMode.Contain => Stretch.Uniform,
            (int)BackgroundImageMode.Stretch => Stretch.Fill,
            // Tile 通过 TileMode 实现；这里 Stretch 仅控制单图，Tile 在 XAML 里通过 Brush 实现
            (int)BackgroundImageMode.Tile => Stretch.None,
            _ => Stretch.UniformToFill
        };
    }

    /// <summary>弹窗请求关闭事件。Code-behind 订阅此事件来真正调用 Close()。</summary>
    public event Action? RequestClose;

    /// <summary>
    /// 承载本 ViewModel 的窗口 / 覆盖层。操作验证需要以它为 owner，
    /// 否则置顶的询问窗可能把 AuthorizeWindow 压在下面。
    /// </summary>
    public Window? OwnerWindow { get; set; }

    /// <summary>是否按「详细设置 → 窗口大小」强制使用自定义宽高。</summary>
    public bool UseCustomWindowSize => _settings.UseCustomWindowSize;

    /// <summary>自定义窗口宽度（DIP）。</summary>
    public double CustomWindowWidth => _settings.CustomWindowWidth;

    /// <summary>自定义窗口高度（DIP）。</summary>
    public double CustomWindowHeight => _settings.CustomWindowHeight;

    /// <summary>窗口是否置顶显示（对应「详细设置 → 弹窗行为 → 置顶显示」）。</summary>
    public bool IsTopmost => _settings.IsTopmost;

    /// <summary>
    /// 提示文本是否按 Markdown 渲染（对应「详细设置 → 弹窗行为 → 所有 Markdown 渲染」）。
    /// 禁用 Markdown 渲染时主提示 / 副提示以纯文本显示。
    /// </summary>
    public bool IsMarkdownRendered => _settings.IsMarkdownRendered;

    [ObservableProperty]
    private bool _isAutoExecuteActive;

    [ObservableProperty]
    private string _countdownText = string.Empty;

    [ObservableProperty]
    private int _autoExecuteHighlightIndex = -1;

    [ObservableProperty]
    private double _autoExecuteMaxSeconds;

    [ObservableProperty]
    private double _autoExecuteRemainingSeconds;

    /// <summary>
    /// 启动自动执行倒计时。倒计时归零时按指定目标触发。
    /// 必须在 ShowDialogCompat 之前调用。用户手动按按钮时自动停止。
    /// </summary>
    public void StartAutoExecuteCountdown()
    {
        // 预览只展示外观，不启动自动执行，避免到点触发真实 Action。
        if (_isPreviewMode || _isCleanedUp) return;
        if (!_settings.IsAutoExecuteEnabled) return;
        var configuredSeconds = _settings.AutoExecuteSeconds;
        var seconds = double.IsFinite(configuredSeconds)
            ? Math.Max(1, (int)Math.Ceiling(configuredSeconds))
            : 1;
        if (configuredSeconds < 1)
        {
            _logger.LogWarning(
                "自动执行等待秒数小于 1，已按 1 秒处理：configured={Seconds}",
                configuredSeconds);
        }

        // idx 是 AutoExecuteTargets 的下标：0..Buttons.Count-1 = 真实按钮，Buttons.Count = "无事发生"。
        // 由于 Settings 的 OnButtonsCollectionChanged 持续夹到 [0, Buttons.Count]，到这里基本是合法的，
        // 但仍做一次防御性校验并打日志，方便日后排查配置损坏的情况。
        var idx = _settings.AutoExecuteTargetIndex;
        if (idx < 0 || idx > Buttons.Count)
        {
            _logger.LogWarning(
                "自动执行目标索引越界，按「无事发生」处理：idx={Idx}, Buttons.Count={Count}",
                idx, Buttons.Count);
            idx = Buttons.Count;
        }

        CancelAutoExecuteCountdown();
        AutoExecuteHighlightIndex = idx < Buttons.Count ? idx : -1;
        AutoExecuteMaxSeconds = seconds;
        AutoExecuteRemainingSeconds = seconds;
        IsAutoExecuteActive = true;
        UpdateCountdownText(seconds);

        var countdown = new SmoothCountdown(seconds);
        countdown.FrameChanged += remaining => AutoExecuteRemainingSeconds = remaining;
        countdown.SecondChanged += UpdateCountdownText;
        countdown.Completed += () =>
        {
            // 倒计时归零：触发目标
            var targetIndex = _settings.AutoExecuteTargetIndex;
            CancelAutoExecuteCountdown();
            if (targetIndex >= 0 && targetIndex < Buttons.Count)
            {
                // 真实按钮：直接执行其 Action 链（不走交互倒计时逻辑，倒计时已经走完一遍了）
                _logger.LogInformation("自动执行倒计时归零，触发按钮 \"{Name}\" 的 Action 链。", Buttons[targetIndex].Name);
                _ = ExecuteButtonAsync(Buttons[targetIndex]);
            }
            else
            {
                // idx == Buttons.Count 表示 "无事发生"：不执行任何 Action，仅关闭弹窗
                _logger.LogInformation("自动执行触发「无事发生」：不执行任何 Action 链。");
                RequestClose?.Invoke();
            }
        };
        _autoExecuteCountdown = countdown;
        countdown.Start();
    }

    /// <summary>
    /// 停止自动执行倒计时。
    /// </summary>
    public void CancelAutoExecuteCountdown()
    {
        var countdown = _autoExecuteCountdown;
        _autoExecuteCountdown = null;
        countdown?.Stop();
        IsAutoExecuteActive = false;
        AutoExecuteHighlightIndex = -1;
        AutoExecuteRemainingSeconds = 0;
        CountdownText = string.Empty;
    }

    /// <summary>
    /// 启动交互倒计时：弹窗显示前调用。为已启用「交互倒计时」的按钮设置初始锁定秒数，
    /// 之后每秒统一递减。锁定期内按钮不可点击（UI 呈暗淡的禁用态）并显示「(Ns)」，
    /// 归零后自动恢复可点击。未启用交互倒计时的按钮不受影响。
    /// </summary>
    public void StartInteractionCountdowns()
    {
        // 预览不启动交互倒计时：否则预览中的按钮会被锁定，失去“点击关闭预览”的交互。
        if (_isPreviewMode || _isCleanedUp) return;
        CancelInteractionCountdowns();

        var anyLocked = false;
        foreach (var button in Buttons)
        {
            var seconds = button.IsCountdownEnabled ? (int)Math.Ceiling(button.CountdownSeconds) : 0;
            button.CountdownRemaining = Math.Max(0, seconds);
            if (button.CountdownRemaining > 0)
            {
                anyLocked = true;
                _logger.LogInformation("交互倒计时开始：按钮 \"{Name}\" 锁定 {Seconds} 秒。",
                    button.Name, button.CountdownRemaining);
            }
        }

        if (!anyLocked) return;
        _interactionCountdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _interactionCountdownTimer.Tick += OnInteractionCountdownTick;
        _interactionCountdownTimer.Start();
    }

    /// <summary>停止交互倒计时并解除所有按钮的锁定状态（不执行任何 Action）。</summary>
    private void CancelInteractionCountdowns()
    {
        if (_interactionCountdownTimer != null)
        {
            _interactionCountdownTimer.Stop();
            _interactionCountdownTimer.Tick -= OnInteractionCountdownTick;
            _interactionCountdownTimer = null;
        }
        foreach (var button in Buttons)
        {
            button.CountdownRemaining = 0;
        }
    }

    private void OnInteractionCountdownTick(object? sender, EventArgs e)
    {
        var anyLocked = false;
        foreach (var button in Buttons)
        {
            if (button.CountdownRemaining <= 0) continue;
            button.CountdownRemaining--;
            if (button.CountdownRemaining > 0)
            {
                anyLocked = true;
            }
            else
            {
                _logger.LogInformation("交互倒计时结束：按钮恢复可点击，按钮={Name}", button.Name);
            }
        }
        if (!anyLocked)
        {
            CancelInteractionCountdowns();
        }
    }

    private void UpdateCountdownText(int remainingSeconds)
    {
        var idx = _settings.AutoExecuteTargetIndex;
        // 索引 == Buttons.Count 即指向末尾的"无事发生"占位；越界也按"无事发生"展示更安全。
        var name = (idx >= 0 && idx < Buttons.Count) ? Buttons[idx].Name : "无事发生";
        CountdownText = CountdownTextFormatter.Format(remainingSeconds, name);
    }

    [RelayCommand]
    private async Task PressButton(MultiButtonPromptButton? button)
    {
        if (button == null || _isExecuting || _isCleanedUp) return;

        // 交互倒计时未结束时按钮处于锁定态（UI 已禁用），这里再做一次防御性拦截。
        if (button.CountdownRemaining > 0) return;

        // 用户主动按按钮时，取消自动执行倒计时，避免倒计时归零与用户点击并发触发。
        CancelAutoExecuteCountdown();

        await ExecuteButtonAsync(button);
    }

    /// <summary>
    /// 真正执行按钮的 Action 链并请求关闭弹窗。
    /// 若该按钮启用了「操作验证」，会先调用 AuthorizeService 进行身份验证，验证通过才执行 Action 链。
    /// </summary>
    private async Task ExecuteButtonAsync(MultiButtonPromptButton button)
    {
        if (_isCleanedUp || _isExecuting) return;

        _isExecuting = true;
        var keepOpen = false;
        try
        {
            // 预览只关闭窗口，不执行身份验证与 Action 链。
            if (_isPreviewMode)
            {
                _logger.LogDebug("预览模式：按钮 \"{Name}\" 仅关闭预览窗口，不执行 Action 链。", button.Name);
                RequestClose?.Invoke();
                return;
            }

            // 操作验证：启用且已配置凭据时，先进行身份验证。
            if (button.IsOperationVerification && !string.IsNullOrWhiteSpace(button.CredentialString))
            {
                var authorized = await AuthorizeButtonAsync(button);
                if (_isCleanedUp)
                {
                    // 验证期间弹窗已被宿主关闭，不再执行 Action 链。
                    return;
                }
                if (!authorized)
                {
                    if (button.VerificationFailureBehavior == VerificationFailureBehavior.CloseDialog)
                    {
                        // 验证失败且配置为"关闭弹窗"：不执行 Action，直接关闭。
                        _logger.LogInformation("操作验证失败，按配置关闭弹窗，按钮={Button}", button.Name);
                        RequestClose?.Invoke();
                    }
                    else
                    {
                        // 验证失败且配置为"保持打开"：不执行 Action，留在弹窗让用户重试/改选。
                        _logger.LogInformation("操作验证失败，弹窗保持打开，按钮={Button}", button.Name);
                        keepOpen = true;
                    }
                    return;
                }
            }

            if (button.Actions is { } actions && actions.ActionItems.Count > 0)
            {
                // 单个 Action 失败不应阻断弹窗关闭，其它 Action 也应继续。
                try
                {
                    await _actionService.InvokeActionSetAsync(actions);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "链执行失败：按钮={Name}", button.Name);
                }
            }

            if (!_isCleanedUp)
            {
                RequestClose?.Invoke();
            }
        }
        finally
        {
            if (keepOpen)
            {
                _isExecuting = false;
            }
        }
    }

    /// <summary>
    /// 调用 ClassIsland 的 AuthorizeService 验证当前按钮的凭据。
    /// 验证需要弹出 AuthorizeWindow（桌面端 Window），因此仅在桌面平台可用；
    /// Android 分支本就不走本 ViewModel 的窗口路径。
    /// </summary>
    private async Task<bool> AuthorizeButtonAsync(MultiButtonPromptButton button)
    {
        // 操作验证是安全功能，采用 fail-closed 语义：服务不可用时视为验证失败，
        // 拒绝执行该按钮的 Action 链，而不是静默放行（避免"以为验证了却绕过"）。
        var authorizeService = IAppHost.TryGetService<IAuthorizeService>();
        if (authorizeService is null)
        {
            _logger.LogError("操作验证无法进行：AuthorizeService 不可用，按验证失败处理，按钮={Button}", button.Name);
            return false;
        }

        try
        {
            // owner 优先用询问窗自身，避免置顶弹窗把验证窗口压在下面。
            var owner = OwnerWindow ?? AppBase.Current.GetRootWindow() as Window;
            return await authorizeService.AuthenticateAsync(button.CredentialString, owner);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "调用 AuthorizeService 进行操作验证时发生错误，按钮={Button}", button.Name);
            return false;
        }
    }

    /// <summary>
    /// 清理订阅。弹窗关闭时由 code-behind 调用，避免 Settings 持有本 VM 引用。
    /// </summary>
    public void Cleanup()
    {
        if (_isCleanedUp) return;
        _isCleanedUp = true;

        CancelAutoExecuteCountdown();
        CancelInteractionCountdowns();
        OwnerWindow = null;
        if (_settings is not null)
        {
            _settings.PropertyChanged -= OnSettingsPropertyChanged;
        }
        BackgroundTileBrush = null;
        _backgroundImage?.Dispose();
        _backgroundImage = null;
        foreach (var retired in _retiredBackgroundImages)
        {
            retired.Dispose();
        }
        _retiredBackgroundImages.Clear();
    }
}
