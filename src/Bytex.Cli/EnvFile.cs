namespace Bytex.Cli;

/// <summary>
/// Loads KEY=VALUE lines from a file into this process's environment. Used so that a node process reads its own
/// venue credentials from a file the launching host never opens.
/// </summary>
internal static class EnvFile
{
    public static int Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Environment file not found: {path}", path);
        }

        int count = 0;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string key = line[..eq].Trim();
            string value = Value(line[(eq + 1)..]);

            Environment.SetEnvironmentVariable(key, value);
            count++;
        }

        return count;
    }

    /// <summary>
    /// The value of one assignment, without the comment a person wrote after it.
    ///
    /// <para>
    /// Annotating a credential is the natural thing to do in the file that holds it - which key this is, when it
    /// was rotated, that it is read-only - and a comment after the value was read as part of the value, so the
    /// venue was handed a key with a sentence on the end of it and answered as though the key itself were wrong.
    /// Quoting the value did not save it either: the closing quote was no longer the last character on the line,
    /// so the quotes stayed on as well.
    /// </para>
    ///
    /// <para>
    /// A hash only starts a comment where a comment can start: after whitespace, or after the closing quote of a
    /// quoted value. One glued to the value, or inside the quotes, is part of the value, because a secret may
    /// contain one and trimming it there would corrupt a credential that was written correctly.
    /// </para>
    /// </summary>
    private static string Value(string raw)
    {
        string text = raw.Trim();
        if (text.StartsWith('#') && raw.Length > 0 && char.IsWhiteSpace(raw[0]))
        {
            // Nothing before the comment but the space that introduces it: an empty value, annotated.
            return string.Empty;
        }

        if (text.Length >= 2 && text[0] is '"' or '\'')
        {
            int close = text.IndexOf(text[0], 1);
            if (close > 0)
            {
                string rest = text[(close + 1)..].Trim();
                if (rest.Length == 0 || rest.StartsWith('#'))
                {
                    return text[1..close];
                }
            }
        }

        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] == '#' && char.IsWhiteSpace(text[i - 1]))
            {
                return text[..i].TrimEnd();
            }
        }

        return text;
    }
}
