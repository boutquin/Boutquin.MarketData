// Copyright (c) 2026 Pierre G. Boutquin. All rights reserved.
//
//  Licensed under the Apache License, Version 2.0 (the "License").
//  You may not use this file except in compliance with the License.
//  You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
//  Unless required by applicable law or agreed to in writing, software
//  distributed under the License is distributed on an "AS IS" BASIS,
//  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
//
//  See the License for the specific language governing permissions and
//  limitations under the License.
//

using Boutquin.MarketData.Abstractions.Contracts;
using Boutquin.MarketData.Abstractions.Keys;
using Boutquin.MarketData.Abstractions.ReferenceData;

namespace Boutquin.MarketData.Abstractions.Requests;

/// <summary>
/// Requests the stock-split history for one or more equity/ETF symbols over a date range,
/// yielding one <see cref="Records.CorporateAction"/> with
/// <see cref="Records.CorporateActionType.Split"/> per split effective inside the range.
/// </summary>
/// <param name="Symbols">The non-empty strongly-typed ticker symbols whose splits to fetch.</param>
/// <param name="Range">The inclusive effective-date range to cover.</param>
/// <remarks>
/// <para><b>Pipeline context:</b> a batch request over <see cref="Symbols"/>, dispatched through
/// <see cref="IDataPipeline.ExecuteAsync{TRequest,TRecord}"/> with
/// <see cref="Records.CorporateAction"/> as the record type. It reuses
/// <see cref="DividendHistoryRequest"/>'s batch partitioning and range-narrowing shape —
/// <see cref="PartitionKeys"/> is backed by <see cref="Symbols"/> and <see cref="WithRange"/>
/// preserves request identity. The kernel splits a multi-symbol batch into single-symbol
/// requests before adapter selection, so an adapter serves one symbol per call.</para>
/// <para><b>Event series, not a sampled series:</b> most symbols never split, and those that do
/// split a handful of times in their listed history, so most windows contain no record. An empty
/// response with complete coverage is the expected answer for such a window, not a failed fetch.
/// <see cref="Frequency"/> is fixed at <see cref="DataFrequency.Daily"/> because a split takes
/// effect on a calendar day; there is no sampling choice for a consumer to make.</para>
/// <para><b>Consumer boundary:</b> the kernel returns split events. Restating prices, per-share
/// cash dividends or share counts across a split with <see cref="Records.CorporateAction.Factor"/>
/// is portfolio analytics, not data-kernel work.</para>
/// <para><b>Dataset identity:</b> every request type returning <see cref="Records.CorporateAction"/>
/// must carry its own type prefix in <see cref="DatasetKey"/>. The pipeline's cache coordinates are
/// the record type and the dataset key, not the request type, so two request types returning the
/// same record over the same symbols would otherwise share cache entries. This request's prefix is
/// <c>splits/</c>; a later spin-off or rights-issue request needs a distinct one.</para>
/// <para><b>Consumer guide:</b>
/// <see href="https://github.com/boutquin/Boutquin.MarketData/blob/main/docs/splits.md">Split History</see> is the contract
/// page for this request — factor semantics, the empty-window rule and a worked example that
/// carries a cash dividend, a price and a holding across a 4-for-1 split.</para>
/// </remarks>
/// <seealso cref="DividendHistoryRequest"/>
/// <seealso cref="Records.CorporateAction"/>
public sealed record SplitHistoryRequest(
    IReadOnlyList<Symbol> Symbols,
    DateRange Range) : IDataRequest, IBatchDataRequest<Symbol>
{
    private const string DatasetKeyPrefix = "splits/";

    /// <summary>
    /// The ticker symbols being requested, stored as a defensive copy so mutation of the
    /// caller's collection cannot change <see cref="DatasetKey"/> stability or record equality.
    /// </summary>
    public IReadOnlyList<Symbol> Symbols
    {
        get;
        init => field = CopyAndValidate(value);
    } = CopyAndValidate(Symbols);

    /// <summary>
    /// Optional listing venue hint — when set, adapter-selection orchestrators can filter to
    /// sources that cover the specified exchange. When <see langword="null"/> the request is
    /// venue-neutral and any adapter may serve it. Also scopes <see cref="DatasetKey"/> so two
    /// requests for the same ticker on different exchanges produce distinct cache entries.
    /// </summary>
    /// <remarks>
    /// Exposed as an <c>init</c> property rather than a primary-constructor parameter so that a
    /// later parameter addition remains binary-compatible for consumers compiled against the
    /// current primary-constructor signature — the same convention the sibling requests follow.
    /// Set via object-initializer:
    /// <c>new SplitHistoryRequest(symbols, range) { Exchange = ExchangeCode.XNAS }</c>.
    /// </remarks>
    public ExchangeCode? Exchange { get; init; }

    /// <inheritdoc />
    /// <remarks>
    /// The literal prefix <c>splits/</c> followed by the same injective symbol-list encoding
    /// <see cref="DividendHistoryRequest.DatasetKey"/> uses: tickers ordered case-insensitively, a
    /// separator-free single symbol as its ticker text, and multi-symbol lists or ticker text
    /// containing the list separator as a count-prefixed UTF-16 encoding. A slash inside ticker
    /// text is escaped before an optional <c>/</c> plus <see cref="Exchange"/> venue suffix is
    /// appended. The prefix keeps this key distinct from any other request returning
    /// <see cref="Records.CorporateAction"/> for the same symbols.
    /// </remarks>
    public string DatasetKey
    {
        get
        {
            var symbolsKey = DatasetKeyPrefix + DividendDatasetIdentity.EncodeSymbolList(
                Symbols.Select(symbol => symbol.Ticker));
            return Exchange is null ? symbolsKey : $"{symbolsKey}/{Exchange.Value}";
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Returns the <see cref="Symbols"/> property itself rather than a projection. The batch
    /// splitter partitions a multi-symbol request by locating the writable property whose value
    /// is this very collection and overwriting it on a record clone; a freshly projected list
    /// would break that lookup and leave the request unpartitionable.
    /// </remarks>
    public IReadOnlyList<Symbol> PartitionKeys => Symbols;

    /// <summary>
    /// Fixed at <see cref="DataFrequency.Daily"/>: a split takes effect on a single calendar day,
    /// so daily is the only granularity at which it can be observed.
    /// </summary>
    /// <value>Always <see cref="DataFrequency.Daily"/>.</value>
    public DataFrequency Frequency => DataFrequency.Daily;

    /// <inheritdoc />
    /// <remarks>
    /// Preserves the symbol set and the optional <see cref="Exchange"/> venue hint; only
    /// <see cref="IDataRequest.Range"/> is narrowed.
    /// </remarks>
    public IDataRequest WithRange(DateRange range) =>
        new SplitHistoryRequest(Symbols, range) { Exchange = Exchange };

    private static IReadOnlyList<Symbol> CopyAndValidate(IReadOnlyList<Symbol> symbols)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentOutOfRangeException.ThrowIfZero(symbols.Count);

        var distinctTickers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (symbol.Ticker is null)
            {
                throw new ArgumentException(
                    "Split history symbols cannot contain a default or null-ticker symbol.",
                    nameof(symbols));
            }

            if (!distinctTickers.Add(symbol.Ticker))
            {
                throw new ArgumentException(
                    $"Split history symbols must be unique; ticker '{symbol.Ticker}' appears more than once.",
                    nameof(symbols));
            }
        }

        return [.. symbols];
    }
}
