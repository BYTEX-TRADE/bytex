namespace SegregatedCarry;

/// <summary>A value observed at an instant (UTC nanoseconds).</summary>
public sealed class Point
{
    public long T { get; set; }
    public decimal V { get; set; }
}

public sealed class Mark
{
    public long T { get; set; }
    public decimal Spot { get; set; }
    public decimal Perp { get; set; }
}

/// <summary>An 8h upside excursion still being observed: highest perp high after its start.</summary>
public sealed class Excursion
{
    public long T { get; set; }
    public decimal Close { get; set; }
    public decimal High { get; set; }
}

public sealed class AssetState
{
    public long SpotTime { get; set; }
    public decimal SpotClose { get; set; }

    /// <summary>The last spot bar had volume.</summary>
    public bool SpotTraded { get; set; }

    public long PerpTime { get; set; }
    public decimal PerpClose { get; set; }

    /// <summary>The last perp bar had volume.</summary>
    public bool PerpTraded { get; set; }

    public List<Point> Funding { get; set; } = [];
    public List<Mark> Marks { get; set; } = [];

    /// <summary>1-day hedged returns, stamped at the end of the day they cover.</summary>
    public List<Point> Returns { get; set; } = [];

    public List<Excursion> Pending { get; set; } = [];

    /// <summary>Completed excursions, stamped at their start.</summary>
    public List<Point> Excursions { get; set; } = [];

    public long CooldownUntil { get; set; }
    public long UnmatchedSince { get; set; }
    public decimal UnmatchedMaxQuantity { get; set; }
    public decimal UnmatchedMaxHours { get; set; }
    public List<string> Working { get; set; } = [];
}

/// <summary>Everything mutable the strategy owns; positions and balances are read from the engine.</summary>
public sealed class CarryState
{
    public long FirstStamp { get; set; }
    public long Stamp { get; set; }
    public decimal Peak { get; set; }
    public List<AssetState> Assets { get; set; } = [];
    public List<CashLeg> Legs { get; set; } = [];
    public List<string> RiskRows { get; set; } = [];
    public List<string> EventRows { get; set; } = [];
}
