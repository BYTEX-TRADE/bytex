namespace EntropyGate;

public static class PermutationEntropy
{
    public static double Calculate(
        IReadOnlyList<double> values,
        int embeddingDimension = 3,
        int delay = 1)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (embeddingDimension < 2 || embeddingDimension > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(embeddingDimension));
        }

        if (delay < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(delay));
        }

        int windowSize = (embeddingDimension - 1) * delay + 1;

        if (values.Count < windowSize)
        {
            throw new ArgumentException("Not enough observations.");
        }

        if (values.Any(value => !double.IsFinite(value)))
        {
            throw new ArgumentException("Values must be finite.");
        }

        var patterns = new Dictionary<string, int>();

        int patternCount = values.Count - windowSize + 1;

        for (int start = 0; start < patternCount; start++)
        {
            int[] order = Enumerable.Range(0, embeddingDimension)
                .OrderBy(i => values[start + i * delay])
                .ThenBy(i => i)
                .ToArray();

            string key = string.Join(",", order);

            patterns[key] = patterns.GetValueOrDefault(key) + 1;
        }

        double entropy = 0;

        foreach (int count in patterns.Values)
        {
            double probability = (double)count / patternCount;
            entropy -= probability * Math.Log(probability);
        }

        double maximumEntropy = Math.Log(Factorial(embeddingDimension));

        return entropy / maximumEntropy;
    }

    private static int Factorial(int number)
    {
        int result = 1;

        for (int i = 2; i <= number; i++)
        {
            result *= i;
        }

        return result;
    }
}
