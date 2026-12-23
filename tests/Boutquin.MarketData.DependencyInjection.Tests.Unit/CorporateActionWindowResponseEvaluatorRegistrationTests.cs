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
using Boutquin.MarketData.Abstractions.Provenance;
using Boutquin.MarketData.Abstractions.Records;
using Boutquin.MarketData.Abstractions.ReferenceData;
using Boutquin.MarketData.Abstractions.Results;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Boutquin.MarketData.DependencyInjection.Tests.Unit;

/// <summary>
/// Covers the corporate-action fallback-acceptance rule the kernel registers: reachable through
/// <see cref="ServiceCollectionExtensions.AddMarketDataKernel"/>, overridable by a host, and
/// re-deciding only the empty-window case.
/// </summary>
public sealed class CorporateActionWindowResponseEvaluatorRegistrationTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), $"marketdata-caevaluator-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private ServiceProvider BuildKernel(Action<IServiceCollection>? before = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        before?.Invoke(services);
        services.AddMarketDataKernel(
            snapshotDirectory: Path.Combine(_tempDir, "snapshots"),
            rawDocumentDirectory: Path.Combine(_tempDir, "raw"),
            checkpointDirectory: Path.Combine(_tempDir, "checkpoints"),
            eventLogDirectory: Path.Combine(_tempDir, "events"));
        return services.BuildServiceProvider();
    }

    private static DataProvenance Provenance() => new(
        new ProviderCode("test"), "splits/AAPL", LicenseType.Free, RetrievalMode.Api,
        FreshnessClass.EndOfDay, DateTimeOffset.UtcNow, "https://test.invalid/aapl");

    private static DataEnvelope<IReadOnlyList<CorporateAction>> Envelope(
        IReadOnlyList<CorporateAction> payload, decimal coverageRatio) =>
        new(payload, new DataCoverage(payload.Count, payload.Count, 0, coverageRatio), [], [Provenance()]);

    private static IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>> Resolve(
        ServiceProvider provider) =>
        provider.GetRequiredService<IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>>>();

    private static readonly CorporateAction s_split = new(
        new DateOnly(2020, 8, 31), new Symbol("AAPL"), CorporateActionType.Split, 4m, null, null, "4-for-1 split");

    [Fact]
    public void AddMarketDataKernel_registers_a_corporate_action_fallback_evaluator()
    {
        using var provider = BuildKernel();

        provider.GetService<IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>>>()
            .Should().NotBeNull();
    }

    [Fact]
    public void A_host_registered_evaluator_wins()
    {
        var hostEvaluator = new RejectEverything();
        using var provider = BuildKernel(services =>
            services.AddSingleton<IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>>>(hostEvaluator));

        Resolve(provider).Should().BeSameAs(hostEvaluator);
    }

    [Fact]
    public void The_dividend_evaluator_registration_is_unchanged()
    {
        using var provider = BuildKernel();

        var dividendEvaluator = provider
            .GetRequiredService<IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<DividendPayment>>>>();
        dividendEvaluator.GetType().Name.Should().Be("DividendWindowResponseEvaluator");
        Resolve(provider).GetType().Name.Should().Be("CorporateActionWindowResponseEvaluator");
        provider.GetService<IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<Bar>>>>()
            .Should().BeNull("price bars keep the default empty-payload-is-a-rejection rule");
    }

    [Fact]
    public void An_empty_window_with_complete_coverage_is_usable()
    {
        using var provider = BuildKernel();

        Resolve(provider).IsUsable(Envelope([], coverageRatio: 1.0m), out var reason)
            .Should().BeTrue("the adapter fetched the window and found no split");
        reason.Should().BeNull();
    }

    [Fact]
    public void An_empty_window_with_partial_coverage_is_rejected()
    {
        using var provider = BuildKernel();

        Resolve(provider).IsUsable(Envelope([], coverageRatio: 0.5m), out var reason)
            .Should().BeFalse("an incompletely observed window must fall through to another adapter");
        reason.Should().NotBeNull();
    }

    [Fact]
    public void An_empty_window_with_missing_coverage_is_rejected()
    {
        using var provider = BuildKernel();

        Resolve(provider).IsUsable(Envelope([], coverageRatio: 0m), out var reason)
            .Should().BeFalse("an adapter that could not cover the window has not answered it");
        reason.Should().NotBeNull();
    }

    [Fact]
    public void A_null_envelope_is_rejected()
    {
        using var provider = BuildKernel();

        Resolve(provider).IsUsable(null!, out var reason).Should().BeFalse();
        reason.Should().NotBeNull();
    }

    [Fact]
    public void A_populated_window_is_evaluated_by_the_default_rule()
    {
        using var provider = BuildKernel();

        Resolve(provider).IsUsable(Envelope([s_split], coverageRatio: 1.0m), out _)
            .Should().BeTrue("a complete window carrying a split is usable");
        Resolve(provider).IsUsable(Envelope([s_split], coverageRatio: 0m), out var reason)
            .Should().BeFalse("Missing coverage is rejected exactly as the default evaluator does");
        reason.Should().NotBeNull();
    }

    private sealed class RejectEverything
        : IFallbackResponseEvaluator<DataEnvelope<IReadOnlyList<CorporateAction>>>
    {
        public bool IsUsable(DataEnvelope<IReadOnlyList<CorporateAction>> response, out string? reason)
        {
            reason = "host policy";
            return false;
        }
    }
}
