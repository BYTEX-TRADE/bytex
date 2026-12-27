using System.Security.Cryptography;
using System.Text.Json;

namespace Bytex.Community.FundingReversion.Prep;

public static class ReportComparison
{
    /// <summary>Compare UTF-8 bytes without parsing any metric into a different numeric representation.</summary>
    public static void Compare(string firstPath, string secondPath)
    {
        byte[] first = ReplayBytes(File.ReadAllBytes(firstPath));
        byte[] second = ReplayBytes(File.ReadAllBytes(secondPath));
        if (!first.AsSpan().SequenceEqual(second))
        {
            throw new InvalidDataException("Reports differ outside the three wall-clock measurements.");
        }

        Console.WriteLine("Identical bytes except the values of runStarted, runFinished and elapsedSeconds.");
        Console.WriteLine($"Replay SHA-256  {Convert.ToHexStringLower(SHA256.HashData(first))}");
    }

    /// <summary>Retain all keys, whitespace and original tokens except the three host timing numbers.</summary>
    public static byte[] ReplayBytes(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        HashSet<string> timings = ["runStarted", "runFinished", "elapsedSeconds"];
        using var result = new MemoryStream(json.Length);
        int offset = 0;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !timings.Remove(reader.GetString()!))
            {
                continue;
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
            {
                throw new InvalidDataException("Expected a numeric wall-clock measurement.");
            }

            result.Write(json[offset..(int)reader.TokenStartIndex]);
            offset = (int)reader.BytesConsumed;
        }

        if (timings.Count != 0)
        {
            throw new InvalidDataException("Missing wall-clock measurements.");
        }

        result.Write(json[offset..]);
        return result.ToArray();
    }
}
