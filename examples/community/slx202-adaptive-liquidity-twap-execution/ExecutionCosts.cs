// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Microsoft.Extensions.Logging;

namespace Slx202.AdaptiveLiquidityTwap;

/// <summary>USDT costs relative to buying or selling the same quantity at the parent arrival close.</summary>
internal sealed class ExecutionCosts
{
    private decimal _schedule;
    private decimal _passive;
    private decimal _waiting;
    private decimal _slippage;
    private decimal _unattributed;
    private decimal _makerFees;
    private decimal _takerFees;
    private int _missingReferences;

    internal void Add(OrderFilled fill, decimal arrival, decimal release)
    {
        decimal signed = fill.IsBuy ? fill.LastQty.Value : -fill.LastQty.Value;
        _schedule += signed * (release - arrival);
        if (fill.LiquiditySide == LiquiditySide.Maker)
        {
            _makerFees += fill.Commission.Amount;
            _passive += signed * (fill.LastPx.Value - release);
            return;
        }

        _takerFees += fill.Commission.Amount;
        if (fill.FillReferencePrice is { } reference)
        {
            // A fallback crosses an hour later. Keep the intervening move
            // separate from the simulated concession on the actual market fill.
            _waiting += signed * (reference - release);
            _slippage += signed * (fill.LastPx.Value - reference);
        }
        else
        {
            _missingReferences++;
            _unattributed += signed * (fill.LastPx.Value - release);
        }
    }

    internal void Report(ILogger log)
    {
        log.LogInformation(
            "USDT costs: schedule {Schedule}, passive {Passive}, waiting {Waiting}, market slippage {Slippage}, " +
            "maker fees {Maker}, taker fees {Taker}, unreferenced {Other} on {Missing} aggressive fills",
            _schedule, _passive, _waiting, _slippage, _makerFees, _takerFees, _unattributed, _missingReferences);
    }
}
