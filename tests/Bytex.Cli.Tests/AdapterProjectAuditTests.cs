using System.Xml.Linq;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

// Why: new exchange adapters ship rapidly under src/Bytex.Adapters.*, and a project left out of the root
// solution or overriding the shared TargetFramework builds locally in isolation while CI skips it silently.
// Following VenueDocumentationTests, these checks verify structural facts off disk so drift fails loudly.
public sealed class AdapterProjectAuditTests
{
    private static string[] ShippedAdapterDirs() =>
        [.. Directory.EnumerateDirectories(RepoRoot.Combine("src"), "Bytex.Adapters.*")
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_shipped_adapter_project_inherits_net10_from_directory_build_props()
    {
        XDocument rootProps = XDocument.Load(RepoRoot.Combine("Directory.Build.props"));
        string? sharedTfm = rootProps.Descendants("TargetFramework").FirstOrDefault()?.Value.Trim();
        Assert.Equal("net10.0", sharedTfm);

        foreach (string dir in ShippedAdapterDirs())
        {
            string name = Path.GetFileName(dir);
            string csproj = Path.Combine(dir, name + ".csproj");
            Assert.True(File.Exists(csproj), $"Expected project file {csproj} to exist.");

            XDocument doc = XDocument.Load(csproj);
            string? overrideTfm = doc.Descendants("TargetFramework").FirstOrDefault()?.Value.Trim();
            Assert.True(overrideTfm is null || overrideTfm == "net10.0", $"{name}.csproj drifted to TargetFramework {overrideTfm}.");
        }
    }

    [Fact]
    public void Every_shipped_adapter_is_registered_in_the_root_solution()
    {
        string slnData = File.ReadAllText(RepoRoot.Combine("Bytex.slnx"));
        foreach (string dir in ShippedAdapterDirs())
        {
            string name = Path.GetFileName(dir);
            Assert.Contains(name, slnData, StringComparison.Ordinal);
        }
    }
}