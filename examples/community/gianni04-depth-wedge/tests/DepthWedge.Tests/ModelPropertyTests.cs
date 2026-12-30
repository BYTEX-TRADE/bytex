using Xunit;

namespace DepthWedge.Tests;

public sealed class ModelPropertyTests
{
    private static DepthWedgeConfig Small(int depth = 25, decimal gate = 0m) =>
        W.Config(c => c with { DepthLevels = depth, WindowMinutes = 5, HorizonMinutes = 15, GateBps = gate });

    private static List<int> Feed(DepthWedgeModel model, IEnumerable<Ladder> books) =>
        [.. books.Select(b => model.OnBook(b.ToBook()))];

    public static TheoryData<int, int, int> Seeds()
    {
        var data = new TheoryData<int, int, int>();
        foreach (int seed in new[] { 11, 12, 13, 14, 15, 16 })
        {
            data.Add(seed, 25, 0);
            data.Add(seed, 1, 5);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Signals_match_the_reference_on_random_walks(int seed, int depth, int gate)
    {
        var model = new DepthWedgeModel(Small(depth, gate));
        var reference = new Reference(depth, 10, 30, gate);
        List<Ladder> books = Ladder.Random(seed, 400);
        List<int> expected = [.. books.Select(reference.OnBook)];
        Assert.Equal(expected, Feed(model, books));
        Assert.Contains(expected, s => s != 0);
    }

    [Theory]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(25)]
    public void Mirrored_books_give_the_opposite_signal(int seed)
    {
        List<Ladder> books = Ladder.Random(seed, 300);
        List<int> straight = Feed(new DepthWedgeModel(Small()), books);
        List<int> mirrored = Feed(new DepthWedgeModel(Small()), books.Select(b => b.Mirror()));
        Assert.Equal(straight.Select(s => -s), mirrored);
        Assert.Contains(straight, s => s != 0);
    }

    [Theory]
    [InlineData(31, 50)]
    [InlineData(32, 100)]
    [InlineData(33, 200)]
    [InlineData(34, 299)]
    public void Later_books_never_change_earlier_signals(int seed, int cut)
    {
        List<Ladder> books = Ladder.Random(seed, 300);
        List<Ladder> other = [.. books.Take(cut), .. Ladder.Random(seed + 100, 300 - cut, start: books[cut].Time)];
        Assert.Equal(Feed(new DepthWedgeModel(Small()), books).Take(cut), Feed(new DepthWedgeModel(Small()), other).Take(cut));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(30)]
    [InlineData(31)]
    [InlineData(59)]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(150)]
    [InlineData(299)]
    public void A_fresh_model_loaded_from_a_save_continues_identically(int split)
    {
        List<Ladder> books = Ladder.Random(41, 300);
        List<int> whole = Feed(new DepthWedgeModel(Small()), books);
        var first = new DepthWedgeModel(Small());
        Feed(first, books.Take(split));
        var second = new DepthWedgeModel(Small());
        second.Load(first.Save());
        Assert.Equal(first.Save(), second.Save());
        Assert.Equal(whole.Skip(split), Feed(second, books.Skip(split)));

        // The very first book after the load must use the saved previous ladder for its flow.
        var third = new DepthWedgeModel(Small());
        third.Load(first.Save());
        first.OnBook(books[split].ToBook());
        third.OnBook(books[split].ToBook());
        Assert.Equal(first.Save(), third.Save());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(120)]
    [InlineData(239)]
    [InlineData(240)]
    public void Restart_inside_the_locked_warm_up_still_signals_at_book_240(int split)
    {
        List<Ladder> books = [.. Enumerable.Range(0, 260).Select(k => Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m + 0.3m * k, 3m, 1m))];
        var first = new DepthWedgeModel(W.Config());
        List<int> signals = Feed(first, books.Take(split));
        var second = new DepthWedgeModel(W.Config());
        second.Load(first.Save());
        signals.AddRange(Feed(second, books.Skip(split)));
        Assert.Equal(239, signals.FindIndex(s => s != 0));
    }
}
