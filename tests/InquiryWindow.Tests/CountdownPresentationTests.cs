using InquiryWindow.Models;
using Xunit;

namespace InquiryWindow.Tests;

public class CountdownPresentationTests
{
    [Fact]
    public void DefaultsToLineStyle()
    {
        var presentation = new CountdownPresentation();

        Assert.Equal(CountdownPresentation.LineStyleIndex, presentation.CountdownBarStyleIndex);
        Assert.True(presentation.IsLineProgressStyle);
        Assert.False(presentation.IsRingProgressStyle);
        Assert.False(presentation.IsNoneProgressStyle);
    }

    [Theory]
    [InlineData(CountdownPresentation.LineStyleIndex, true, false, false)]
    [InlineData(CountdownPresentation.RingStyleIndex, false, true, false)]
    [InlineData(CountdownPresentation.NoneStyleIndex, false, false, true)]
    public void StyleBooleansFollowIndex(int index, bool line, bool ring, bool none)
    {
        var presentation = new CountdownPresentation
        {
            CountdownBarStyleIndex = index
        };

        Assert.Equal(line, presentation.IsLineProgressStyle);
        Assert.Equal(ring, presentation.IsRingProgressStyle);
        Assert.Equal(none, presentation.IsNoneProgressStyle);
    }

    [Fact]
    public void ChangingStyleRaisesNotificationsForAllDerivedProperties()
    {
        var presentation = new CountdownPresentation();
        var changed = new List<string?>();
        presentation.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        presentation.CountdownBarStyleIndex = CountdownPresentation.RingStyleIndex;

        Assert.Contains(nameof(CountdownPresentation.CountdownBarStyleIndex), changed);
        Assert.Contains(nameof(CountdownPresentation.IsLineProgressStyle), changed);
        Assert.Contains(nameof(CountdownPresentation.IsRingProgressStyle), changed);
        Assert.Contains(nameof(CountdownPresentation.IsNoneProgressStyle), changed);
    }
}
