using InquiryWindow.Actions;
using Xunit;

namespace InquiryWindow.Tests;

public class MultiResultSelectorTests
{
    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(1, 3, 2)]
    [InlineData(2, 3, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(-1, 3, 0)]
    [InlineData(-2, 3, 2)]
    [InlineData(-5, 3, 2)]
    public void SequentialModeWrapsAnyLastIndex(int lastIndex, int count, int expected)
    {
        Assert.Equal(expected, MultiResultSelector.NextSequential(lastIndex, count));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void EmptyGroupsReturnMinusOne(int lastIndex)
    {
        Assert.Equal(-1, MultiResultSelector.NextSequential(lastIndex, 0));
    }
}
