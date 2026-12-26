using EntropyGate;
using System.Globalization;

int passed = 0;
int failed = 0;

void Check(string name, bool condition)
{
    if (condition)
    {
        Console.WriteLine($"PASS: {name}");
        passed++;
    }
    else
    {
        Console.WriteLine($"FAIL: {name}");
        failed++;
    }
}

void Throws<TException>(string name, Action action)
    where TException : Exception
{
    try
    {
        action();
        Check(name, false);
    }
    catch (TException)
    {
        Check(name, true);
    }
}

double[] increasing = Enumerable.Range(1, 30)
    .Select(x => (double)x)
    .ToArray();

double[] decreasing = increasing.Reverse().ToArray();

double[] alternatingSequence = Enumerable.Range(0, 30)
    .Select(x => x % 2 == 0 ? 1.0 : 3.0)
    .ToArray();

double[] varied =
{
    4, 1, 8, 3, 9, 2, 7, 5,
    1, 9, 3, 8, 2, 6, 4, 10
};

double[] constant = Enumerable.Repeat(5.0, 30).ToArray();

Check(
    "Increasing sequence has zero entropy",
    PermutationEntropy.Calculate(increasing) == 0
);

Check(
    "Decreasing sequence has zero entropy",
    PermutationEntropy.Calculate(decreasing) == 0
);

Check(
    "Alternating sequence has lower entropy than varied sequence",
    PermutationEntropy.Calculate(alternatingSequence) <
    PermutationEntropy.Calculate(varied)
);

Check(
    "Entropy is normalized between zero and one",
    PermutationEntropy.Calculate(varied) >= 0 &&
    PermutationEntropy.Calculate(varied) <= 1
);

Check(
    "Constant sequence has zero entropy with current tie convention",
    PermutationEntropy.Calculate(constant) == 0
);

Check(
    "A two-symbol alternating sequence reaches normalized maximum entropy",
    Math.Abs(PermutationEntropy.Calculate(
        Enumerable.Range(0, 31)
            .Select(x => x % 2 == 0 ? 1.0 : 3.0)
            .ToArray(),
        2) - 1) < 1e-12
);

Check(
    "Equal values use stable chronological ordering",
    PermutationEntropy.Calculate(new double[] { 2, 2, 2, 2 }, 2) == 0
);

Check(
    "Maximum supported embedding dimension is accepted",
    PermutationEntropy.Calculate(increasing, 7) == 0
);

Check(
    "Delayed monotonic patterns have zero entropy",
    PermutationEntropy.Calculate(increasing, 3, 2) == 0
);

Throws<ArgumentException>(
    "Insufficient observations are rejected",
    () => PermutationEntropy.Calculate(new double[] { 1, 2 })
);

Throws<ArgumentException>(
    "Insufficient observations for a delayed pattern are rejected",
    () => PermutationEntropy.Calculate(new double[] { 1, 2, 3, 4 }, 3, 2)
);

Throws<ArgumentOutOfRangeException>(
    "Embedding dimension below minimum is rejected",
    () => PermutationEntropy.Calculate(increasing, 1)
);

Throws<ArgumentOutOfRangeException>(
    "Embedding dimension above maximum is rejected",
    () => PermutationEntropy.Calculate(increasing, 8)
);

Throws<ArgumentOutOfRangeException>(
    "Zero delay is rejected",
    () => PermutationEntropy.Calculate(increasing, 3, 0)
);

Throws<ArgumentOutOfRangeException>(
    "Negative delay is rejected",
    () => PermutationEntropy.Calculate(increasing, 3, -1)
);

Throws<ArgumentException>(
    "NaN is rejected",
    () => PermutationEntropy.Calculate(new double[] { 1, 2, double.NaN, 4 })
);

Throws<ArgumentException>(
    "Infinity is rejected",
    () => PermutationEntropy.Calculate(new double[] { 1, 2, double.PositiveInfinity, 4 })
);

Throws<ArgumentNullException>(
    "Null input is rejected",
    () => PermutationEntropy.Calculate(null!)
);

static double[] Returns(IReadOnlyList<double> closes)
{
    var returns = new double[closes.Count - 1];
    for (int i = 1; i < closes.Count; i++)
    {
        returns[i - 1] = Math.Log(closes[i] / closes[i - 1]);
    }

    return returns;
}

static (int baselineEntries, int filteredEntries, int persistentEntries) EvaluateVariantEntries(IReadOnlyList<double> closes)
{
    double[] returns = Returns(closes);
    int baselineEntries = 0;
    int filteredEntries = 0;
    int persistentEntries = 0;
    int structuredStreak = 0;
    double? previousEntropy = null;

    for (int i = 72; i < closes.Count; i++)
    {
        double momentum = closes[i] / closes[i - 24] - 1;
        double entropy = PermutationEntropy.Calculate(returns.Skip(i - 48).Take(48).ToArray(), 3, 1);
        bool structured = entropy <= 0.65;
        structuredStreak = structured ? structuredStreak + 1 : 0;

        if (momentum > 0)
        {
            baselineEntries++;
        }

        if (momentum > 0 && structured)
        {
            filteredEntries++;
        }

        if (momentum > 0 && structured && structuredStreak >= 3)
        {
            persistentEntries++;
        }

        previousEntropy = entropy;
    }

    return (baselineEntries, filteredEntries, persistentEntries);
}

double[] trendUp = Enumerable.Range(0, 600).Select(i => 100.0 + i).ToArray();
double[] trendDown = Enumerable.Range(0, 600).Select(i => 100.0 + 600.0 - i).ToArray();
double[] alternatingPrices = Enumerable.Range(0, 600).Select(i => i % 2 == 0 ? 100.0 : 102.0).ToArray();
var random = new Random(7);
double[] randomPrices = Enumerable.Range(0, 600).Aggregate(
    new List<double> { 100.0 },
    (prices, _) =>
    {
        prices.Add(prices[^1] * (1.0 + (random.NextDouble() - 0.48) * 0.002));
        return prices;
    }).ToArray();

double[] structured = Enumerable.Range(0, 250).Select(i => 100.0 * Math.Pow(1.002, i)).ToArray();
var regimeRandom = new Random(11);
double[] regime = structured.Concat(Enumerable.Range(0, 350).Aggregate(
    new List<double> { structured[^1] },
    (prices, _) =>
    {
        prices.Add(prices[^1] * (1.0 + (regimeRandom.NextDouble() - 0.5) * 0.004));
        return prices;
    }).Skip(1)).ToArray();

var up = EvaluateVariantEntries(trendUp);
var down = EvaluateVariantEntries(trendDown);
var alternate = EvaluateVariantEntries(alternatingPrices);
var randomRun = EvaluateVariantEntries(randomPrices);
var regimeRun = EvaluateVariantEntries(regime);

Check("Synthetic up trend is structured and eligible for momentum variants",
    PermutationEntropy.Calculate(Returns(trendUp).Skip(Returns(trendUp).Length - 48).Take(48).ToArray()) < 0.65 &&
    up.baselineEntries > 0 &&
    up.filteredEntries > 0 &&
    up.persistentEntries > 0);

Check("Synthetic down trend produces no positive-momentum entries",
    down.baselineEntries == 0 && down.filteredEntries == 0 && down.persistentEntries == 0);

Check("Synthetic random movement is rejected by entropy filter",
    randomRun.filteredEntries == 0 && randomRun.persistentEntries == 0);

Check("Synthetic alternating movement remains a designated non-random-movement audit case",
    alternate.baselineEntries == 0 && alternate.filteredEntries == 0 && alternate.persistentEntries == 0);

Check("Synthetic regime-change dataset exercises both structured and random segments",
    regimeRun.baselineEntries > 0);

const decimal equity = 100_000m;
const decimal atr = 100m;
const decimal stopMultiple = 2m;
const decimal riskFraction = 0.005m;
decimal riskSizedQuantity = equity * riskFraction / (atr * stopMultiple);
Check(
    "0.5 percent ATR risk sizing targets the configured risk",
    riskSizedQuantity == 2.5m);

const decimal close = 50_000m;
const decimal takerFee = 0.001m;
const decimal free = 10_000m;
decimal feeInclusiveAffordableQuantity = free / (close * (1m + takerFee));
Check(
    "Fee-inclusive affordability does not exceed available quote balance",
    feeInclusiveAffordableQuantity * close * (1m + takerFee) <= free);

decimal averageEntry = 50_000m;
decimal atrStop = averageEntry - atr * stopMultiple;
Check(
    "ATR stop is calculated below the entry",
    atrStop == 49_800m);

Console.WriteLine();
Console.WriteLine($"Results: {passed} passed, {failed} failed.");

if (failed > 0)
{
    Environment.ExitCode = 1;
}
