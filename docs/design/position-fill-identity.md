# Consistent fills within one position

Reject a zero quantity and a fill that identifies a different account,
position or strategy with ArgumentException. Validate before recording
the trade ID or charging commission. The opening fill also goes through
Apply. Follow-up fills may still omit optional position and account IDs.
