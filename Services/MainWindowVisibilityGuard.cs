using System.Reflection;
using Avalonia;
using ClassIsland.Core;
using ClassIsland.Shared;
using Microsoft.Extensions.Logging;

namespace InquiryWindow.Services;

/// <summary>
/// 在「交互融合」显示期间临时隐藏 ClassIsland 主界面，并在覆盖层关闭后恢复原状态。
///
/// <para>
/// 宿主没有向插件公开主界面可见性 API，这里通过
/// <c>ClassIsland.Services.SettingsService.Settings.IsMainWindowVisible</c> 写入，
/// 与 SystemTools 覆盖层隐藏主界面的效果一致：只隐藏主界面内容，不关闭主窗口。
/// 任何一步失败都安全降级为「不隐藏」，不影响覆盖层本身。
/// </para>
/// </summary>
internal sealed class MainWindowVisibilityGuard : IDisposable
{
    private const string SettingsServiceTypeName = "ClassIsland.Services.SettingsService";
    private const string VisibilityPropertyName = "IsMainWindowVisible";

    private readonly object _settings;
    private readonly PropertyInfo _visibilityProperty;
    private readonly bool _wasVisible;
    private bool _restored;

    private MainWindowVisibilityGuard(
        object settings,
        PropertyInfo visibilityProperty,
        bool wasVisible)
    {
        _settings = settings;
        _visibilityProperty = visibilityProperty;
        _wasVisible = wasVisible;
    }

    /// <summary>
    /// 隐藏主界面。返回的守卫在 <see cref="Dispose"/> 时恢复原来的可见性；
    /// 无法访问宿主设置时返回 null（调用方继续显示覆盖层即可）。
    /// </summary>
    public static MainWindowVisibilityGuard? Hide(ILogger? logger)
    {
        try
        {
            var settings = ResolveSettings();
            if (settings is null)
            {
                logger?.LogDebug("[交互融合] 无法定位宿主设置对象，跳过隐藏主界面。");
                return null;
            }

            var property = settings.GetType().GetProperty(
                VisibilityPropertyName, BindingFlags.Instance | BindingFlags.Public);
            if (property is not { CanRead: true, CanWrite: true } ||
                property.PropertyType != typeof(bool))
            {
                logger?.LogDebug("[交互融合] 宿主设置中不存在可写的主界面可见性属性，跳过隐藏主界面。");
                return null;
            }

            if (property.GetValue(settings) is not bool wasVisible)
            {
                return null;
            }

            property.SetValue(settings, false);
            logger?.LogDebug("[交互融合] 已临时隐藏 ClassIsland 主界面。");
            return new MainWindowVisibilityGuard(settings, property, wasVisible);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[交互融合] 隐藏 ClassIsland 主界面失败，继续显示覆盖层。");
            return null;
        }
    }

    /// <summary>
    /// 恢复主界面可见性。可重复调用；原本就不可见时不会强行显示。
    /// </summary>
    public void Dispose()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        if (!_wasVisible)
        {
            return;
        }

        try
        {
            _visibilityProperty.SetValue(_settings, true);
        }
        catch (Exception)
        {
            // 宿主退出 / 设置对象已释放：忽略恢复失败。
        }
    }

    private static object? ResolveSettings()
    {
        var serviceType = ResolveSettingsServiceType();
        var service = serviceType is null
            ? null
            : IAppHost.Host?.Services.GetService(serviceType);
        return service?.GetType()
            .GetProperty("Settings", BindingFlags.Instance | BindingFlags.Public)
            ?.GetValue(service);
    }

    /// <summary>
    /// 优先从主窗口所在程序集查找宿主设置服务类型；主窗口尚未创建时扫描已加载程序集。
    /// </summary>
    private static Type? ResolveSettingsServiceType()
    {
        var fromMainWindow = (Application.Current as AppBase)?.MainWindow?.GetType().Assembly
            .GetType(SettingsServiceTypeName);
        if (fromMainWindow is not null)
        {
            return fromMainWindow;
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType(SettingsServiceTypeName);
            if (type is not null)
            {
                return type;
            }
        }

        return null;
    }
}
