using System.CommandLine;
using Bytex.Data;
using Bytex.Documents.Schema;

namespace Bytex.Cli;

internal static class MigrationCommands
{
    internal static IObjectStore OpenSource(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        int colon = source.IndexOf("://", StringComparison.Ordinal);
        bool registered = colon > 0 && ObjectStores.Registered().Contains(source[..colon], StringComparer.OrdinalIgnoreCase);
        if (!registered && !Directory.Exists(source))
        {
            throw new DirectoryNotFoundException($"Archive source directory does not exist: {source}");
        }

        return ObjectStores.Open(source);
    }

    internal static Command Build()
    {
        Command root = new("migrate", "Explicit conversion of legacy BYTEX data into separate destinations");
        Option<string> source = new("--source") { Required = true };
        Option<string> destination = new("--destination") { Required = true };
        Command archive = new("archive", "Convert a legacy archive; resume only with an unchanged source");
        archive.Options.Add(source);
        archive.Options.Add(destination);
        archive.SetAction(async (result, ct) =>
        {
            int count = await LegacyArchiveMigration.ConvertAsync(OpenSource(result.GetValue(source)!), ObjectStores.Open(result.GetValue(destination)!), ct).ConfigureAwait(false);
            Console.WriteLine($"Verified {count} source objects. Source preserved; destination checkpoint complete.");
            return 0;
        });
        Command document = new("document", "Convert a v1 strategy document without overwriting the original");
        document.Options.Add(source);
        document.Options.Add(destination);
        document.SetAction(async (result, ct) =>
        {
            string sourceRaw = result.GetValue(source)!;
            string destinationRaw = result.GetValue(destination)!;
            ArgumentException.ThrowIfNullOrWhiteSpace(sourceRaw);
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationRaw);
            string from = Path.GetFullPath(sourceRaw);
            string to = Path.GetFullPath(destinationRaw);
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) { throw new ArgumentException("Source and destination must differ."); }
            if (Directory.Exists(to) || string.IsNullOrEmpty(Path.GetDirectoryName(to)) || string.IsNullOrEmpty(Path.GetFileName(to)))
            {
                throw new ArgumentException("Destination must be a file path, not a directory.");
            }
            string converted = LegacyDocumentMigration.Convert(await File.ReadAllTextAsync(from, ct).ConfigureAwait(false));
            if (File.Exists(to))
            {
                if (await File.ReadAllTextAsync(to, ct).ConfigureAwait(false) != converted) { throw new IOException("Existing destination differs; refusing overwrite."); }
            }
            else
            {
                LocalObjectStore store = new(Path.GetDirectoryName(to)!);
                await store.WriteAsync(Path.GetFileName(to), stream => stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(converted), ct).AsTask(), ct).ConfigureAwait(false);
            }
            Console.WriteLine("Document converted; original preserved.");
            return 0;
        });
        root.Subcommands.Add(archive);
        root.Subcommands.Add(document);
        return root;
    }
}
