using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Floorkeeper.Tests.Tool;

/// <summary>The public archive as far as the tool can see it: files by path, each with a published checksum.</summary>
internal sealed class FakeBinance : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    /// <summary>Answers to give before the real ones.</summary>
    public Queue<HttpStatusCode> Failures { get; } = new();

    public List<string> Requests { get; } = [];

    public IEnumerable<string> Paths => _files.Keys;

    public void Add(string path, params string[] lines) => _files[path] = Zip((Path.GetFileNameWithoutExtension(path) + ".csv", string.Join('\n', lines) + "\n"));

    public void AddRaw(string path, byte[] content) => _files[path] = content;

    public string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(_files[path]));

    public static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using MemoryStream buffer = new();
        using (ZipArchive zip = new(buffer, ZipArchiveMode.Create))
        {
            foreach ((string name, string text) in entries)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return buffer.ToArray();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            string address = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith("https://data.binance.vision/data/", address, StringComparison.Ordinal);
            string path = address["https://data.binance.vision/data/".Length..];
            Requests.Add(path);
            if (Failures.TryDequeue(out HttpStatusCode failure))
            {
                return Task.FromResult(new HttpResponseMessage(failure));
            }

            if (path.EndsWith(".CHECKSUM", StringComparison.Ordinal) && _files.ContainsKey(path[..^9]))
            {
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent($"{Sha256(path[..^9])}  {Path.GetFileName(path[..^9])}\n") });
            }

            return Task.FromResult(_files.TryGetValue(path, out byte[]? content)
                ? new HttpResponseMessage { Content = new ByteArrayContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
