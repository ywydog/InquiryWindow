using InquiryWindow.Services;
using Xunit;

namespace InquiryWindow.Tests;

public class CountdownTextFormatterTests
{
    [Theory]
    [InlineData(0, "将0分0秒后执行......")]
    [InlineData(5, "将0分5秒后执行......")]
    [InlineData(60, "将1分0秒后执行......")]
    [InlineData(125, "将2分5秒后执行......")]
    public void FormatsWithoutTargetName(int seconds, string expected)
    {
        Assert.Equal(expected, CountdownTextFormatter.Format(seconds));
    }

    [Fact]
    public void FormatsWithTargetName()
    {
        Assert.Equal("将1分5秒后执行「执行」......", CountdownTextFormatter.Format(65, "执行"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void EmptyTargetNameFallsBackToGenericText(string? targetName)
    {
        Assert.Equal("将0分3秒后执行......", CountdownTextFormatter.Format(3, targetName));
    }
}
