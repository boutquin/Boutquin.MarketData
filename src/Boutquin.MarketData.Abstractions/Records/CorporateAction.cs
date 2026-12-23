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

using Boutquin.Domain.Enumerations;
using Boutquin.MarketData.Abstractions.ReferenceData;

namespace Boutquin.MarketData.Abstractions.Records;

/// <summary>
/// A corporate action event affecting a security's price history, share count, or ownership structure.
/// </summary>
/// <param name="EffectiveDate">
/// The date the action takes effect (ex-date for dividends, effective date for splits). For a
/// <see cref="CorporateActionType.Split"/> the action applies between the last bar dated before
/// this date and the first bar dated on or after it — normally the ex-date, the first trading day
/// on the post-split basis. A provider date that falls on a non-trading day still works under
/// this definition.
/// </param>
/// <param name="Symbol">The ticker symbol of the affected security.</param>
/// <param name="ActionType">The type of corporate action.</param>
/// <param name="Factor">
/// The multiplicative adjustment factor. For splits, this is new shares per old share and must be
/// greater than zero (4.0 for a 4-for-1 split, 0.5 for a 1-for-2 reverse split).
/// For spin-offs, the distribution ratio. <see langword="null"/> when not applicable
/// (e.g., cash dividends use <paramref name="Amount"/> instead).
/// </param>
/// <param name="Amount">
/// The per-share cash amount. Used for <see cref="CorporateActionType.CashDividend"/>.
/// <see langword="null"/> for non-cash actions, including every split.
/// </param>
/// <param name="Currency">
/// The ISO 4217 currency of cash amounts, or <see langword="null"/> for non-cash actions.
/// </param>
/// <param name="Description">Optional free-text description from the data source (e.g., "4-for-1 stock split").</param>
/// <remarks>
/// This record generalizes dividends, splits, spin-offs, and rights issues into a single
/// canonical shape. Adapters (Tiingo, TwelveData) parse provider-specific formats into this
/// record. Trading uses it for adjusted-price computation; OptionPricing for discrete
/// dividend modeling.
/// <para><b>Split contract:</b> a <see cref="CorporateActionType.Split"/> record carries a
/// <see cref="Factor"/> greater than zero and null <see cref="Amount"/> and
/// <see cref="Currency"/>. Prices and per-share cash amounts dated before
/// <see cref="EffectiveDate"/>, divided by <see cref="Factor"/>, and share counts held before it,
/// multiplied by <see cref="Factor"/>, are restated on the post-split basis. The opt-in
/// <c>CorporateActionNormalizer</c> takes the absolute value of <see cref="Factor"/>, which would
/// hide a wrong sign from a non-conforming adapter; conforming adapters reject a factor less than
/// or equal to zero instead of emitting it.</para>
/// </remarks>
public sealed record CorporateAction(
    DateOnly EffectiveDate,
    Symbol Symbol,
    CorporateActionType ActionType,
    decimal? Factor,
    decimal? Amount,
    Currency? Currency,
    string? Description);
