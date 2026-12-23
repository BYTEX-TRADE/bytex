# Document orders that act on an existing position

## Problem

A strategy can own multiple positions on one market under hedging. The side,
quantity and reduce-only flag alone cannot tell the coordinator which position
to change. Combining the positions into a signed net can also hide two
offsetting open positions when a document asks to close the market.

## Decision

Pass the position ID already available at the node through a new overload of
`IStrategyServices.SubmitOrder`. The built-in document host forwards it through
the existing strategy API after the warm-up check. Keep the one-argument
method and delegate to it by default so existing third-party hosts still work.
Hosts that support hedging must override the overload to preserve identity.

Close each open position for this strategy and market separately. A grid
exit follows its entry. A generic reduce-only order without an explicit target
uses the first opposing open position returned by the cache. It does not
allocate a single order across multiple positions.

## Alternatives and consequences

Inferring the position centrally from the side would lose information the
node already has and change routing for unrelated strategies. Adding a
required method would break existing hosts. The overload leaves the JSON
schema unchanged. Closing several positions can produce several orders,
while the close node still tracks only the last submission for its status.
