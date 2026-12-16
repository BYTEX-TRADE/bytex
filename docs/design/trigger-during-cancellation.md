# A trigger can arrive before cancellation completes

A cancel request can cross a stop trigger in flight. Rejecting the trigger
prevents replay of the venue's event history and hides the resting limit order.

Accept a trigger during pending cancellation, as during a pending update.
A later cancellation can still close the order. A rejected cancellation
leaves the trigger in effect. This uses the existing Triggered state and
preserves the event order.
