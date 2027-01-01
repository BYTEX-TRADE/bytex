using System.Globalization;

namespace SegregatedCarry.Tests;

/// <summary>Parsed event-log line: time,type,asset,detail,spot_qty,perp_qty.</summary>
internal sealed record Ev(int Hour, string Type, string Asset, string Detail, string SpotQty, string PerpQty)
{
    public decimal Value(string key) => Paths.Dec(Detail.Split(' ').First(p => p.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..]);
}

/// <summary>Parsed risk row (one asset columns start at 15).</summary>
internal sealed record Rk(int Hour, string[] C)
{
    public decimal this[int i] => Paths.Dec(C[i]);
    public decimal Equity => this[1];
    public decimal Notional => this[7];
    public bool HasBuffer => C[8].Length > 0;
    public decimal Buffer => this[8];
    public decimal CvarUp => this[9];
    public decimal SpotQty => this[15];
    public decimal PerpQty => this[16];
}

internal static class Paths
{
    public static decimal Dec(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    public static int HourOf(string iso) => (int)(DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
        - World.Origin.ToDateTimeOffset()).TotalHours;

    public static int HourOf(UnixNanos t) => (int)((t.Value - World.Origin.Value) / 3_600_000_000_000L);

    public static List<Ev> Parsed(this Outcome o, params string[] types) => o.Events.Select(e => e.Split(','))
        .Where(c => types.Length == 0 || types.Contains(c[1]))
        .Select(c => new Ev(HourOf(c[0]), c[1], c[2], c[3], c[4], c[5])).ToList();

    public static List<Rk> Risk(this Outcome o) => o.Rows.Select(r => r.Split(',')).Select(c => new Rk(HourOf(c[0]), c)).ToList();

    public static decimal Calm(int k) => 100m + (0.05m * (k % 5));

    /// <summary>Calm, then a linear rise of <paramref name="gain"/> (2 = +200 %) over <paramref name="hours"/> bars from <paramref name="from"/>.</summary>
    public static Func<int, decimal> Ramp(int from, int hours, decimal gain, int calmLevel = 100) =>
        k => k < from ? Calm(k) : calmLevel * (1m + (gain * Math.Min(k - from + 1, hours) / hours));

    /// <summary>A seeded walk (pre-computed, so every call for the same bar agrees): hourly steps of +-1.2 % at most.</summary>
    public static decimal[] Walk(int seed, int hours, int bp = 120)
    {
        var random = new Random(seed);
        var x = new decimal[hours + 2];
        x[0] = x[1] = 100m;
        for (int k = 2; k < x.Length; k++)
        {
            x[k] = decimal.Round(Math.Clamp(x[k - 1] * (1m + (random.Next(-bp, bp + 1) / 10_000m)), 20m, 500m), 2);
        }

        return x;
    }

    /// <summary>
    /// A random world: price walk, noisy basis, funding in regimes of a few days, and (seed % 3 != 0) open gaps that
    /// expire one leg plus missing bars.
    /// </summary>
    public static World Random(int seed, int days = 40)
    {
        int hours = days * 24;
        decimal[] spot = Walk(seed, hours);
        var random = new Random(seed * 7919);
        var basis = new decimal[hours + 2];
        var funding = new decimal[hours + 2];
        var gap = new int[hours + 2];
        decimal regime = 0.0008m;
        for (int k = 0; k < basis.Length; k++)
        {
            basis[k] = random.Next(-40, 61) / 100m;
            if (k % 96 == 0 && k > 0)
            {
                regime = random.Next(0, 4) == 0 ? -0.0006m : random.Next(2, 15) / 10_000m;
            }

            funding[k] = regime + (random.Next(-20, 21) / 1_000_000m);
            gap[k] = seed % 3 == 0 ? 0 : random.Next(0, 60);
        }

        return new World
        {
            Hours = hours,
            Spot = k => spot[k],
            Basis = k => basis[k],
            Funding = k => funding[k],
            SpotOpen = k => gap[k] == 1 ? spot[k - 1] * 1.03m : null,
            PerpOpen = k => gap[k] == 2 ? spot[k - 1] * 0.97m : null,
            MissingSpot = k => gap[k] == 3,
            MissingPerp = k => gap[k] == 4,
        };
    }
}

/// <summary>The protected save / load hooks, on a fresh instance (no runtime attached).</summary>
internal static class Hooks
{
    private static object? Call(SegregatedCarryStrategy s, string name, params object[] args) =>
        typeof(SegregatedCarryStrategy).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(s, args);

    public static IDictionary<string, byte[]> SaveState(this SegregatedCarryStrategy s) => (IDictionary<string, byte[]>)Call(s, "OnSave")!;

    public static void LoadState(this SegregatedCarryStrategy s, byte[] carry) =>
        Call(s, "OnLoad", new Dictionary<string, byte[]> { ["carry"] = carry });
}

/// <summary>Liquidations that leave the perp wallet with something in it (it is refilled) or bankrupt (it never is).</summary>
internal static class Wicks
{
    public static SegregatedCarryConfig Naked(SegregatedCarryConfig c) => c with { Lar = false, BasisRisk = false, Gz = false };

    /// <summary>A perp high just past the liquidation price but short of bankruptcy, measured on the same world without it.</summary>
    public static decimal Marginal(int bar)
    {
        var world = new World();
        Outcome calm = world.Run(Naked);
        decimal wallet = calm.Result.Accounts.Last(a => a.AccountId.ToString().StartsWith("BINANCEPERP", StringComparison.Ordinal)
            && a.Timestamp.Value < World.At(bar).Value).Total;
        var sold = calm.Result.Fills.First(f => f.MarketKey == world.PerpKey);
        // bankrupt at entry + wallet/qty; liquidated 0.4 % of the price below that
        return decimal.Round(sold.LastPx.Value + (wallet / sold.LastQty.Value) - 0.3m, 2);
    }
}
