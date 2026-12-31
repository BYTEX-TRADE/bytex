using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Identifiers;
using Bytex.Data;
using System.Globalization;
if(args.Length!=3)
{
    throw new ArgumentException("catalog funding.csv MarketKey");
}
var key=MarketKey.Parse(args[2]);
var rates=File.ReadLines(args[1]).Skip(1).Select(l=>
{
    var x=l.Split(','); var t=UnixNanos.FromMilliseconds(long.Parse(x[0],CultureInfo.InvariantCulture));
    return new FundingRateUpdate(key,decimal.Parse(x[1],CultureInfo.InvariantCulture),null,t,t);
}).ToArray();
var archive=new MarketArchive(args[0]);
await archive.WriteFundingRatesAsync(rates);
var reread=await archive.FundingRatesAsync(key);
if(reread.Count!=rates.Length||!reread.OrderBy(x=>x.EventTime.Value).SequenceEqual(rates.OrderBy(x=>x.EventTime.Value)))
{
    throw new InvalidOperationException("Funding import/readback mismatch");
}
Console.WriteLine($"Verified {reread.Count} exact source funding timestamps and rates.");
