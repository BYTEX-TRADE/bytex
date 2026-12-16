using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Slx202.Gate;

public sealed record AdaptiveMakerScheduleConfig : OrderScheduleConfig
{
    public static readonly OrderScheduleId ScheduleId = new("ADAPTIVE-MAKER");

    public AdaptiveMakerScheduleConfig() => OrderScheduleId = ScheduleId;

    public int HorizonBars { get; init; } = 4;

    public decimal AtrFraction { get; init; } = 0.06m;
}
