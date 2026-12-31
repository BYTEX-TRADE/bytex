namespace DepthWedge;

/// <summary>Counters exposed for tests and written to the final summary line.</summary>
public sealed class DepthWedgeCounters
{
    public int EntriesSubmitted { get; set; }
    public int EntriesFilled { get; set; }
    public int Fills { get; set; }
    public int ToxicCancels { get; set; }
    public int OffLadderCancels { get; set; }
    public int TtlCancels { get; set; }
    public int ReversedCancels { get; set; }
    public int Repegs { get; set; }
    public int Rejected { get; set; }
    public int ExitStop { get; set; }
    public int ExitTake { get; set; }
    public int ExitHold { get; set; }
    public int ExitOpposite { get; set; }
    public int ExitClock { get; set; }
    public int ExitGap { get; set; }
    public int ExitRetries { get; set; }
}

/// <summary>Every piece of execution state, so that a restart continues where it stopped. Times are UTC nanoseconds.</summary>
public sealed class ExecutionState
{
    public long PrevBook { get; set; }

    // Pending entry.
    public string? EntryId { get; set; }
    public int EntryDirection { get; set; }
    public string? CancelReason { get; set; }
    public long PendingStart { get; set; }
    public decimal? AheadAtJoin { get; set; }
    public decimal DepthAtJoin { get; set; }

    /// <summary>When the replacement of an off-ladder entry is to be sent; 0 = none.</summary>
    public long RepegDue { get; set; }

    // Position, tracked from our own fills.
    public decimal Position { get; set; }
    public decimal OpenedQuantity { get; set; }
    public decimal OpenedCost { get; set; }
    public long OpenedAt { get; set; }

    // Exit.
    public string? ExitId { get; set; }
    public bool Exiting { get; set; }
    public long ExitDecision { get; set; }

    public long CooldownUntil { get; set; }
    public long Day { get; set; }
    public int EntriesToday { get; set; }

    public DepthWedgeCounters Counters { get; set; } = new();
}
