# Amendments at the filled quantity

An amendment can reduce the requested size to the amount already executed.
A partially filled order then has no remaining quantity. Treat it as filled
so replay and the open-order index agree with the remaining amount.

A smaller positive size contradicts the fill record. Reject it with
ArgumentException before updating the pending status. Zero retains its
existing meaning of no quantity change.
