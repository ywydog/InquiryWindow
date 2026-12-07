using InquiryWindow.Models;
using InquiryWindow.Services;
using Xunit;
namespace InquiryWindow.Tests;

/// <summary>
/// 覆盖本轮全量审查中修复的纯逻辑回归点（不依赖 Avalonia 窗口）。
/// </summary>
public class AuditRegressionTests
{
    [Fact]
    public void UnknownCountdownStyleFallsBackToTextOnly()
    {
        var presentation = new CountdownPresentation { CountdownBarStyleIndex = 99 };

        Assert.False(presentation.IsLineProgressStyle);
        Assert.False(presentation.IsRingProgressStyle);
        Assert.True(presentation.IsNoneProgressStyle);
    }

    [Theory]
    [InlineData("/uD800")] // UTF-16 代理项
    [InlineData("/u110000")] // 超出 Unicode 范围
    public void InvalidLegacyIconCodePointDoesNotThrow(string expression)
    {
        Assert.False(IconExpressionService.TryGetLegacyGlyph(expression, out _));
    }
}
