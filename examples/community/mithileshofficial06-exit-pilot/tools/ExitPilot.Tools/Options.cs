using System.CommandLine;

namespace ExitPilot.Tools;

/// <summary>Options and paths that several commands share. All paths are relative to the root of the repository.</summary>
internal static class Options
{
    public const string Entry = "examples/community/mithileshofficial06-exit-pilot";
    public const string DataFolder = "data/exit-pilot";
    public const string CatalogFolder = "data/exit-pilot/catalog";

    public static string List(string name) => $"{Entry}/lists/{name}";

    public static Option<string> Data() => new("--data") { Description = "Folder with the downloaded files", DefaultValueFactory = _ => DataFolder };

    public static Option<string> Catalog(string folder = CatalogFolder) => new("--catalog") { Description = "Folder of the Bytex catalog", DefaultValueFactory = _ => folder };
}
