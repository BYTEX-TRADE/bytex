namespace SegregatedCarry;

public sealed partial class SegregatedCarryStrategy
{
    private void Flatten(Tick tick)
    {
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            decimal q = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
            if (q > 0m && !tick.Locked[i] && tick.Fresh[i])
            {
                Reduce(tick, i, q, "flatten", "");
            }
        }
    }

    /// <summary>Perp wallet equity and maintenance; unified pools the whole account. Money leaving is already gone.</summary>
    private (decimal Equity, decimal Maintenance, decimal Notional, decimal Excursion) PerpBook(Tick tick, IReadOnlyList<decimal> quantity)
    {
        decimal equity = Config.Unified ? tick.Equity : Cash(PerpVenue) - PendingDebit(PerpVenue) + PerpUnrealized();
        decimal maintenance = 0m, notional = 0m, weighted = 0m;
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            AssetState a = _state.Assets[i];
            decimal n = quantity[i] * a.PerpClose;
            notional += n;
            maintenance += n * _perp[i].MarginMaint;
            weighted += n * (ExcursionCvar(i) ?? 0m);
            if (Config.Unified)
            {
                maintenance += quantity[i] * a.SpotClose * _spot[i].MarginMaint;
            }
        }

        return (equity, maintenance, notional, notional > 0m ? weighted / notional : 0m);
    }

    private void TrimForLiquidity(Tick tick)
    {
        var book = PerpBook(tick, tick.PerpQty);
        if (book.Notional <= 0m || RiskEngine.Buffer(book.Equity, book.Maintenance, book.Notional) >= Config.Kappa * book.Excursion)
        {
            return;
        }

        decimal fraction = RiskEngine.LarTrimFraction(book.Equity, book.Maintenance, book.Notional,
            Config.LarRestore * Config.Kappa * book.Excursion, Config.PerpTakerFee);
        string detail = Invariant($"buffer={RiskEngine.Buffer(book.Equity, book.Maintenance, book.Notional)} required={Config.Kappa * book.Excursion} fraction={fraction}");
        for (int i = 0; i < Config.Assets.Count; i++)
        {
            decimal held = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
            if (held > 0m && !tick.Locked[i] && tick.Fresh[i])
            {
                Reduce(tick, i, Math.Min(held, RiskEngine.Lattice(held * fraction, Step(i), up: true)), "lar_trim", detail);
            }
        }
    }

    private bool EntrySignal(int i, decimal phi)
    {
        AssetState a = _state.Assets[i];
        if (Config.EntryMultiple == 0m)
        {
            return phi > 0m;
        }

        // phi > 0 as well: a basis-only entry would be exited at the very next decision.
        decimal cost = 2m * (Config.SpotTakerFee + Config.PerpTakerFee);
        return phi > 0m && (phi * Config.HorizonDays) + ((a.PerpClose - a.SpotClose) / a.SpotClose) > Config.EntryMultiple * cost;
    }

    /// <summary>The 00/08/16 decision: carry exits, BaR / GZ reductions, then entries and upsizes.</summary>
    private void Decide(Tick tick)
    {
        int n = Config.Assets.Count;
        decimal[] phi = _state.Assets.Select(Phi).ToArray();
        var keep = new List<int>();
        var passes = new bool[n];
        for (int i = 0; i < n; i++)
        {
            AssetState a = _state.Assets[i];
            decimal held = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
            if (held > 0m && phi[i] < 0m)
            {
                if (!tick.Locked[i] && tick.Fresh[i])
                {
                    Reduce(tick, i, held, "exit", Invariant($"phi={phi[i]}"));
                }

                continue;
            }

            passes[i] = tick.Fresh[i] && a.Returns.Count > 0 && EntrySignal(i, phi[i]) && (held > 0m || Now >= a.CooldownUntil);
            if (held > 0m || passes[i])
            {
                keep.Add(i);
            }
        }

        if (keep.Count == 0)
        {
            return;
        }

        decimal[] cvar = keep.Select(i => TailStatistics.ExpectedShortfall(Losses([(i, 1m)]), 0.99m)).ToArray();
        decimal[] weight = RiskEngine.Weights(keep.Select(i => phi[i]).ToArray(), cvar, Config.Weights == "equal");
        decimal gz = Config.Gz ? RiskEngine.GrossmanZhou(tick.Equity, _state.Peak, Config.DrawdownLimit) : 1m;
        decimal alphaCap = (Config.Unified ? Config.UnifiedCap : Config.Alpha) * tick.Equity;
        decimal barCap = decimal.MaxValue;
        if (Config.BasisRisk)
        {
            decimal[] losses = Losses(keep.Select((i, k) => (i, weight[k])).ToList());
            barCap = losses.Length == 0 ? 0m : RiskEngine.BasisCap(tick.Equity, Config.BasisLimit, TailStatistics.ExpectedShortfall(losses, 0.99m));
        }

        decimal cap = Math.Min(gz * alphaCap, barCap);
        decimal[] current = Enumerable.Range(0, n).Select(i => Math.Min(tick.SpotQty[i], tick.PerpQty[i]) * _state.Assets[i].SpotClose).ToArray();
        decimal deadband = Config.Deadband * tick.Equity;
        decimal kept = keep.Sum(i => current[i]);

        // Alpha never forces a reduction (price drift is left to LaR): only BaR, and GZ once its own cut of the alpha
        // target clears the deadband (or takes it to zero). The deadband is tested on the total, trimmed pro rata.
        bool gzBinds = gz < 1m && (gz == 0m || (1m - gz) * alphaCap > deadband);
        decimal reductionCap = Math.Min(barCap, gzBinds ? gz * alphaCap : decimal.MaxValue);
        if (kept > reductionCap && (reductionCap == 0m || kept - reductionCap > deadband))
        {
            foreach (int i in keep)
            {
                decimal held = Math.Min(tick.SpotQty[i], tick.PerpQty[i]);
                if (held > 0m && !tick.Locked[i] && tick.Fresh[i])
                {
                    decimal excess = current[i] - (current[i] * reductionCap / kept);
                    decimal q = reductionCap == 0m ? held : Math.Min(held, RiskEngine.Lattice(excess / _state.Assets[i].SpotClose, Step(i), up: true));
                    Reduce(tick, i, q, "cap_reduce", Invariant($"gz={gz} barCap={(barCap == decimal.MaxValue ? -1m : barCap)} notional={kept}"));
                }
            }

            return;
        }

        var delta = new decimal[n];
        for (int k = 0; k < keep.Count; k++)
        {
            int i = keep[k];
            decimal want = (weight[k] * cap) - current[i];
            if (passes[i] && !tick.Locked[i] && want > deadband && (!Config.Lar || ExcursionCvar(i) is not null))
            {
                delta[i] = want;
            }
        }

        Size(tick, delta, cap - current.Sum());
        for (int i = 0; i < n; i++)
        {
            if (delta[i] > deadband)
            {
                Open(tick, i, delta[i] / _state.Assets[i].SpotClose, current[i] == 0m ? "enter" : "upsize",
                    Invariant($"phi={phi[i]} gz={gz} cap={cap} equity={tick.Equity}"));
            }
        }
    }

    /// <summary>Scales the upsizes to the alpha room, the free cash, the initial margin and the LaR restore level.</summary>
    private void Size(Tick tick, decimal[] delta, decimal room)
    {
        decimal total = delta.Sum();
        if (total <= 0m)
        {
            return;
        }

        decimal scale = Math.Min(1m, Math.Max(0m, room) / total);
        decimal limit = 1m + Config.OpenBand;
        decimal initial = 1m / Config.Leverage;

        // Spot cost at the tick-rounded limit price, exactly as the venue reserves it.
        decimal atLimit = Enumerable.Range(0, delta.Length).Where(i => delta[i] > 0m)
            .Sum(i => delta[i] / _state.Assets[i].SpotClose * _spot[i].MakePrice(_state.Assets[i].SpotClose * limit).Value);
        if (Config.Unified)
        {
            scale = Math.Min(scale, Math.Max(0m, Free(PerpVenue)) / ((atLimit * (1m + Config.SpotTakerFee)) + (total * limit * (initial + Config.PerpTakerFee))));
        }
        else
        {
            decimal cash = Math.Max(0m, Free(SpotVenue) - PendingDebit(SpotVenue) - tick.SpotReserved - 1m); // 1 USDT: venue rounding of fees
            scale = Math.Min(scale, cash / (atLimit * (1m + Config.SpotTakerFee)));
            decimal margin = Math.Max(0m, Free(PerpVenue) - PendingDebit(PerpVenue));
            scale = Math.Min(scale, margin / (total * limit * (initial + Config.PerpTakerFee)));
        }

        if (Config.Lar)
        {
            var book = PerpBook(tick, tick.PerpQty);
            decimal headroom = book.Equity - book.Maintenance, needed = 0m;
            for (int i = 0; i < Config.Assets.Count; i++)
            {
                AssetState a = _state.Assets[i];
                decimal per = Config.LarRestore * Config.Kappa * (ExcursionCvar(i) ?? 0m);
                decimal notional = tick.PerpQty[i] * a.PerpClose;
                headroom -= notional * per;
                decimal added = delta[i] * a.PerpClose / a.SpotClose;
                needed += added * (per + _perp[i].MarginMaint + Config.PerpTakerFee);
                if (Config.Unified)
                {
                    needed += delta[i] * _spot[i].MarginMaint;
                }
            }

            scale = Math.Min(scale, needed > 0m ? Math.Max(0m, headroom) / needed : 0m);
        }

        for (int i = 0; i < delta.Length; i++)
        {
            delta[i] *= scale;
        }
    }
}
