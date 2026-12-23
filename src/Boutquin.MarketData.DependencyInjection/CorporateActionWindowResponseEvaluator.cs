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
using Boutquin.MarketData.Abstractions.Records;
using Boutquin.MarketData.Abstractions.Results;
using Boutquin.MarketData.Orchestration.Fallback;

namespace Boutquin.MarketData.DependencyInjection;

/// <summary>
/// Fallback-acceptance rule for corporate-action fetches: a window that contains no event is an
/// empty <b>success</b>, not a failed fetch.
/// </summary>
/// <remarks>
/// <para>
/// Corporate actions are event-sparse: most symbols never split, and those that do split a
/// handful of times in their listed history. The general-purpose
/// <see cref="CoverageResponseEvaluator{TRecord}"/> rejects an empty payload before it consults
/// coverage, which is right for a sampled series and wrong here: a symbol that did not split in
/// the window would exhaust the fallback chain and surface as a failed partition,
/// indistinguishable from a provider outage.
/// </para>
/// <para>
/// This evaluator changes exactly one verdict and defers everything else to the shipped default:
/// an empty payload is accepted only when the adapter also reported <b>complete</b> coverage. A
/// null envelope, a payload rejected on coverage status, and the minimum-coverage-ratio bar are
/// all evaluated by <see cref="CoverageResponseEvaluator{TRecord}"/>, so a real provider failure
/// still triggers fallback to the next adapter.
/// </para>
/// <para>
/// The pipeline resolves fallback evaluators per record type, so this rule applies to every
/// request returning <see cref="CorporateAction"/> — split history today, and any later
/// spin-off or rights-issue request. That is intended: each of those is an event series whose
/// empty window is a legitimate answer.
/// </para>
/// </remarks>
internal sealed class CorporateActionWindowResponseEvaluator
    : IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>>
{
    private readonly CoverageResponseEvaluator<CorporateAction> _default = new();

    /// <inheritdoc />
    public bool IsUsable(DataEnvelope<IReadOnlyList<CorporateAction>> response, out string? reason)
    {
        if (response is { Payload.Count: 0, Coverage: not null }
            && response.Coverage.Status == CompletenessStatus.Complete)
        {
            // The adapter reached the provider, parsed the window and found no event. That is
            // the answer, not the absence of one.
            reason = null;
            return true;
        }

        return _default.IsUsable(response, out reason);
    }
}
