using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Controls;
using ClassIsland.Shared;
using ClassIsland.Shared.Helpers;
using FluentAvalonia.UI.Controls;
using InquiryWindow.Helpers;
using InquiryWindow.Models;
using InquiryWindow.Services;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.Views;

public partial class MultiButtonPromptSettingsControl : ActionSettingsControlBase<MultiButtonPromptSettings>
{
    /// <summary>
    /// 公开暴露设置对象，供 Avalonia 编译型绑定访问（基类的 Settings 是 protected，编译型
    /// 绑定无法访问，会导致 XAML 中 {Binding Settings.XXX} 全部失效）。
    /// </summary>
    public new MultiButtonPromptSettings Settings => base.Settings;

    /// <summary>按钮列表拖拽排序（与详细设置窗口共用同一实现）。</summary>
    private readonly ButtonDragDropHandler _buttonDragDrop;

    public MultiButtonPromptSettingsControl()
    {
        InitializeComponent();
        _buttonDragDrop = new ButtonDragDropHandler(
            () => Settings.Buttons,
            ex => LogError(ex, "按钮列表拖拽排序失败。"));
    }

    private static void LogError(Exception ex, string message)
    {
        IAppHost.TryGetService<ILoggerFactory>()
            ?.CreateLogger("InquiryWindow.MultiButtonPromptSettingsControl")
            .LogError(ex, "{Message}", message);
    }

    private void OnAddButtonClick(object? sender, RoutedEventArgs e)
    {
        Settings.Buttons.Add(new MultiButtonPromptButton
        {
            Name = "按钮 " + (Settings.Buttons.Count + 1),
            Icon = IconExpressionService.DefaultExpression
        });
    }

    /// <summary>
    /// 参照 <c>YesNoDialogRuleSettingsControl.ShowSettingsButton_OnClick</c> 的触发模式，
    /// 这里把抽屉内容换成"独立窗口"（多按钮询问行动 · 详细设置）。
    /// 窗口会与本设置共享同一个 <see cref="MultiButtonPromptSettings"/> 实例，
    /// 所以窗口内的改动会立刻反映回抽屉。
    /// </summary>
    private async void OnOpenDetailWindowClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            // Avalonia Android 的 WindowingPlatformStub 不支持创建子窗口（FAAppWindow
            // 走的是 Window..ctor → PlatformManager.CreateWindow → Android stub 直接抛
            // NotSupportedException），所以在 Android 平台上禁用"打开详细设置"按钮
            // 的弹窗行为，改用 ContentDialog 提示用户该功能在 Android 暂不可用。
            if (OperatingSystem.IsAndroid())
            {
                var dialog = new FAContentDialog
                {
                    Title = "暂不可用",
                    Content = "「多按钮询问行动 · 详细设置」需要打开独立窗口进行编辑，目前在 Android 平台暂不支持。请直接在本设置面板中编辑按钮（点击下方按钮的 Expander 展开后可重命名、改图标、插入预设）。",
                    PrimaryButtonText = "好的",
                    DefaultButton = FAContentDialogButton.Primary
                };
                await dialog.ShowAsync();
                return;
            }

            var win = new MultiButtonPromptDetailWindow(Settings);
            IAppHost.TryGetService<ILoggerFactory>()
                ?.CreateLogger("InquiryWindow.MultiButtonPromptSettingsControl")
                .LogInformation("打开「多按钮询问行动 · 详细设置」窗口，按钮数={Count}。", Settings.Buttons.Count);
            await win.ShowDialogCompat();
        }
        catch (Exception ex)
        {
            LogError(ex, "打开「多按钮询问行动 · 详细设置」窗口失败。");
        }
    }

    private async void OnInsertPresetClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Control control) return;
            if (control.Tag is not MultiButtonPromptButton target) return;

            var store = PresetsStore.Instance;
            store.Load();

            if (store.Presets.Count == 0)
            {
                await ShowEmptyDialogAsync();
                return;
            }

            // 用 ContentDialog + ListBox 代替 MenuFlyout：FluentAvalonia 的
            // MenuFlyoutItemBase.OnPointerEntered 在代码创建 + 鼠标 hover 时
            // 会因模板上下文未就绪而抛 NullReferenceException（ClassIsland.App 日志可见）。
            var selected = await ShowPresetPickerDialogAsync(store.Presets);
            if (selected is null) return;

            // 深拷贝整条 Action 链（避免和预设共享引用，导致改一处影响全部）
            var clone = ConfigureFileHelper.CopyObject(selected.Actions);
            if (clone is null)
            {
                // 极少见：配置损坏 / CopyObject 不支持该类型
                return;
            }
            foreach (var item in clone.ActionItems)
            {
                target.Actions.ActionItems.Add(item);
            }
        }
        catch (Exception ex)
        {
            LogError(ex, "从预设插入 Action 链失败。");
        }
    }

    private async void OnPreviewPromptClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;
            await MarkdownPreviewDialog.ShowAsync(
                topLevel,
                title: "主提示预览",
                markdown: Settings.Prompt ?? "");
        }
        catch (Exception ex)
        {
            LogError(ex, "打开主提示预览失败。");
        }
    }

    private async void OnPreviewSubPromptClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;
            await MarkdownPreviewDialog.ShowAsync(
                topLevel,
                title: "副提示预览",
                markdown: Settings.SubPrompt ?? "");
        }
        catch (Exception ex)
        {
            LogError(ex, "打开副提示预览失败。");
        }
    }

    // ---- 按钮排序拖拽：实现见 ButtonDragDropHandler（与详细设置窗口共用） ----

    private void OnButtonDragHandlePressed(object? sender, PointerPressedEventArgs e) =>
        _buttonDragDrop.OnHandlePressed(sender, e);

    private void OnButtonDragHandleReleased(object? sender, PointerReleasedEventArgs e) =>
        _buttonDragDrop.OnHandleReleased(sender, e);

    private void OnButtonDragHandleMoved(object? sender, PointerEventArgs e) =>
        _buttonDragDrop.OnHandleMoved(sender, e);

    private void OnButtonListDragOver(object? sender, DragEventArgs e) =>
        _buttonDragDrop.OnListDragOver(sender, e);

    private void OnButtonListDrop(object? sender, DragEventArgs e) =>
        _buttonDragDrop.OnListDrop(sender, e);

    private void OnButtonItemDragOver(object? sender, DragEventArgs e) =>
        _buttonDragDrop.OnItemDragOver(sender, e);

    private void OnButtonItemDrop(object? sender, DragEventArgs e) =>
        _buttonDragDrop.OnItemDrop(sender, e);

    private static async Task ShowEmptyDialogAsync()
    {
        var dialog = new FAContentDialog
        {
            Title = "没有可用的预设",
            Content = "请到插件设置（InquiryWindow 设置 → 按钮预设库）里先添加按钮预设。",
            PrimaryButtonText = "确定",
            DefaultButton = FAContentDialogButton.Primary
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// 用 FAContentDialog + ListBox 显示预设选择器。
    /// 之所以不直接复用 MenuFlyout：FluentAvalonia.MenuFlyoutItemBase.OnPointerEntered
    /// 在代码创建 + 鼠标 hover 时会因模板上下文未就绪而抛 NullReferenceException
    /// （ClassIsland.App 日志可见），FAContentDialog 走的是完整可视树，无此问题。
    /// </summary>
    private static async Task<ButtonPreset?> ShowPresetPickerDialogAsync(
        System.Collections.Generic.IReadOnlyList<ButtonPreset> presets)
    {
        var listBox = new ListBox
        {
            ItemsSource = presets,
            MaxHeight = 360,
            MinWidth = 320,
            // 用 DataTemplate 让每一行展示图标 + 名称
            ItemTemplate = new FuncDataTemplate<ButtonPreset>((p, _) =>
            {
                if (p is null) return new TextBlock();
                var row = new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 10
                };
                row.Children.Add(new FAIconSourceElement
                {
                    IconSource = IconExpressionService.Resolve(p.Icon),
                    Width = 16,
                    Height = 16,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });
                row.Children.Add(new TextBlock
                {
                    Text = p.Name,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });
                return row;
            })
        };

        var dialog = new FAContentDialog
        {
            Title = "选择要插入的预设",
            Content = listBox,
            PrimaryButtonText = "插入",
            SecondaryButtonText = "取消",
            IsPrimaryButtonEnabled = false,
            DefaultButton = FAContentDialogButton.Primary
        };

        // 只有选中一行后才能点"插入"
        listBox.SelectionChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = listBox.SelectedItem is ButtonPreset;
        };
        // 双击 = 直接插入并关闭
        listBox.DoubleTapped += (_, _) =>
        {
            if (listBox.SelectedItem is ButtonPreset)
            {
                dialog.Hide(FAContentDialogResult.Primary);
            }
        };

        var result = await dialog.ShowAsync();
        if (result != FAContentDialogResult.Primary) return null;
        return listBox.SelectedItem as ButtonPreset;
    }
}
