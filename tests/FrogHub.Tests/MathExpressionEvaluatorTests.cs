using System;
using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class MathExpressionEvaluatorTests
{
    [Theory]
    [InlineData("= 2 + 3 * 4", 14.0, "14")]
    [InlineData("2^10", 1024.0, "1024")]
    [InlineData("sqrt(81) + abs(-3)", 12.0, "12")]
    [InlineData("= 1,5 + 2,5", 4.0, "4")]
    public void TryEvaluate_ValidExpressions_ReturnsExpectedValue(string input, double expected, string expectedFormatted)
    {
        var ok = MathExpressionEvaluator.TryEvaluate(input, out var val, out var formatted);
        Assert.True(ok);
        Assert.Equal(expected, val, 6);
        Assert.Equal(expectedFormatted, formatted);
    }

    [Fact]
    public void TryEvaluate_PiExpression_Works()
    {
        var ok = MathExpressionEvaluator.TryEvaluate("= 2 * pi * 5", out var val, out _);
        Assert.True(ok);
        Assert.Equal(10 * Math.PI, val, 6);
    }

    [Theory]
    [InlineData("10 / 0")]
    [InlineData("bonjour")]
    [InlineData("(2 + 3")]
    [InlineData("")]
    public void TryEvaluate_InvalidOrDivZero_ReturnsFalse(string input)
    {
        var ok = MathExpressionEvaluator.TryEvaluate(input, out _, out _);
        Assert.False(ok);
    }
}
