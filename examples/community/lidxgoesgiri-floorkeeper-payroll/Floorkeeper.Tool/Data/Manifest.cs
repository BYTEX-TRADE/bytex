using System.Globalization;

namespace Floorkeeper.Tool.Data;

/// <summary>
/// The files an entry was measured on, by their path in the public archive. The row counts are there for the reader; what
/// decides is the SHA-256.
/// </summary>
internal sealed class Manifest
{
    private const string _header = "path,sha256,rows";

    private readonly SortedDictionary<string, string[]> _rows = new(StringComparer.Ordinal);

    public Manifest(string file)
    {
        FilePath = file;
        if (File.Exists(file))
        {
            foreach (string[] row in CsvFile.Read(file, _header))
            {
                _rows[row[0]] = row;
            }
        }
    }

    public string FilePath { get; }

    public string? Sha256(string path) => _rows.GetValueOrDefault(path)?[1];

    public void Set(string path, string sha256, int rows) => _rows[path] = [path, sha256, rows.ToString(CultureInfo.InvariantCulture)];

    public void Save() => CsvFile.Write(FilePath, _header, _rows.Values.Select(row => string.Join(',', row)));
}
