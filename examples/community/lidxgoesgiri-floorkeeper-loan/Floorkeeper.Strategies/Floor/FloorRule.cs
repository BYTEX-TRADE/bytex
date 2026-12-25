namespace Floorkeeper.Strategies.Floor;

/// <summary>
/// How much of the floor to protect, from how close the price is to it. The floor is the value the holding must not fall to;
/// the cushion is the holding divided by the floor. This is constant proportion portfolio insurance with a multiplier of 1 / worst drop.
/// </summary>
public static class FloorRule
{
    /// <summary>
    /// The share of the floor that must not move with the price, so that a fall of <paramref name="worstDrop"/> still leaves
    /// <paramref name="safetyLine"/> times the floor.
    /// </summary>
    public static decimal HedgeShare(decimal cushion, decimal worstDrop, decimal safetyLine) =>
        Math.Clamp((safetyLine - (cushion * (1m - worstDrop))) / worstDrop, 0m, safetyLine);

    public static decimal RoundUp(decimal value, decimal step) => Math.Ceiling(value / step) * step;

    public static decimal RoundDown(decimal value, decimal step) => Math.Floor(value / step) * step;
}
