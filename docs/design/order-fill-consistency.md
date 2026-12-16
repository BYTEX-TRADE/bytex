# Order fill consistency

Each execution must identify the same market and side as its order and
carry a positive quantity. Reject an inconsistent fill with ArgumentException
before choosing a transition or recording fees or trade IDs. This keeps the
order available for a corrected execution with the same trade ID.
