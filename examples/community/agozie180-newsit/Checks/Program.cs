using NewsitV3;
static void Check(bool ok, string name)
{
    if (!ok)
    {
        throw new Exception(name);
    }
    Console.WriteLine($"PASS {name}");
}
long h=Reaction.H,t=500*h;
Dictionary<long,decimal> tape=new();
for(int i=-168;i<=0;i++)
{
    tape[t+i*h]=10000+(i%2)*10;
}
tape[t+h]=9900;tape[t+2*h]=10200;
var s=Reaction.Decide(tape,t,1,"short-follow",t+h);
Check(s.Side==-1,"Downward public response shorts");
Check(s.DecisionMs==t+h,"On-hour release plus one observed hour");
var r=Reaction.Decide(tape,t,1,"short-follow",t+h-1);
Check(r.Side==0&&r.Reason=="missing-decision","No early order");
tape[t+2*h]=1m;
Check(Reaction.Decide(tape,t,1,"short-follow",t+h)==s,"Mutating future close does not change signal");
tape[t+h]=11000m;
Check(Reaction.Decide(tape,t,1,"short-follow",t+h).Side==0,"No long trade in selected short-follow");
Check(Reaction.Decide(tape,t,1,"follow",t+h).Side==1,"Follow positive impulse");
Check(Reaction.Decide(tape,t,1,"fade",t+h).Side==-1,"Fade positive impulse");
tape[t+h]=10000m;
Check(Reaction.Decide(tape,t,1,"follow",t+h).Side==0,"No shock no trade");
tape[t+2*h]=9900m;
Check(Reaction.Decide(tape,t+h/2,1,"short-follow",t+2*h).Side==-1,"Half-hour release uses full-hour confirmation and last prior complete anchor");
tape.Remove(t-100*h);
Check(Reaction.Decide(tape,t,1,"follow",t+h).Reason=="incomplete-past","No interpolated missing history");
foreach(int n in new[]{1,2,4,24})
{
    Check(Reaction.Decision(t+h/2,n)==t+(n+1L)*h,"Correct observation boundary "+n);
}
