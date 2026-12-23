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
using Boutquin.MarketData.Abstractions.Diagnostics;
using Boutquin.MarketData.Abstractions.Provenance;
using Boutquin.MarketData.Abstractions.Records;
using Boutquin.MarketData.Abstractions.ReferenceData;
using Boutquin.MarketData.Abstractions.Requests;
using Boutquin.MarketData.Abstractions.Results;
using Boutquin.MarketData.DependencyInjection;
using Boutquin.MarketData.Testing.Fakes;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Boutquin.MarketData.Tests.Integration.Pipeline;

/// <summary>
/// Proves split history is reachable through the kernel's production dispatch surface —
/// <see cref="IDataPipeline.ExecuteAsync{TRequest, TRecord}"/> composed by
/// <see cref="ServiceCollectionExtensions.AddMarketDataKernel"/> — with a single-symbol adapter.
/// </summary>
public sealed class SplitHistoryPipelineTests : IDisposable
{
    private static readonly DateRange s_range = new(new DateOnly(2020, 1, 1), new DateOnly(2024, 12, 31));

    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), $"marketdata-splits-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private ServiceProvider BuildHost(
        string slot,
        IDataSourceAdapter<SplitHistoryRequest, CorporateAction> adapter,
        bool useTimeSeriesStore = false)
    {
        var root = Path.Combine(_tempDir, slot);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMarketDataKernel(
            snapshotDirectory: Path.Combine(root, "snapshots"),
            rawDocumentDirectory: Path.Combine(root, "raw"),
            checkpointDirectory: Path.Combine(root, "checkpoints"),
            eventLogDirectory: Path.Combine(root, "events"),
            timeSeriesDirectory: Path.Combine(root, "timeseries"),
            configurePipeline: options => options.UseTimeSeriesStore = useTimeSeriesStore);
        services.AddSingleton(adapter);
        return services.BuildServiceProvider();
    }

    private static DataProvenance Provenance(SplitHistoryRequest request) => new(
        new ProviderCode("fake-splits"), request.DatasetKey, LicenseType.Free, RetrievalMode.Api,
        FreshnessClass.EndOfDay, DateTimeOffset.UtcNow, $"https://fake.vendor.test/{request.DatasetKey}");

    /// <summary>
    /// A single-symbol adapter: it refuses a batch outright, so a green result proves the kernel
    /// partitioned the request before dispatch.
    /// </summary>
    private static FakeDataSourceAdapter<SplitHistoryRequest, CorporateAction> SingleSymbolAdapter(
        Func<Symbol, IReadOnlyList<CorporateAction>> splitsFor,
        decimal coverageRatio = 1.0m) =>
        new(
            new ProviderCode("fake-splits"),
            request =>
            {
                if (request.Symbols.Count != 1)
                {
                    throw new InvalidOperationException("this adapter serves one symbol per request");
                }

                var splits = splitsFor(request.Symbols[0]);
                return new DataEnvelope<IReadOnlyList<CorporateAction>>(
                    splits,
                    new DataCoverage(splits.Count, splits.Count, 0, coverageRatio),
                    [],
                    [Provenance(request)]);
            });

    private static IReadOnlyList<CorporateAction> HistoricalSplits(Symbol symbol) => symbol.Ticker switch
    {
        "AAPL" => [new(new DateOnly(2020, 8, 31), symbol, CorporateActionType.Split, 4m, null, null, "4-for-1 split")],
        "NVDA" =>
        [
            new(new DateOnly(2021, 7, 20), symbol, CorporateActionType.Split, 4m, null, null, "4-for-1 split"),
            new(new DateOnly(2024, 6, 10), symbol, CorporateActionType.Split, 10m, null, null, "10-for-1 split"),
        ],
        _ => [],
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_two_symbol_batch_returns_both_symbols_splits_with_provenance(bool useTimeSeriesStore)
    {
        var adapter = SingleSymbolAdapter(HistoricalSplits);
        using var sp = BuildHost($"batch-{useTimeSeriesStore}", adapter, useTimeSeriesStore);
        var pipeline = sp.GetRequiredService<IDataPipeline>();
        var request = new SplitHistoryRequest([new Symbol("AAPL"), new Symbol("NVDA")], s_range)
        {
            Exchange = ExchangeCode.XNAS,
        };

        var result = await pipeline
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        adapter.Invocations.Select(invocation => invocation.Symbols.Single().Ticker)
            .Should().BeEquivalentTo(["AAPL", "NVDA"], "the kernel partitions the batch per symbol");
        adapter.Invocations.Should().OnlyContain(invocation =>
            invocation.Exchange == ExchangeCode.XNAS && invocation.Range == s_range);
        result.Payload.Should().HaveCount(3);
        result.Payload.Where(action => action.Symbol.Ticker == "AAPL").Select(action => action.Factor)
            .Should().Equal(4m);
        result.Payload.Where(action => action.Symbol.Ticker == "NVDA").Select(action => action.Factor)
            .Should().Equal(4m, 10m);
        result.Payload.Should().OnlyContain(action =>
            action.ActionType == CorporateActionType.Split && action.Amount == null && action.Currency == null);
        result.Provenance.Select(provenance => provenance.Dataset)
            .Should().BeEquivalentTo(["splits/AAPL/XNAS", "splits/NVDA/XNAS"]);
        result.Issues.Should().NotContain(issue => issue.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task An_empty_window_is_an_empty_success_without_PARTITION_FAILED()
    {
        var adapter = SingleSymbolAdapter(_ => []);
        using var sp = BuildHost("empty", adapter);
        var pipeline = sp.GetRequiredService<IDataPipeline>();
        var request = new SplitHistoryRequest([new Symbol("SCHD"), new Symbol("VYM")], s_range);

        var result = await pipeline
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        adapter.Invocations.Should().HaveCount(2, "each partition is a real fetch");
        result.Payload.Should().BeEmpty("neither symbol split in the window");
        result.Coverage.Status.Should().Be(CompletenessStatus.Complete);
        result.Issues.Should().NotContain(issue => issue.Code == IssueCode.PartitionFailed);
        result.Issues.Should().NotContain(issue => issue.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task A_complete_empty_window_survives_restart_in_the_snapshot_tier()
    {
        var request = new SplitHistoryRequest([new Symbol("SCHD")], s_range);
        using (var liveHost = BuildHost("durable-empty", SingleSymbolAdapter(_ => [])))
        {
            var live = await liveHost.GetRequiredService<IDataPipeline>()
                .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
                .ConfigureAwait(true);
            live.Coverage.Status.Should().Be(CompletenessStatus.Complete);
        }

        var replayAdapter = SingleSymbolAdapter(symbol =>
            [new(new DateOnly(2022, 1, 3), symbol, CorporateActionType.Split, 2m, null, null, null)]);
        using var replayHost = BuildHost("durable-empty", replayAdapter);
        var replay = await replayHost.GetRequiredService<IDataPipeline>()
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        replayAdapter.Invocations.Should().BeEmpty(
            "a complete empty split window is authoritative and must be served from the durable snapshot");
        replay.Payload.Should().BeEmpty();
        replay.Coverage.Status.Should().Be(CompletenessStatus.Complete);
    }

    [Fact]
    public async Task A_missing_coverage_empty_window_is_not_cached()
    {
        var request = new SplitHistoryRequest([new Symbol("SCHD")], s_range);
        using (var failingHost = BuildHost("durable-missing", SingleSymbolAdapter(_ => [], coverageRatio: 0m)))
        {
            await failingHost.GetRequiredService<IDataPipeline>()
                .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
                .ConfigureAwait(true);
        }

        var retryAdapter = SingleSymbolAdapter(_ => []);
        using var retryHost = BuildHost("durable-missing", retryAdapter);
        await retryHost.GetRequiredService<IDataPipeline>()
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        retryAdapter.Invocations.Should().HaveCount(1, "a failed empty answer must stay retryable");
    }

    [Fact]
    public async Task A_missing_coverage_response_yields_PARTITION_FAILED()
    {
        var adapter = SingleSymbolAdapter(_ => [], coverageRatio: 0m);
        using var sp = BuildHost("missing", adapter);
        var pipeline = sp.GetRequiredService<IDataPipeline>();
        var request = new SplitHistoryRequest([new Symbol("AAPL")], s_range);

        var result = await pipeline
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        adapter.Invocations.Should().ContainSingle();
        result.Payload.Should().BeEmpty();
        result.Issues.Should().Contain(issue => issue.Code == IssueCode.PartitionFailed,
            "an adapter that could not cover the window has not answered it");
    }

    [Fact]
    public async Task A_partial_coverage_empty_response_yields_PARTITION_FAILED()
    {
        var adapter = SingleSymbolAdapter(_ => [], coverageRatio: 0.5m);
        using var sp = BuildHost("partial", adapter);
        var pipeline = sp.GetRequiredService<IDataPipeline>();
        var request = new SplitHistoryRequest([new Symbol("AAPL")], s_range);

        var result = await pipeline
            .ExecuteAsync<SplitHistoryRequest, CorporateAction>(request)
            .ConfigureAwait(true);

        result.Payload.Should().BeEmpty();
        result.Issues.Should().Contain(issue => issue.Code == IssueCode.PartitionFailed);
    }
}
