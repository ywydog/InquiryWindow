using ClassIsland.Core.Icons;
using InquiryWindow.Services;
using Xunit;

namespace InquiryWindow.Tests;

public class IconMigrationTests
{
    private static string Fluent(string glyph) => IconExpressionService.FormatExpression("fluent", glyph);

    [Theory]
    [InlineData("\uE10F", FluentIcons.QuestionCircleRegular)]
    [InlineData("\uE82D", FluentIcons.ChatMultipleRegular)]
    [InlineData("\uE73E", FluentIcons.CheckmarkRegular)]
    [InlineData("\uE711", FluentIcons.DismissRegular)]
    public void MigratesLegacyGlyphCharacters(string legacy, string expectedGlyph)
    {
        Assert.True(IconMigration.TryMigrate(legacy, out var migrated));
        Assert.Equal(Fluent(expectedGlyph), migrated);
    }

    [Theory]
    [InlineData("/uE10F")]
    [InlineData("\\uE10F")]
    [InlineData("  /uE10F  ")]
    public void MigratesLegacySlashUMarkers(string legacy)
    {
        Assert.True(IconMigration.TryMigrate(legacy, out var migrated));
        Assert.Equal(Fluent(FluentIcons.QuestionCircleRegular), migrated);
    }

    [Fact]
    public void MigratesLegacyGlyphInsideFluentExpression()
    {
        var expression = IconExpressionService.FormatExpression("fluent", "\uE73E");

        Assert.True(IconMigration.TryMigrate(expression, out var migrated));
        Assert.Equal(Fluent(FluentIcons.CheckmarkRegular), migrated);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("fluent(\"chat_multiple_regular\")")]
    [InlineData("lucide(\"message-circle\")")]
    [InlineData("A")]
    public void LeavesOtherExpressionsUnchanged(string expression)
    {
        Assert.False(IconMigration.TryMigrate(expression, out var migrated));
        Assert.Equal(string.Empty, migrated);
    }
}
