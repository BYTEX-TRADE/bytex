using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging;

namespace NewsitV3;
public sealed class Plugin : IPlugin
{
    public string Id => "agozie180.newsit-v3";
    public string Version => "3.0.0";
    public void Register(IPluginRegistry registry) { }
}
public sealed record Announcement(string Id,long ReleaseMs);
public sealed record Signal(int Side,string Reason,long DecisionMs,decimal ReferenceClose,double Z);
public static class Reaction
{
    public const long H=3600000;
    public static long Anchor(long release) => release/H*H;
    public static long Decision(long release,int observation) => ((release+H-1)/H+observation)*H;
    public static Signal Decide(Dictionary<long,decimal> close,long release,int observation,string mode,long asOf)
    {
        long a=Anchor(release),d=Decision(release,observation);
        if(asOf!=d)
        {
            return new(0,"missing-decision",d,0,0);
        }
        for(long x=a-168*H;x<=d;x+=H)
        {
            if(!close.TryGetValue(x,out var px)||px<=0)
            {
                return new(0,"incomplete-past",d,0,0);
            }
        }
        double[] rs=new double[24];
        for(int i=0;i<24;i++){long t=a-(23-i)*H;rs[i]=Math.Log((double)(close[t]/close[t-H]));}
        double mean=rs.Average(); double sigma=Math.Sqrt(rs.Sum(x=>(x-mean)*(x-mean))/23);
        double move=Math.Log((double)(close[d]/close[a]));
        double z=sigma==0?0:move/(sigma*Math.Sqrt((double)(d-a)/H));
        if(mode=="always-long")
        {
            return new(1,"beta-control",d,close[d],z);
        }
        if(mode=="always-short")
        {
            return new(-1,"short-beta",d,close[d],z);
        }
        if(Math.Abs(z)<.5)
        {
            return new(0,"weak-shock",d,close[d],z);
        }
        int s=Math.Sign(move);
        if(mode=="fade")
        {
            s=-s;
        }
        if(mode=="long-follow"&&s<0)
        {
            return new(0,"long-filter",d,close[d],z);
        }
        if(mode=="short-follow"&&s>0)
        {
            return new(0,"short-filter",d,close[d],z);
        }
        if(mode=="trend-follow"&&s*(close[a]-close[a-168*H])<=0)
        {
            return new(0,"trend-filter",d,close[d],z);
        }
        return new(s,"signal",d,close[d],z);
    }
}
public sealed record Config : StrategyConfig
{
    public required MarketKey MarketKey {get;init;}
    public required CandleSeries CandleSeries {get;init;}
    public required Announcement[] Events {get;init;}
    public required long EvalStart {get;init;}
    public required long EvalEnd {get;init;}
    public int Observation {get;init;}=1;
    public int Holding {get;init;}=24;
    public string Mode {get;init;}="short-follow";
}
public sealed class Strategy : Strategy<Config>
{
    readonly Dictionary<long,decimal> close=new();
    readonly Queue<long> times=new();
    readonly Announcement[] arrivals;
    readonly List<(Announcement E, Signal D)> pending=new();
    int cursor; long plannedEnd=-1; decimal signed=0; Instrument? instrument;
    public Strategy(Config cfg):base(cfg)
    {
        if(cfg.Observation is not(1 or 2 or 4 or 24)||cfg.Holding is not(1 or 2 or 4 or 24 or 168 or 720)||cfg.Mode is not("follow" or "fade" or "long-follow" or "short-follow" or "trend-follow" or "always-long" or "always-short")
           ||cfg.EvalEnd<=cfg.EvalStart)
        {
            throw new ArgumentException("Invalid frozen study configuration");
        }
        arrivals=cfg.Events.OrderBy(e=>e.ReleaseMs).ToArray();
        if(arrivals.Select(e=>e.ReleaseMs).Distinct().Count()!=arrivals.Length||arrivals.Select(e=>e.Id).Distinct().Count()!=arrivals.Length)
        {
            throw new ArgumentException("Duplicate event");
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
    }
    protected override void OnBar(Bar b)
    {
        long t=b.EventTime.ToMilliseconds(),H=Reaction.H;
        if(b.CandleSeries!=Config.CandleSeries||b.IsRevision||t%H!=0||b.Volume.Value<=0||times.Count>0&&t<=times.Last())
        {
            throw new InvalidOperationException("Invalid imported bar");
        }
        close.Add(t,b.Close.Value);times.Enqueue(t);
        while(times.Count>200)
        {
            close.Remove(times.Dequeue());
        }
        while(cursor<arrivals.Length&&Reaction.Decision(arrivals[cursor].ReleaseMs,Config.Observation)<=t)
        {
            var e=arrivals[cursor++];var d=Reaction.Decide(close,e.ReleaseMs,Config.Observation,Config.Mode,t);
            pending.Add((e,d));
        }
        // Closing funds at the end of the intended session happens before any later release may occupy the next hour.
        if(signed!=0&&t>=plannedEnd)
        {
            if(t!=plannedEnd)
            {
                throw new InvalidOperationException("Missing scheduled exit bar");
            }
            CloseAllPositions(Config.MarketKey,tags:["exit:fixed-horizon"]);
        }
        foreach(var p in pending.Where(x=>x.D.DecisionMs+H<=t).ToArray())
        {
            pending.Remove(p);
            long a=p.D.DecisionMs+H,end=a+Config.Holding*H;
            string why=p.D.Reason;
            if(a<Config.EvalStart||end>Config.EvalEnd)
            {
                why="outside-eval-period";
            }
            else if(a<=plannedEnd)
            {
                why="overlapping";
            }
            else if(p.D.Side!=0)
            {
                if(t!=a)
                {
                    why="missing-entry";
                }
                else
                {
                    decimal size=decimal.Floor(750m/p.D.ReferenceClose*1000m)/1000m;
                    if(size>b.Volume.Value*.1m)
                    {
                        why="entry-volume-insufficient";
                    }
                    else if(size>0m&&instrument is not null&&Portfolio.IsFlat(Config.MarketKey))
                    {
                        SubmitOrder(OrderFactory.Market(Config.MarketKey,p.D.Side>0?OrderSide.Buy:OrderSide.Sell,instrument.MakeQuantity(size),timeInForce:TimeInForce.Ioc));
                        plannedEnd=end;why="submitted";
                    }
                    else
                    {
                        why="entry-unavailable";
                    }
                }
            }
            Log.LogInformation("NEWSIT3 {Row}",FormattableString.Invariant($"{p.E.Id},{p.D.DecisionMs},{p.D.Side},{why},{p.D.Z:F8}"));
        }
    }
    protected override void OnOrderFilled(OrderFilled f)
    {
        signed+=(f.IsBuy?1m:-1m)*f.LastQty.Value;
    }
    protected override void OnStop()
    {
        if(!Portfolio.IsFlat(Config.MarketKey))
        {
            throw new InvalidOperationException("Remaining open position");
        }
    }
}
