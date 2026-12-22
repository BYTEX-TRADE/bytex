using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a document parameter is part of the strategy a builder wrote. A declaration whose type,
// value, choices or bounds contradict themselves must stop the run at validation instead of
// silently resolving to a different value (an unknown type, a malformed minimum being
// ignored) when the strategy starts. Bool/enum value checks are reported separately in #3214.
public class ParameterDefValidationTests
{
    private static ValidationReport Check(ParameterDef parameter)
    {
        StrategyDocument example = Fixtures.Example("ema-cross");
        StrategyDocument doc = example with { Parameters = [.. example.Parameters, parameter] };
        return new DocumentValidator().Validate(doc);
    }

    private static void AssertBlocked(ParameterDef parameter)
    {
        ValidationReport report = Check(parameter);
        Assert.False(report.IsValid, "expected PARAMETER_INVALID, but the document validated");
        Assert.Contains(report.Blocks, b => b.Code == Codes.ParameterInvalid);
    }

    [Theory]
    [InlineData("integer", "1")]
    public void A_parameter_with_an_unknown_type_is_blocked(string type, string value) =>
        AssertBlocked(new ParameterDef { Name = "x", Type = type, Value = value });

    [Theory]
    [InlineData("buy", new[] { "buy", "buy" })]
    [InlineData("buy", new string[0])]
    [InlineData("buy", new[] { "buy", " " })]
    public void Enum_choices_that_cannot_be_picked_from_are_blocked(string value, string[] choices) =>
        AssertBlocked(new ParameterDef { Name = "dir", Type = "enum", Value = value, Choices = choices });

    [Theory]
    [InlineData("ten", null, null)]
    [InlineData(null, "ten", null)]
    [InlineData(null, null, "ten")]
    [InlineData(null, null, "0")]
    [InlineData(null, null, "-1")]
    [InlineData("10", "2", null)]
    public void Numeric_bounds_that_cannot_be_read_are_blocked(string? min, string? max, string? step) =>
        AssertBlocked(new ParameterDef { Name = "x", Type = "decimal", Value = "5", Min = min, Max = max, Step = step });

    [Fact]
    public void A_parameter_with_no_name_is_blocked() =>
        AssertBlocked(new ParameterDef { Name = " ", Type = "decimal", Value = "5" });

    [Theory]
    [InlineData("bool", "true")]
    [InlineData("bool", "false")]
    [InlineData("decimal", "5")]
    [InlineData("string", "anything")]
    public void A_sound_parameter_declaration_validates(string type, string value) =>
        Assert.True(Check(new ParameterDef { Name = "x", Type = type, Value = value }).IsValid);

    [Fact]
    public void A_sound_enum_and_bounded_decimal_validate()
    {
        Assert.True(Check(new ParameterDef { Name = "dir", Type = "enum", Value = "buy", Choices = ["buy", "sell"] }).IsValid);
        Assert.True(Check(new ParameterDef { Name = "x", Type = "decimal", Value = "5", Min = "1", Max = "10", Step = "0.5" }).IsValid);
    }
}
