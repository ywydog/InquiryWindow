using ClassIsland.Core.Abstractions.Automation;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Icons;
using InquiryWindow.Models;
using InquiryWindow.ViewModels;
using InquiryWindow.Views;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.Actions;

/// <summary>
/// 多按钮询问：弹出一个 N 按钮窗口，按下任一按钮后按顺序执行该按钮的 Action 链。
/// </summary>
// addDefaultToMenu: false —— 关闭系统自动加默认菜单，改由 Plugin.BuildActionMenuTree
// 统一注册到「InquiryWindow 行动」集下，与 InquiryWindowAction 一起集中管理。
[ActionInfo("InquiryWindow.MultiButtonPrompt", "多按钮询问", FluentIcons.ChatMultipleRegular, addDefaultToMenu: false)]
public class MultiButtonPromptAction(
    IActionService actionService,
    ILogger<MultiButtonPromptViewModel> viewModelLogger,
    ILogger<MultiButtonPromptAction> logger)
    : ActionBase<MultiButtonPromptSettings>
{
    protected override async Task OnInvoke()
    {
        await base.OnInvoke();

        // Android 的 WindowingPlatformStub 不支持创建 Window，运行时弹窗在 Android 上会抛
        // NotSupportedException。这里直接跳过（仅记录日志）。
        if (OperatingSystem.IsAndroid())
        {
            logger.LogWarning("Android 平台不支持「多按钮询问」运行时弹窗（无法创建 Window），已跳过。");
            return;
        }

        if (Settings.Buttons.Count == 0)
        {
            // 没有按钮时弹窗没有任何可点击内容；即使启用了自动执行，
            // 也只会得到「无事发生」，没有显示一个无法手动关闭的窗口的意义。
            logger.LogWarning(
                "多按钮询问触发但 Buttons 为空，工作流表现为无操作。请检查 Action 配置。");
            return;
        }

        var vm = new MultiButtonPromptViewModel(Settings, actionService, viewModelLogger);
        logger.LogInformation("触发「多按钮询问」行动：按钮数={Count}, 交互融合={IsFusion}, 自动执行={AutoExecute}。",
            Settings.Buttons.Count, Settings.IsInteractiveFusion, Settings.IsAutoExecuteEnabled);

        if (Settings.IsInteractiveFusion)
        {
            // 「交互融合」模式：把多按钮询问内容融合到 ClassIsland 主界面覆盖层显示（而非独立窗口）
            try
            {
                await InquiryWindowFusionOverlay.ShowMultiButtonPromptAsync(vm, logger);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "交互融合模式显示多按钮询问失败，按无操作处理。");
                vm.Cleanup();
            }
            return;
        }

        var window = new MultiButtonPromptWindow
        {
            WindowTitle = Settings.Title,
            DataContext = vm
        };

        // 启用自动执行时启动倒计时，倒计时归零按指定目标触发（按钮 Action 链或"无事发生"）。
        vm.StartAutoExecuteCountdown();
        // 弹窗打开即启动交互倒计时：为启用了「交互倒计时」的按钮锁定 N 秒。
        vm.StartInteractionCountdowns();

        try
        {
            await window.ShowDialogCompat();
        }
        finally
        {
            // 正常关闭时 OnClosed 已清理；这里兜底显示失败 / 宿主提前退出的情况。
            vm.Cleanup();
        }
    }
}
