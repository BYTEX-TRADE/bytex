using System.Globalization;

namespace FixedForFloating.Tool;

/// <summary>Prints one PASS or FAIL line for each check and remembers whether any failed.</summary>
internal sealed class Checks(TextWriter output)
{
    private int _failures;

    public void Add(bool ok, FormattableString what)
    {
        _failures += ok ? 0 : 1;
        Print($"{(ok ? "PASS" : "FAIL")}  {what.ToString(CultureInfo.InvariantCulture)}");
    }

    public void Print(FormattableString line) => output.WriteLine(line.ToString(CultureInfo.InvariantCulture));

    /// <summary>The verdict, and the exit code that goes with it.</summary>
    public int Finish()
    {
        output.WriteLine(_failures == 0 ? "\nAll checks passed." : string.Create(CultureInfo.InvariantCulture, $"\n{_failures} check(s) failed."));
        return _failures == 0 ? 0 : 1;
    }
}
