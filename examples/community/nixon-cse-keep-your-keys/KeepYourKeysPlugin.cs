using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;

namespace KeepYourKeys;

/// <summary>
/// Loads the strategy and the two venue behaviours it needs: a wallet that can send and receive, and an exchange that
/// pays withdrawals until the run says it stops.
/// </summary>
public sealed class KeepYourKeysPlugin : IPlugin, ISimulationModuleFactory
{
    public const string WalletModule = "keepYourKeys.wallet";
    public const string ExchangeModule = "keepYourKeys.exchange";

    public string Id => "keep-your-keys";

    public string Version => "1.0.0";

    public IReadOnlyList<string> Names => [WalletModule, ExchangeModule];

    public void Register(IPluginRegistry registry)
    {
        // The strategy is found by type name through the built-in importable provider.
    }

    public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string desk = parameters.GetValueOrDefault("desk") ?? throw new InvalidOperationException($"'{name}' needs a 'desk' name.");
        if (string.Equals(name, WalletModule, StringComparison.OrdinalIgnoreCase))
        {
            Refuse(name, parameters, "desk", "transferFee");
            return new TransferModule(name, TransferDesk.Open(desk, Number(parameters, "transferFee") ?? 0m), isWallet: true, PayoutRule.AlwaysPays);
        }

        Refuse(name, parameters, "desk", "stopsPayingFrom", "paysAgainFrom", "keepsOver");
        PayoutRule rule = new(Time(parameters, "stopsPayingFrom"), Time(parameters, "paysAgainFrom"), Number(parameters, "keepsOver"));
        return new TransferModule(name, TransferDesk.Find(desk), isWallet: false, rule);
    }

    private static void Refuse(string name, IReadOnlyDictionary<string, string> parameters, params string[] known)
    {
        foreach (string key in parameters.Keys)
        {
            if (!known.Contains(key, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"'{name}' has no setting called '{key}'. It has: {string.Join(", ", known)}.");
            }
        }
    }

    private static UnixNanos? Time(IReadOnlyDictionary<string, string> parameters, string key) =>
        parameters.TryGetValue(key, out string? text) ? UnixNanos.Parse(text) : null;

    private static decimal? Number(IReadOnlyDictionary<string, string> parameters, string key) =>
        parameters.TryGetValue(key, out string? text) ? decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture) : null;
}
