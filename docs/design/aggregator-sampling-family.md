# Matching the aggregator to its sampling rule

An aggregator publishes the supplied series identifier unchanged. A volume
aggregator with a value rule would label a size threshold as a currency amount.
Likewise, counting a run as an imbalance can change which trade closes the bar.

Validate the aggregation family in each concrete constructor and reject a
mismatch with `ArgumentException` before accepting data. A tick counter also
requires a positive step when the caller constructs its sampling rule directly.
Existing series built through the matching factory keep their behavior.
