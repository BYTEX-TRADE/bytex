using System.CommandLine;
using System.Security.Cryptography;

namespace ExitPilot.Tools;

/// <summary>Downloads Binance's public price files and compares every one with its checksum.</summary>
internal static class Downloads
{
    private const string Header = "set,file,url,sha256";
    private const int Attempts = 5;
    private const int Parallel = 8;

    public static Command Command()
    {
        Option<string> set = new("--set") { Description = "main (the backtest), guide (the cash guide) or study (369 validators)", DefaultValueFactory = _ => "main" };
        set.AcceptOnlyFromAmong("main", "guide", "study");
        Option<string> data = Options.Data();
        Command command = new("download", "Download price files from Binance and check them against the checksums in lists/downloads.csv.") { set, data };
        command.SetAction((parse, ct) => RunAsync(parse.GetValue(set)!, parse.GetValue(data)!, ct));
        return command;
    }

    /// <summary>The files of one set, in the order of the list.</summary>
    public static IReadOnlyList<(string File, string Url, string Sha256)> Files(string set) =>
        [.. Lists.Rows(Options.List("downloads.csv"), Header).Where(c => c[0] == set).Select(c => (c[1], c[2], c[3]))];

    public static string Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>
    /// Fetches price files that are not in the list, because Binance published them after the list was made.
    /// Each one is compared with the checksum that Binance publishes next to it. Files that don't exist yet are left out.
    /// </summary>
    /// <param name="folder">Folder for the files.</param>
    /// <param name="files">Name of the file here, and its address below Binance's data folder.</param>
    /// <param name="ct">Stops the download.</param>
    public static async Task<IReadOnlyList<(string File, string Url, string Sha256)>> NewerAsync(string folder, IEnumerable<(string File, string Address)> files, CancellationToken ct)
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
        List<(string, string, string)> found = [];
        foreach ((string file, string address) in files)
        {
            string url = "https://data.binance.vision/data/" + address;
            try
            {
                string expected = System.Text.Encoding.ASCII.GetString(await GetAsync(http, url + ".CHECKSUM", ct).ConfigureAwait(false)).Split(' ')[0];
                string path = Path.Combine(folder, file);
                if (!File.Exists(path) || Hash(path) != expected)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path, await GetAsync(http, url, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                }

                found.Add(Hash(path) == expected ? (file, url, expected) : throw new InvalidDataException($"{url} doesn't match its checksum."));
            }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Not published yet.
            }
        }

        return found;
    }

    private static async Task<int> RunAsync(string set, string folder, CancellationToken ct)
    {
        IReadOnlyList<(string File, string Url, string Sha256)> files = Files(set);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(5) };
        int fetched = 0;
        int kept = 0;
        await System.Threading.Tasks.Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (file, token) =>
        {
            string path = Path.Combine(folder, file.File);
            if (File.Exists(path) && Hash(path) == file.Sha256)
            {
                Interlocked.Increment(ref kept);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] content = await GetAsync(http, file.Url, token).ConfigureAwait(false);
            string hash = Convert.ToHexStringLower(SHA256.HashData(content));
            if (hash != file.Sha256)
            {
                throw new InvalidDataException($"{file.Url} has the checksum {hash}, but {file.Sha256} was expected. The file was not saved.");
            }

            await File.WriteAllBytesAsync(path, content, token).ConfigureAwait(false);
            Interlocked.Increment(ref fetched);
        }).ConfigureAwait(false);
        Console.WriteLine($"{files.Count} files of the set '{set}': {fetched} downloaded, {kept} already there. All checksums match.");
        return 0;
    }

    private static async Task<byte[]> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await http.GetByteArrayAsync(new Uri(url), ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e) when (attempt < Attempts && e.StatusCode != System.Net.HttpStatusCode.NotFound)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
            }
        }
    }
}
