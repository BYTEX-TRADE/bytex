using System.Globalization;
using System.Text;

namespace SegregatedCarry;

public sealed partial class SegregatedCarryStrategy
{
    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private string Time(long ns) => DateTimeOffset.UnixEpoch.AddTicks(ns / 100).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private void Note(Tick tick, string type, int asset, string detail) => Note(type, asset, detail,
        asset < 0 ? "" : tick.SpotQty[asset].ToString(CultureInfo.InvariantCulture),
        asset < 0 ? "" : tick.PerpQty[asset].ToString(CultureInfo.InvariantCulture));

    private void Note(string type, int asset, string detail) => Note(type, asset, detail,
        asset < 0 ? "" : Held(Config.Assets[asset].Spot).ToString(CultureInfo.InvariantCulture),
        asset < 0 ? "" : (-Held(Config.Assets[asset].Perp)).ToString(CultureInfo.InvariantCulture));

    private void Note(string type, int asset, string detail, string spot, string perp) => _state.EventRows.Add(string.Join(',',
        Time(Now), type, asset < 0 ? "" : Config.Assets[asset].Name, detail.Replace(',', ';').Replace('\n', ' ').Trim(), spot, perp));

    private string RiskHeader()
    {
        var columns = new List<string>
        {
            "time", "equity", "spot_wallet", "perp_wallet", "bridge", "peak", "gz", "notional", "buffer", "cvar_up",
            "var95", "var99", "cvar99", "cap_alpha", "cap_bar",
        };
        foreach (AssetConfig a in Config.Assets)
        {
            columns.AddRange(new[] { "spot_qty", "perp_qty", "target_qty", "spot_px", "perp_px", "phi", "basis", "funding_24h" }.Select(c => a.Name + "_" + c));
        }

        return string.Join(',', columns);
    }

    /// <summary>00:00 row, after the decisions: VaR and CVaR (USDT) are those of the TARGET quantities.</summary>
    private void LogRisk(Tick tick)
    {
        int n = Config.Assets.Count;
        var book = Enumerable.Range(0, n).Where(i => tick.Target[i] > 0m).Select(i => (i, tick.Target[i] * _state.Assets[i].SpotClose)).ToList();
        decimal[] losses = Losses(book);
        decimal notional = book.Sum(b => b.Item2);
        var perp = PerpBook(tick, tick.PerpQty);
        decimal unit = 0m;
        if (notional > 0m && losses.Length > 0)
        {
            unit = TailStatistics.ExpectedShortfall(losses, 0.99m) / notional;
        }

        var row = new List<object>
        {
            Time(tick.Stamp), tick.Equity, Config.Unified ? tick.Equity : SpotWallet(tick),
            Config.Unified ? 0m : Cash(PerpVenue) + PerpUnrealized(), Bridge(), _state.Peak,
            Config.Gz ? RiskEngine.GrossmanZhou(tick.Equity, _state.Peak, Config.DrawdownLimit) : 1m, notional,
            perp.Notional > 0m ? RiskEngine.Buffer(perp.Equity, perp.Maintenance, perp.Notional) : "",
            perp.Notional > 0m ? perp.Excursion : "",
            TailStatistics.ValueAtRisk(losses, 0.95m), TailStatistics.ValueAtRisk(losses, 0.99m), TailStatistics.ExpectedShortfall(losses, 0.99m),
            (Config.Unified ? Config.UnifiedCap : Config.Alpha) * tick.Equity,
            Config.BasisRisk && unit > 0m ? RiskEngine.BasisCap(tick.Equity, Config.BasisLimit, unit) : "",
        };
        for (int i = 0; i < n; i++)
        {
            AssetState a = _state.Assets[i];
            row.AddRange([tick.SpotQty[i], tick.PerpQty[i], tick.Target[i], a.SpotClose, a.PerpClose, Phi(a),
                a.SpotClose > 0m ? (a.PerpClose - a.SpotClose) / a.SpotClose : "", FundingSum(a, Now - Day, Now)]);
        }

        _state.RiskRows.Add(string.Join(',', row.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))));
    }

    private void WriteTelemetry()
    {
        Write(Config.RiskLogPath, RiskHeader(), _state.RiskRows);
        var tail = Config.Assets.Select((a, i) => string.Join(',', Time(Now), "unmatched_max", a.Name,
            Invariant($"qty={_state.Assets[i].UnmatchedMaxQuantity} hours={_state.Assets[i].UnmatchedMaxHours}"), "", ""));
        Write(Config.EventLogPath, "time,type,asset,detail,spot_qty,perp_qty", _state.EventRows.Concat(tail));
    }

    private static void Write(string? path, string header, IEnumerable<string> rows)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var text = new StringBuilder(header).Append('\n');
        foreach (string row in rows)
        {
            text.Append(row).Append('\n');
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, text.ToString());
    }
}
