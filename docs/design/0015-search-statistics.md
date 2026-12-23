# Custom statistics in search exports

A candidate can be ranked using a custom statistic, but reused candidates do
not get another row in the generation batch export. Joining per-generation
files to reconstruct the full search requires finding the original run.

Append one CSV-quoted `Custom` field to the search table using the batch
writer's representation. This keeps the existing column order and represents
missing observations consistently with batch output. One column per statistic
would make the schema depend on the run configuration. Readers that validate
the exact header or width need to accept the additional final column.
