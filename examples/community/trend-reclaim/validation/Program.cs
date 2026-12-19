using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Examples;

var instrument = TestData.BtcUsdt();
var series = new CandleSeries(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
var archive = new MarketArchive(args[0]);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(TestData.RandomWalkBars(instrument, series, 5000, seed: int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture)));
