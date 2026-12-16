# Require a cached entry before updating indexes

The cache has separate add and update operations. Updating an unknown order
or position previously populated secondary indexes with no corresponding
record. Reject the update with InvalidOperationException before any writes.
This matches the existing behavior of ReplaceOrder for a missing order.
