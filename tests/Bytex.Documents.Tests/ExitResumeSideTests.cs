using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// A restored risk.exit may find its position under a new id, but never on the other side of the market: a position
// that is short is not the long it was protecting, however alone it is.
public sealed class ExitResumeSideTests
{
    [Fact]
    public void Restart_does_not_adopt_an_opposite_position_when_the_protected_one_closed_while_stopped()
    {
        using NodeHarness h = new();
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        Position protectedLong = h.Open(1m, 100m);
        INodeEvaluator exit = h.Create("risk.exit");
        h.Eval(exit, 0, new() { ["position"] = protectedLong.Id });
        Order stop = h.Orders[0];
        // A short that another part of the document holds, with its own protection.
        Position otherShort = h.Open(-2m, 101m);
        INodeEvaluator restored = h.Restart(exit, "risk.exit");
        h.Cancel(exit, stop);
        h.Change(protectedLong, -1m, 98m);

        var outputs = h.Eval(restored, 4);

        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(0, h.CloseRequests);
        Assert.Equal(false, outputs["managing"]);
        Assert.Equal(true, outputs["closed"]);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
        Assert.True(otherShort.IsOpen);
    }

    // The same under one id: in netting, a position that came back the other way round keeps its id.
    [Fact]
    public void Restart_does_not_protect_a_position_that_turned_round_with_the_old_levels()
    {
        using NodeHarness h = new();
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        Position position = h.Open(1m, 100m);
        INodeEvaluator exit = h.Create("risk.exit");
        h.Eval(exit, 0, new() { ["position"] = position.Id });
        INodeEvaluator restored = h.Restart(exit, "risk.exit");
        h.Cancel(exit, h.Orders[0]);
        h.Change(position, -3m, 98m);

        var outputs = h.Eval(restored, 4);

        Assert.True(position.IsShort);
        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(false, outputs["managing"]);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
    }
}
