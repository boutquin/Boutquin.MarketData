# Split History

`IDataPipeline.ExecuteAsync<SplitHistoryRequest, CorporateAction>` returns the
stock splits a symbol went through over a date range — one `CorporateAction`
with `ActionType = CorporateActionType.Split` per split effective inside the
range. This page documents the record's factor semantics, the empty-window rule,
and how a consumer carries listed cash dividends, prices and holdings across a
split.

## Ownership boundary — the kernel returns events, the consumer restates

The kernel returns split *events*. Restating a price series, a cash dividend or
a share count onto one basis is portfolio analytics, and it lives in the
consuming application next to the prices and dividends it is applied to.

**There is no split-adjustment helper in this kernel.** That is the same
boundary the [dividend history guide](dividends.md) draws for trailing yield: the
kernel describes what the market did, and the consumer decides what basis its
calculations use.

## Fetching split history

```csharp
var request = new SplitHistoryRequest(
    [new Symbol("EXMPL")],
    new DateRange(new DateOnly(2025, 6, 1), new DateOnly(2026, 6, 30)));

DataEnvelope<IReadOnlyList<CorporateAction>> envelope =
    await pipeline.ExecuteAsync<SplitHistoryRequest, CorporateAction>(request, ct);

foreach (var split in envelope.Payload)
{
    Console.WriteLine($"{split.EffectiveDate:yyyy-MM-dd}  {split.Symbol}  x{split.Factor}");
}
```

The request is a batch request over `Symbols`. The kernel splits a multi-symbol
request into single-symbol requests before adapter selection, so an adapter
serves one symbol per call and each record carries its own `Symbol`. Set
`Exchange` to scope the request to one listing venue.

The request's `DatasetKey` starts with `splits/` (`splits/EXMPL`, or
`splits/EXMPL/XNAS` with an exchange). Cache entries are keyed by record type and
dataset key, not by request type, so every request type that returns
`CorporateAction` carries its own prefix; a later spin-off request will not share
cache entries with this one.

## The record

For a split, `CorporateAction` carries:

- **`EffectiveDate`** — the split applies between the last bar dated *before*
  this date and the first bar dated *on or after* it. That is normally the
  ex-date, the first trading day on the post-split basis. A provider date that
  falls on a weekend or holiday still works under this definition.
- **`Factor`** — new shares per old share, always greater than zero: `4` for a
  4-for-1 split, `0.5` for a 1-for-2 reverse split.
- **`Amount` and `Currency`** — `null`.

To restate anything dated before `EffectiveDate` onto the post-split basis,
divide prices and per-share cash by `Factor` and multiply share counts by it.
Several splits compound: an amount dated before two splits is divided by the
product of both factors.

The opt-in `CorporateActionNormalizer` takes the absolute value of `Factor`.
That would hide a wrong sign from a non-conforming adapter, so conforming
adapters reject a factor less than or equal to zero rather than emit it.

## A window with no split is an empty success

Most symbols never split, and those that do split rarely, so most windows contain
no record. The kernel registers a `CorporateAction` response evaluator for that
case: an empty payload carrying `Complete` coverage is accepted as an **empty
success** — `envelope.Payload` is empty and no error-severity issue is raised.
An empty payload with `Partial` or `Missing` coverage is still rejected and falls
back to the next adapter; if none succeeds, the partition surfaces as
`PARTITION_FAILED`.

So treat an empty `Payload` with `Complete` coverage and no error-severity issue
as *"no split in this window"*: carry prices, dividends and holdings forward with
a factor of `1`. An empty payload with `Partial` or `Missing` coverage does not
establish that; inspect its coverage and issues first.

The evaluator is keyed by record type, so the same rule applies to any later
request that returns `CorporateAction`.

## Worked example — trailing yield and a holding across a 4-for-1 split

As-of date **2026-06-30**, symbol **EXMPL**, trailing window
**(2025-06-30, 2026-06-30]**. Split effective **2026-03-02**, factor **4**.

The split request returns one record:

```
CorporateAction(EffectiveDate: 2026-03-02, Symbol: EXMPL, ActionType: Split,
                Factor: 4, Amount: null, Currency: null, Description: "4-for-1 split")
```

The dividend request returns listed cash — each amount on the basis that was
current on its ex-date. Amounts dated before the split are divided by the factor
to put them on the post-split basis:

| Ex-date | Listed cash (USD) | Post-split basis (USD) | Window |
|---|---|---|---|
| 2025-06-16 | 1.20 | 0.30 | out — ex-date precedes the window's open bound |
| 2025-09-15 | 1.20 | 0.30 | in |
| 2025-12-15 | 1.20 | 0.30 | in |
| 2026-03-16 | 0.32 | 0.32 | in |
| 2026-06-15 | 0.32 | 0.32 | in |

**Trailing-12M cash** = 0.30 + 0.30 + 0.32 + 0.32 = **1.24**

**Price on 2026-06-30** = **31.00**

**Trailing-12M yield** = 1.24 / 31.00 = 0.040000 → **4.00 %**

Summing the listed amounts without restating them gives 1.20 + 1.20 + 0.32 +
0.32 = 3.04 and a yield of 9.81 % — more than double the true figure, because
two of the four payments are on the pre-split basis while the price is on the
post-split one.

**Holding carried across the split:** **100** shares on 2026-02-27, the last bar
before the split, closing at **120.00** become **400** shares on the post-split
basis, where that close restates to **30.00**. The position is worth
**12000.00** either way: 100 × 120.00 = 400 × 30.00.

The cash the holder actually received agrees with the restated series: 100 × 1.20
twice before the split plus 400 × 0.32 twice after it is 240.00 + 256.00 =
496.00, which is 400 × 1.24.

```csharp
var asOf = new DateOnly(2026, 6, 30);
var windowOpen = asOf.AddDays(-365);

// Product of the factors of every split effective after the given date, up to as-of.
decimal FactorAfter(DateOnly date) => splits
    .Where(s => s.ActionType == CorporateActionType.Split
        && s.EffectiveDate > date && s.EffectiveDate <= asOf)
    .Aggregate(1m, (product, s) => product * s.Factor!.Value);

var trailingCash = dividends
    .Where(p => p.ExDate > windowOpen && p.ExDate <= asOf)
    .Sum(p => p.Amount / FactorAfter(p.ExDate));

var yield = trailingCash / priceAsOf;               // priceAsOf is on the as-of basis
var sharesNow = sharesHeld * FactorAfter(heldOn);   // share count restated forward
```

`FactorAfter` uses a strict `>`: a payment whose ex-date equals the split's
`EffectiveDate` is already on the post-split basis.

## Provider differences

What a provider lists as a split, and how each adapter turns that into records,
differs by source — for example, the Twelve Data adapter excludes year-end unit
consolidations from its split history. Those differences are documented by the
adapter packages in
[Boutquin.MarketData.Adapter](https://github.com/boutquin/Boutquin.MarketData.Adapter),
not by the kernel.

## Related

- [Dividend History and Trailing Income Yield](dividends.md) — the listed cash
  amounts this page restates, and the same empty-window rule for dividends.
- [Default Normalizer Registration](normalization.md) — the opt-in normalizers,
  including `CorporateActionNormalizer`.
- [Architecture Overview](architecture.md) — where the evaluate step sits in the
  fetch path.
