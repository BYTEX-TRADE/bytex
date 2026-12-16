# Default leverage assignment

An account needs a default leverage of at least 1. Both an account snapshot and
a call to `SetDefaultLeverage` already enforce that minimum. Direct property
assignment could bypass the check, so the same account could accept a value
that it would later reject on restore.

Keep the public setter and route it through `SetDefaultLeverage`. Assigning a
value below 1 now throws `ArgumentOutOfRangeException` before the stored value
changes. Callers that used zero to mean no borrowing should use 1. Existing
per-market overrides keep their precedence.
