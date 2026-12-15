using System.Text.Json;
using Bytex.Core.Plugins;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: parameterOverrides is how a run - and every run of a sweep - says which values of a document's parameters it
// is about. The provider is asked whether a payload is sound before a strategy is built from it, so it has to judge
// the strategy that will actually run: the document with those values in it, not the document as it was saved.
public sealed class ParameterOverrideTests
{
    private static StrategyDefinition Definition(string overrides)
    {
        string document = DocumentJson.Serialize(Fixtures.Example("ema-cross"), indented: false);
        string payload = $$"""{ "document": {{document}}, "parameterOverrides": {{overrides}} }""";
        return new StrategyDefinition(DocumentStrategyProvider.ProviderId, "ema-cross", JsonDocument.Parse(payload).RootElement.Clone());
    }

    [Fact]
    public void An_override_inside_the_parameters_limits_is_sound()
    {
        // ema-cross declares fast as an int from 2 to 200 and slow from 3 to 400.
        ValidationResult result = new DocumentStrategyProvider().Validate(Definition("""{ "fast": 8, "slow": 34 }"""));

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Fact]
    public void An_override_outside_the_parameters_limits_is_refused_as_the_same_value_written_in_the_document_is()
    {
        // Written into the document, fast = 1 is refused: it is below the minimum the document set for it.
        StrategyDocument written = Fixtures.Example("ema-cross");
        written = written with { Parameters = [.. written.Parameters.Select(p => p.Name == "fast" ? p with { Value = "1" } : p)] };
        Assert.False(new Validation.DocumentValidator().Validate(written).IsValid);

        // Given as an override, it is the same strategy, and has to get the same answer.
        ValidationResult result = new DocumentStrategyProvider().Validate(Definition("""{ "fast": 1 }"""));

        Assert.False(result.IsValid, "an override below the parameter's minimum was accepted");
        Assert.Contains(result.Errors, e => e.Contains("fast", StringComparison.Ordinal));
    }

    [Fact]
    public void An_override_for_a_parameter_the_document_does_not_declare_is_refused()
    {
        // A misspelt name overrides nothing: the run would use the document's own value while its configuration said
        // otherwise, and every run of a sweep over it would be the same run.
        ValidationResult result = new DocumentStrategyProvider().Validate(Definition("""{ "fsat": 8 }"""));

        Assert.False(result.IsValid, "an override naming no parameter of the document was accepted");
        Assert.Contains(result.Errors, e => e.Contains("fsat", StringComparison.Ordinal));
    }
}
