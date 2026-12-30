using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Trading;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging;

namespace NewsitV3;
public sealed record ExecutionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public required CandleSeries ExecutionSeries { get; init; }
    public required Announcement[] Events { get; init; }
    public required long EvalStart { get; init; }
    public required long EvalEnd { get; init; }
    public int LatencyMinutes { get; init; } = 1;
}
/// <summary>Fixed selected rule. Hourly bars evaluate signals; only observed minute bars may authorize execution.</summary>
public sealed class MinuteExecutionStrategy : Strategy<ExecutionConfig>
{
    private const long M=60000,H=Reaction.H;
    readonly Dictionary<long,decimal> history=new();
    readonly Queue<long> times=new();
    readonly Announcement[] events;
    readonly List<(Announcement E,Signal S)> pending=new();
    int cursor;
    long plannedExit=-1;
    decimal signed;
    Instrument? instrument;
    public MinuteExecutionStrategy(ExecutionConfig cfg):base(cfg)
    {
        if(cfg.LatencyMinutes is not(1 or 2)||cfg.EvalEnd<=cfg.EvalStart||cfg.ExecutionSeries==cfg.CandleSeries)
        {
            throw new ArgumentException("Invalid minute execution sensitivity");
        }
        events=cfg.Events.OrderBy(e=>e.ReleaseMs).ToArray();
        if(events.Select(e=>e.ReleaseMs).Distinct().Count()!=events.Length)
        {
            throw new ArgumentException("Duplicate calendar release");
        }
    }
    protected override void OnStart()
    {
        if (Clock is not TestClock)
        {
            throw new InvalidOperationException("Newsit is intended for deterministic paper/backtest execution only.");
        }
        instrument=Cache.Instrument(Config.MarketKey)??throw new InvalidOperationException("Missing instrument");
        SubscribeBars(Config.CandleSeries);
        SubscribeBars(Config.ExecutionSeries);
    }
    protected override void OnBar(Bar b)
    {
        long t=b.EventTime.ToMilliseconds();
        if(b.IsRevision||b.Volume.Value<=0||t%M!=0)
        {
            throw new InvalidOperationException("Invalid bar");
        }
        if(signed!=0&&t>plannedExit+15*M)
        {
            throw new InvalidOperationException("No verified liquid exit in the fixed 15 minute allowance");
        }
        if(b.CandleSeries==Config.CandleSeries)
        {
            if(t%H!=0||times.Count>0&&t<=times.Last())
            {
                throw new InvalidOperationException("Invalid hour clock");
            }
            history.Add(t,b.Close.Value);times.Enqueue(t);
            while(times.Count>200)
            {
                history.Remove(times.Dequeue());
            }
            while(cursor<events.Length&&Reaction.Decision(events[cursor].ReleaseMs,1)<=t)
            {
                var e=events[cursor++];
                pending.Add((e,Reaction.Decide(history,e.ReleaseMs,1,"short-follow",t)));
            }
            // Expire missing entries as soon as the hour clock proves the deadline has passed.
            foreach(var p in pending.Where(p=>p.S.DecisionMs+H+Config.LatencyMinutes*M<t).ToArray())
            {
                pending.Remove(p);
                string status=Filter(p.S)??(p.S.Side==0?p.S.Reason:"missing-entry");
                Report(p.E,p.S,status,t);
            }
            return;
        }
        if(b.CandleSeries!=Config.ExecutionSeries||t%H==0)
        {
            throw new InvalidOperationException("Unexpected execution series");
        }
        if(signed!=0&&t>=plannedExit&&Math.Abs(signed)<=b.Volume.Value*.1m)
        {
            CloseAllPositions(Config.MarketKey,tags:["exit:fixed-horizon-minute"]);
        }
        foreach(var p in pending.Where(p=>p.S.DecisionMs+H+Config.LatencyMinutes*M<=t).ToArray())
        {
            pending.Remove(p);
            string? status=Filter(p.S);
            if(status is null)
            {
                long due=p.S.DecisionMs+H+Config.LatencyMinutes*M;
                if(p.S.Side==0)
                {
                    status=p.S.Reason;
                }
                else if(t!=due)
                {
                    status="missing-entry";
                }
                else
                {
                    decimal qty=decimal.Floor(750m/p.S.ReferenceClose*1000m)/1000m;
                    if(qty>b.Volume.Value*.1m)
                    {
                        status="entry-volume-insufficient";
                    }
                    else if(qty>0&&instrument is not null&&Portfolio.IsFlat(Config.MarketKey))
                    {
                        SubmitOrder(OrderFactory.Market(Config.MarketKey,OrderSide.Sell,instrument.MakeQuantity(qty),timeInForce:TimeInForce.Ioc));
                        plannedExit=t+24*H;
                        status="submitted";
                    }
                    else
                    {
                        status="entry-unavailable";
                    }
                }
            }
            Report(p.E,p.S,status,t);
        }
    }
    private string? Filter(Signal s)
    {
        long a=s.DecisionMs+H+Config.LatencyMinutes*M,b=a+24*H;
        if(a<Config.EvalStart||b+15*M>Config.EvalEnd)
        {
            return "outside-eval-period";
        }
        if(a<=plannedExit)
        {
            return "overlapping";
        }
        return null;
    }
    private void Report(Announcement e,Signal s,string status,long now) =>
        Log.LogInformation("NEWSIT3MIN {Row}",FormattableString.Invariant($"{e.Id},{s.DecisionMs},{s.Side},{status},{s.Z:F8},{now}"));
    protected override void OnOrderFilled(OrderFilled e)
    {
        signed+=(e.IsBuy?1m:-1m)*e.LastQty.Value;
        if(signed==0m)
        {
            plannedExit=Math.Max(plannedExit,e.EventTime.ToMilliseconds());
        }
        if(signed>0m)
        {
            throw new InvalidOperationException("Unexpected reversal");
        }
    }
    protected override void OnStop()
    {
        if(!Portfolio.IsFlat(Config.MarketKey))
        {
            throw new InvalidOperationException("Unclosed minute execution position");
        }
    }
}
