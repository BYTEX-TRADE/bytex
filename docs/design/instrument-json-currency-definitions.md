# Custom currencies in instrument JSON

A currency code alone cannot convey a custom precision or distinguish fiat
from crypto. A fresh process can round a notional limit to zero when reading
an instrument that used a finer currency.

Keep the existing codes and money strings. For a definition that differs from
the built-in catalog, store its precision, ISO number, name and type beside
the field using it. Quote, base, settlement, crypto future underlying and the
two notional limits each have their own optional definition. This preserves
two different precisions for the same code in a single instrument.

Use the definition while parsing the amount, before rounding. Construct these
currencies locally so a file cannot replace an entry in the process registry.
Files without definitions use the existing code lookup. Older readers that
ignore the extra fields still need their own currency registrations. Existing
files cannot recover definitions that were never recorded.
