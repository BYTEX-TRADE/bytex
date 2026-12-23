namespace Floorkeeper.Tool;

/// <summary>What follows the command name. An option that is unknown, incomplete or given twice is an error.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public Options(string[] args, string[] switches, string[] settings)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            bool isSwitch = switches.Contains(name);
            if (!isSwitch && !settings.Contains(name))
            {
                throw new UsageException($"Unknown option '{name}'.");
            }

            if (!isSwitch && ++i == args.Length)
            {
                throw new UsageException($"{name} needs a value.");
            }

            if (!_values.TryAdd(name, args[i]))
            {
                throw new UsageException($"{name} is given twice.");
            }
        }
    }

    public bool Has(string name) => _values.ContainsKey(name);

    public string? Find(string name) => _values.GetValueOrDefault(name);

    public string Require(string name) => Find(name) ?? throw new UsageException($"{name} is missing.");
}
