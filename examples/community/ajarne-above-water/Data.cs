#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

// Builds the candles and funding rates the backtest reads, in data/ajarne-above-water, which git ignores. Run it from the
// repository root:
//
//   dotnet run --file examples/community/ajarne-above-water/Data.cs            the perpetuals on the monthly lists
//   dotnet run --file examples/community/ajarne-above-water/Data.cs -- lists   builds the lists again and compares them (slow)
//
// Everything comes from Binance's public archive, data.binance.vision. No key is needed. The data are checked by SHA-256, so
// every machine gets the same ones or an error.
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string Folder = "data/ajarne-above-water";
const string Digest = "31480862619c5773bd6b81703babe1fd25787edbb50d5f5c6d6dc1b6cd98dffd";

// Up to the last month in backtest.json the archive has daily candles of 935 perpetuals against USDT, delisted ones included.
// These 673 are taken as coins. Left out are shares, funds, metals, indices and currencies, sorted by hand from their names, and 25
// names that I could not place. None of those 25 was ever among the 60 most traded, and no share was ever on a list:
// AAOI AAPL ABBV ACN ADBE AGPU AKAM ALAB ALL AMAT AMC AMD AMDL AMGN AMZN ANET ANTHROPIC APLD APP ARM ARTY ARX ASML ASTS AVGO
// AXTI BABA BAC BBX BE BILL BITO BLUEBIRD BMNR BNC BOT BRKB BSP BTCDOM BWET BX BYD BZ CAP CBRS CCJ CEG CIEN CL COHR COIN
// COPPER COST CRCL CRDO CRM CRML CRWD CRWV CSCO CSOPSAMSUNG2L CSOPSKHYNIX2L CT CTR CVNA CXMT CYPH DDOG DEFI DELL DIS DJT DKNG
// DOS DOTECO DRAM EBAY EIDO EQT ETN EWJ EWT EWY EWZ EWZS FLEX FLNC FOOTBALL FRHC FWDI GDX GEV GIGADEV GLW GME GOOGL GPRO GS
// GTLB HANMI HD HIMS HK0625 HK0700 HK0992 HK1810 HK1888 HOOD HPE HUT HYUNDAI IBIT IBKR IBM IGV INTC INTW INX IONQ IREN IWM JNJ
// JPM KLAC KO KODEX200 KORU KSTR KUAISHOU LGELECTRONICS LITE LLY LRCX LYTE MARA MCD MDB MEITUAN MELI META MINIMAX MOONSHOT MP
// MRK MRNA MRVL MSFT MSTR MSTU MU MUU MVLL NATGAS NAVER NBIS NET NFLX NIO NKE NOK NOW NVDA NVDL NVO O OKLO ONDS OPENAI ORCL
// OURA OXY PANW PATH PAXG PAYP PDD PENG PFE PLTR PONS POPMART PYPL QCOM QNTX QQQ RAM RDDT RDW RIVN RKLB RUM SAMSUNG SAMSUNGEM
// SECZ SHAZ SHOP SKDD SKHY SKHYNIX SKUU SLX SMCI SMH SMR SNDK SNOW SNPS SNXX SOFI SONY SOXL SOXS SOXX SPCX SPY SQQQ STM STRC
// STXX TBT TEAM TEM TENCENT TER TMF TQQQ TSLA TSLL TSM TTWO TWST TXN TZA UBER UNH UNITREE URNM USAR USDBRL USDC USDEX UVXY V
// VKTX VRT VST WDC WMT XAG XAU XAUT XBI XIAOMI XLE XOM XPD XPT ZCSH ZHIPU ZHONGJI ZM ZS
const string Coins = """
    0G 1000000BOB 1000000MOG 1000BONK 1000BTTC 1000CAT 1000CHEEMS 1000FLOKI 1000LUNC 1000PEPE 1000RATS 1000SATS 1000SHIB 1000WHY
    1000X 1000XEC 1INCH 1MBABYDOGE 2Z 4 42 A A2Z AAVE ACE ACH ACT ACU ACX ADA AERGO AERO AEVO AGIX AGLD AGT AI AI16Z AIA
    AIGENSYN AIN AIO AIOT AIXBT AKE AKRO AKT ALCH ALGO ALICE ALLO ALPACA ALPHA ALPINE ALT AMB ANC ANIME ANKR ANT APE API3 APR
    APT AR ARB ARC ARIA ARK ARKM ARPA ASR ASTER ASTR AT ATA ATH ATOM AUCTION AUDIO AVA AVAAI AVAX AVNT AWE AXL AXS AZTEC B B2 B3
    BABY BADGER BAKE BAL BAN BANANA BANANAS31 BAND BANK BARD BAS BASED BAT BB BCH BDXN BEAMX BEAT BEL BERA BICO BID BIGTIME BIO
    BIRB BLESS BLUAI BLUR BLZ BMT BNB BNT BNX BOB BOME BOND BR BRETT BREV BROCCOLI714 BROCCOLIF3B BSB BSV BSW BTC BTCST BTR BTS
    BTT BTW BULLA BZRX C C98 CAKE CARV CAT CATI CC CELO CELR CETUS CFG CFX CGPT CHESS CHILLGUY CHIP CHR CHZ CKB CLANKER CLO COAI
    COCOS COLLECT COMBO COMMON COMP COOKIE COS COTI COW CROSS CRV CTK CTSI CUDIS CVC CVX CYBER CYS D DAM DAR DASH DATAIP DEEP
    DEGEN DEGO DENT DEXE DF DGB DIA DMC DODO DODOX DOGE DOGS DOLO DOOD DOT DRIFT DUSK DYDX DYM EDEN EDGE EDU EGLD EIGEN ELSA ENA
    ENJ ENS ENSO EOS EPIC EPT ERA ESP ESPORTS ETC ETH ETHFI ETHW EUL EVAA F FARTCOIN FET FF FHE FIDA FIGHT FIL FIO FIS FLM FLOCK
    FLOW FLUID FLUX FOGO FOLKS FORM FORTH FRAX FRONT FTM FTT FUN FXS G GAL GALA GAS GENIUS GHST GIGGLE GLM GLMR GMT GMX GOAT GPS
    GRAM GRASS GRIFFAIN GRT GRVT GTC GUA GUN GWEI H HAEDAL HANA HBAR HEI HEMI HFT HIFI HIGH HIPPO HIVE HMSTR HNT HOLO HOME HOOK
    HOT HUMA HYPE HYPER ICNT ICP ICX ID IDEX IDOL ILV IMX IN INIT INJ IO IOST IOTA IOTX IP IR IRYS JASMY JCT JELLYJELLY JOE JST
    JTO JUP KAIA KAITO KAS KAT KAVA KDA KEEP KERNEL KEY KGEN KITE KLAY KMNO KNC KOMA KSM LA LAB LAYER LDO LEND LEVER LIGHT LINA
    LINEA LINK LISTA LIT LOKA LOOM LPT LQTY LRC LSK LTC LUMIA LUNA LUNA2 LYN M MAGIC MAGMA MANA MANTA MANTRA MARSCOIN MASK MATIC
    MAV MAVIA MBL MBOX MDT ME MEGA MELANIA MEME MEMEFI MERL MET METIS MEW MILK MINA MIRA MITO MKR MLN MMT MOCA MON MOODENG
    MORPHO MOVE MOVR MTL MUBARAK MYRO MYX NAORIS NEAR NEIRO NEIROETH NEO NEWT NFP NIGHT NIL NKN NMR NOM NOT NTRN NU NULS NXPC
    OBOL OCEAN OG OGN OL OM OMG OMNI ON ONDO ONE ONG ONT OP OPEN OPG OPN ORBS ORCA ORDER ORDI OXT PARTI PENDLE PENGU PEOPLE PERP
    PHA PHAROS PHB PIEVERSE PIPPIN PIXEL PLAY PLUME PNUT POL POLYX PONKE POPCAT PORT3 PORTAL POWER POWR PREDICT PRL PROM PROMPT
    PROVE PTB PUFFER PUMP PUMPBTC PUNDIX PYTH Q QNT QTUM QUICK RAD RARE RAVE RAY RAYSOL RDNT RE RECALL RED REEF REI REN RENDER
    RESOLV REZ RIF RIVER RLC RLS RNDR ROBO RONIN ROSE RPL RSR RUNE RVN RVV S SAFE SAGA SAHARA SAND SANTOS SAPIEN SC SCR SCRT SEI
    SENT SFP SHELL SIGN SIREN SKATE SKL SKR SKY SKYAI SLERF SLP SNT SNX SOL SOLV SOMI SONIC SOON SOPH SPACE SPELL SPK SPORTFUN
    SPX SQD SRM SSV STABLE STAR STBL STEEM STG STMX STO STORJ STPT STRAX STRK STX SUI SUN SUPER SUSHI SWARMS SWELL SXP SXT SYN
    SYRUP SYS T TA TAC TAG TAIKO TAKE TANSSI TAO THE THETA TIA TLM TNSR TOKEN TOMO TON TOSHI TOWNS TRADOOR TRB TREE TRIA TROY
    TRU TRUMP TRUST TRUTH TRX TST TURBO TURTLE TUT TWT UAI UB UMA UNFI UNI US USELESS USTC USUAL UXLINK VANA VANRY VELODROME
    VELVET VET VFY VIC VIDT VINE VIRTUAL VOXEL VTHO VVV W WAL WAVES WAXP WCT WEN WET WIF WLD WLFI WOO XAI XAN XCN XEM XLM XMR
    XNY XPIN XPL XRP XTZ XVG XVS YALA YB YFI YFII YGG ZAMA ZBT ZEC ZEN ZEREBRO ZEST ZETA ZIL ZK ZKC ZKJ ZKP ZORA ZRC ZRO ZRX 哈基米
    币安人生 我踏马来了 牛来 龙虾
    """;

if (args is not ([] or ["lists"]))
{
    Console.Error.WriteLine("The only option is 'lists'.");
    return 1;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
JsonNode config = JsonNode.Parse(File.ReadAllText("examples/community/ajarne-above-water/backtest.json"))!;
SortedDictionary<string, string[]> lists = new(
    config["strategies"]![0]!["payload"]!["lists"]!.AsObject().ToDictionary(l => l.Key, l => l.Value!.GetValue<string>().Split(' ')), StringComparer.Ordinal);
using HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 32 }) { Timeout = TimeSpan.FromMinutes(5) };
if (args is ["lists"])
{
    return await CheckLists();
}

// The archive adds to what is there, so building it twice would double every candle and every payment.
if (Directory.Exists(Folder))
{
    Console.Error.WriteLine($"{Folder} exists already. Delete it to build it again.");
    return 1;
}

// Unique staging directory so concurrent builds cannot overwrite an existing catalog.
string unfinished = Folder + "." + Guid.NewGuid().ToString("N") + ".partial";

MarketArchive archive = new(unfinished);
UnixNanos start = UnixNanos.Parse(lists.Keys.First() + "-01T00:00:00Z");
using IncrementalHash everything = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
int days = 0, settlements = 0, unsettled = 0;
string[] wanted = [.. lists.Values.SelectMany(l => l).Distinct().Order(StringComparer.Ordinal)];
foreach (string coin in wanted)
{
    // Every month on a list, the four before it, enough for any high and average, and the one after it, in which the rest of the
    // holding is closed. Nothing later than the last list is asked for.
    string[] listed = [.. lists.Where(l => l.Value.Contains(coin)).Select(l => l.Key)];
    string[] months = [.. listed.SelectMany(m => Enumerable.Range(-4, 6).Select(n => Shift(m, n))).Where(m => string.CompareOrdinal(m, lists.Keys.Last()) <= 0).Distinct().Order(StringComparer.Ordinal)];
    Task<List<string[]>> rest = Funding(coin, months);
    List<string[]> candles = await Candles(coin, months), funding = await rest;

    // The contract gets as many decimals as its prices ever use, and trades in steps of as many as its volume has on most days.
    byte price = candles.SelectMany(f => f[1..5]).Max(Decimals), size = candles.Select(f => Decimals(f[5])).Order().ElementAt(candles.Count / 2);
    CryptoPerpetual market = new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(coin + "USDT-PERP"), new Venue("BINANCE")),
        RawSymbol = new Symbol(coin + "USDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(coin),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = price,
        PriceIncrement = new Price(Step(price), price),
        SizePrecision = size,
        SizeIncrement = new Quantity(Step(size), size),
        MinQuantity = new Quantity(Step(size), size),
        MarginInit = 0.1m, // a tenth of its value to open a contract, a twentieth to keep it
        MarginMaint = 0.05m,
        MakerFee = 0.001m, // the fee of 0.05%, and as much again for the spread
        TakerFee = 0.001m,
        EventTime = start,
        CreatedTime = start,
    });
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/{market.Id.Value.Split('/', 2)[1]}/day/1/last/provider");
    List<Bar> bars = new(candles.Count);
    StringBuilder text = new();
    foreach (string[] f in candles)
    {
        UnixNanos opened = UnixNanos.FromMilliseconds(Milliseconds(f)), closed = opened.AddNanos(UnixNanos.NanosPerDay);
        bars.Add(new Bar(
            series, market.MakePrice(Number(f[1])), market.MakePrice(Number(f[2])), market.MakePrice(Number(f[3])), market.MakePrice(Number(f[4])),
            market.MakeQuantity(Number(f[5])), closed, closed));
        text.Append($"{coin} {opened.ToSeconds()} {Number(f[1]):G29} {Number(f[2]):G29} {Number(f[3]):G29} {Number(f[4]):G29} {Number(f[5]):G29}\n");
    }

    // The archive stamps a settlement up to some milliseconds late. It is kept by the second.
    List<FundingRateUpdate> rates = new(funding.Count);
    foreach (string[] f in funding)
    {
        UnixNanos settled = UnixNanos.FromMilliseconds(Milliseconds(f)).FloorTo(UnixNanos.NanosPerSecond);
        rates.Add(new FundingRateUpdate(market.Id, Number(f[2]), null, settled, settled));
        text.Append($"{coin} {Milliseconds(f)} {Number(f[2]):G29}\n");
    }

    everything.AppendData(Encoding.UTF8.GetBytes(text.ToString()));
    await archive.WriteInstrumentsAsync([market]);
    await archive.WriteBarsAsync(bars);
    await archive.WriteFundingRatesAsync(rates);
    days += bars.Count;
    settlements += rates.Count;
    unsettled += candles.Select(Day).Except(funding.Select(Day)).Count(d => listed.Contains($"{d:yyyy-MM}"));
    Console.Write($"\r{Array.IndexOf(wanted, coin) + 1} of {wanted.Length} perpetuals ");
}

string actual = Convert.ToHexStringLower(everything.GetHashAndReset());
Console.WriteLine($"\r{wanted.Length} perpetuals, {lists.Count} months, {days} daily candles, {settlements} funding settlements; days on a list without a settlement: {unsettled}");
if (actual != Digest)
{
    Console.Error.WriteLine($"These are not the data the README was written with: SHA-256 {actual}, expected {Digest}.");
    return 1;
}

Directory.Move(unfinished, Folder);
Console.WriteLine($"wrote them to {Folder}, SHA-256 {Digest}");
return 0;

// One candle a day. A month's file can lack days that the archive has in files of their own, as at the end of February 2022.
async Task<List<string[]>> Candles(string coin, string[] months)
{
    SortedDictionary<DateOnly, string[]> found = [];
    foreach (string[] row in await Rows(months.Select(m => $"monthly/klines/{coin}USDT/1d/{coin}USDT-1d-{m}")))
    {
        found[Day(row)] = row;
    }

    DateOnly[] there = [.. found.Keys];
    IEnumerable<DateOnly> missing = there.Zip(there.Skip(1), (a, b) => Enumerable.Range(a.DayNumber + 1, b.DayNumber - a.DayNumber - 1)).SelectMany(d => d).Select(DateOnly.FromDayNumber);
    foreach (string[] row in await Rows(missing.Where(d => months.Contains($"{d:yyyy-MM}")).Select(d => $"daily/klines/{coin}USDT/1d/{coin}USDT-1d-{d:yyyy-MM-dd}")))
    {
        found[Day(row)] = row;
    }

    // Two kinds of days are left out. Without a trade there is no candle: the archive repeats the last price of a contract for
    // months after it is gone. And one that opens at less than half or more than twice the close of the day before was settled
    // and launched again in other units: without its first day there is a gap between the two. That is a precaution. Up to
    // November 2026 every contract that came back did so after days without a trade.
    string[][] traded = [.. found.Values.Where(row => Number(row[5]) > 0m)];
    return [.. traded.Where((row, i) => i == 0 || Day(row) > Day(traded[i - 1]).AddDays(1) || Number(row[1]) / Number(traded[i - 1][4]) is > 0.5m and < 2m)];
}

async Task<List<string[]>> Funding(string coin, string[] months) =>
    [.. (await Rows(months.Select(m => $"monthly/fundingRate/{coin}USDT/{coin}USDT-fundingRate-{m}"))).OrderBy(Milliseconds)];

async Task<List<string[]>> Rows(IEnumerable<string> files) => [.. (await Task.WhenAll(files.Select(Read))).SelectMany(rows => rows)];

// A contract that was not listed yet, or no longer, has no file.
async Task<string[][]> Read(string file)
{
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            using HttpResponseMessage answer = await http.GetAsync(new Uri($"https://data.binance.vision/data/futures/um/{file}.zip"));
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                return [];
            }

            await using ZipArchive zip = new(await answer.EnsureSuccessStatusCode().Content.ReadAsStreamAsync());
            using StreamReader reader = new(await zip.Entries[0].OpenAsync());
            return [.. (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(line => char.IsAsciiDigit(line[0])).Select(line => line.Split(','))];
        }
        catch (Exception e) when (attempt < 5 && e is HttpRequestException or IOException or OperationCanceledException)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt));
        }
    }
}

// A month's list: the 30 coins with the highest average daily volume in USDT over the 30 days before the month, among those that
// were traded on each of the 60 days before it and had a funding settlement in the archive on each of them.
async Task<int> CheckLists()
{
    string[] coins = Coins.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    string[] months = Months(Shift(lists.Keys.First(), -3), Shift(lists.Keys.Last(), -1));
    Dictionary<string, Dictionary<DateOnly, decimal>> volumes = [];
    foreach (string[] some in coins.Chunk(12))
    {
        foreach ((string coin, Dictionary<DateOnly, decimal> volume) in some.Zip(await Task.WhenAll(some.Select(Volume))))
        {
            volumes[coin] = volume;
        }

        Console.Write($"\r{volumes.Count} of {coins.Length} coins ");
    }

    int wrong = 0;
    foreach ((string month, string[] list) in lists)
    {
        DateOnly begins = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateOnly[] before = [.. Enumerable.Range(1, 60).Select(n => begins.AddDays(-n))];
        string[] ranked = [.. coins.Where(c => before.All(volumes[c].ContainsKey)).OrderByDescending(c => before.Take(30).Sum(d => volumes[c][d])).Take(30).Order(StringComparer.Ordinal)];
        if (!ranked.SequenceEqual(list))
        {
            wrong++;
            Console.WriteLine($"\r{month}: expected {string.Join(' ', ranked)}");
        }
    }

    Console.WriteLine($"\r{lists.Count - wrong} of {lists.Count} lists are the same when built again");
    return wrong == 0 ? 0 : 1;

    async Task<Dictionary<DateOnly, decimal>> Volume(string coin)
    {
        List<string[]> candles = await Candles(coin, months);
        HashSet<DateOnly> settled = [.. (await Funding(coin, [.. candles.Select(f => $"{Day(f):yyyy-MM}").Distinct()])).Select(Day)];
        return candles.Where(f => settled.Contains(Day(f))).ToDictionary(Day, f => Number(f[7]));
    }
}

static string[] Months(string first, string last) =>
    [.. Enumerable.Range(0, 1_200).Select(n => Shift(first, n)).TakeWhile(m => string.CompareOrdinal(m, last) <= 0)];

static string Shift(string month, int by) => $"{DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).AddMonths(by):yyyy-MM}";

static long Milliseconds(string[] row) => long.Parse(row[0], CultureInfo.InvariantCulture) / (row[0].Length > 13 ? 1_000 : 1); // microseconds in some files

static DateOnly Day(string[] row) => DateOnly.FromDateTime(UnixNanos.FromMilliseconds(Milliseconds(row)).ToDateTimeUtc());

static byte Decimals(string number) => (byte)(number.Contains('.') ? number.TrimEnd('0').Length - number.IndexOf('.') - 1 : 0);

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static decimal Step(byte decimals) => new(1, 0, 0, false, decimals);
