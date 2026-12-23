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

using System.Collections;
using System.Reflection;

using Boutquin.MarketData.Abstractions.Contracts;
using Boutquin.MarketData.Abstractions.ReferenceData;
using Boutquin.MarketData.Abstractions.Requests;
using FluentAssertions;
using Xunit;

namespace Boutquin.MarketData.Abstractions.Tests.Unit.Requests;

/// <summary>
/// Validation, identity and partitioning contract of <see cref="SplitHistoryRequest"/>.
/// </summary>
public sealed class SplitHistoryRequestTests
{
    private static readonly DateRange s_range = new(
        new DateOnly(2024, 1, 1),
        new DateOnly(2024, 12, 31));

    // ---------- AC-1: validation and defensive copy ----------

    [Fact]
    public void Constructor_RejectsANullSymbolCollection()
    {
        var construct = () => new SplitHistoryRequest(null!, s_range);

        construct.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_RejectsAnEmptySymbolCollection()
    {
        var construct = () => new SplitHistoryRequest([], s_range);

        construct.Should().Throw<ArgumentOutOfRangeException>(
            because: "an empty request cannot produce a valid dataset key");
    }

    [Fact]
    public void Constructor_RejectsADefaultSymbolBeforeDatasetKeyAccess()
    {
        var construct = () => new SplitHistoryRequest([default], s_range);

        construct.Should().Throw<ArgumentException>()
            .WithParameterName("symbols");
    }

    [Fact]
    public void Constructor_RejectsDuplicateSymbols()
    {
        var construct = () => new SplitHistoryRequest(
            [new Symbol("AAPL"), new Symbol("AAPL")],
            s_range);

        construct.Should().Throw<ArgumentException>(
                because: "duplicate partitions would multiply returned split records")
            .WithParameterName("symbols");
    }

    [Fact]
    public void WithSymbols_RejectsADefaultSymbol()
    {
        var request = new SplitHistoryRequest([new Symbol("AAPL")], s_range);

        var assign = () => _ = request with { Symbols = [default] };

        assign.Should().Throw<ArgumentException>()
            .WithParameterName("symbols");
    }

    [Fact]
    public void DatasetKeyAndEquality_AreStable_WhenCallerMutatesTheSymbolCollectionAfterConstruction()
    {
        var symbols = new List<Symbol> { new("AAPL") };
        var request = new SplitHistoryRequest(symbols, s_range);
        var twin = new SplitHistoryRequest([new Symbol("AAPL")], s_range);
        var keyBefore = request.DatasetKey;

        symbols.Add(new Symbol("MSFT"));

        request.DatasetKey.Should().Be(keyBefore).And.Be("splits/AAPL");
        request.Symbols.Should().ContainSingle().Which.Ticker.Should().Be("AAPL");
        request.Symbols.Should().NotBeSameAs(symbols);
        request.Symbols.Should().Equal(twin.Symbols);
    }

    [Fact]
    public void DatasetKey_IsStable_WhenCallerMutatesSymbolsAssignedThroughWithInitializer()
    {
        var replacement = new List<Symbol> { new("NVDA") };
        var request = new SplitHistoryRequest([new Symbol("AAPL")], s_range)
        {
            Symbols = replacement,
        };

        replacement.Add(new Symbol("TSLA"));

        request.DatasetKey.Should().Be("splits/NVDA");
    }

    // ---------- AC-2: dataset key ----------

    [Fact]
    public void DatasetKey_SingleSymbol_IsThePrefixedTicker()
    {
        new SplitHistoryRequest([new Symbol("AAPL")], s_range).DatasetKey.Should().Be("splits/AAPL");
    }

    [Fact]
    public void DatasetKey_WithExchange_AppendsTheVenue()
    {
        var request = new SplitHistoryRequest([new Symbol("AAPL")], s_range) { Exchange = ExchangeCode.XNAS };

        request.DatasetKey.Should().Be("splits/AAPL/XNAS");
    }

    [Theory]
    [InlineData(new[] { "msft", "AAPL" }, null)]
    [InlineData(new[] { "A_B" }, null)]
    [InlineData(new[] { "BRK/B" }, "XNYS")]
    [InlineData(new[] { "VYM", "schd", "DGRO", "SPY" }, "XTSE")]
    public void DatasetKey_UsesTheDividendEncodingAfterThePrefix_AndNeverEqualsTheDividendKey(
        string[] tickers, string? venue)
    {
        var symbols = tickers.Select(t => new Symbol(t)).ToArray();
        ExchangeCode? exchange = venue is null ? null : Enum.Parse<ExchangeCode>(venue);
        var splits = new SplitHistoryRequest(symbols, s_range) { Exchange = exchange };
        var dividends = new DividendHistoryRequest(symbols, s_range) { Exchange = exchange };

        splits.DatasetKey.Should().Be("splits/" + dividends.DatasetKey);
        splits.DatasetKey.Should().NotBe(dividends.DatasetKey,
            because: "the prefix separates the split identity from any other request over the same symbols");
    }

    [Fact]
    public void DatasetKey_MultiSymbol_IsOrderIndependent()
    {
        var multi = new SplitHistoryRequest([new Symbol("msft"), new Symbol("AAPL")], s_range);
        var reordered = new SplitHistoryRequest([new Symbol("AAPL"), new Symbol("msft")], s_range);

        multi.DatasetKey.Should().Be("splits/_D2_004100410050004C_006D007300660074");
        reordered.DatasetKey.Should().Be(multi.DatasetKey);
    }

    // ---------- AC-3: range narrowing, frequency, partition keys ----------

    [Fact]
    public void WithRange_NarrowsOnlyTheRange_PreservingSymbolsAndExchange()
    {
        var gap = new DateRange(new DateOnly(2024, 3, 1), new DateOnly(2024, 3, 31));
        var request = new SplitHistoryRequest([new Symbol("AAPL"), new Symbol("NVDA")], s_range)
        {
            Exchange = ExchangeCode.XNAS,
        };

        var narrowed = request.WithRange(gap).Should().BeOfType<SplitHistoryRequest>().Subject;

        narrowed.Range.Should().Be(gap);
        narrowed.Symbols.Should().Equal(request.Symbols);
        narrowed.Exchange.Should().Be(ExchangeCode.XNAS);
        narrowed.DatasetKey.Should().Be(request.DatasetKey);
    }

    [Fact]
    public void Frequency_IsDaily()
    {
        new SplitHistoryRequest([new Symbol("AAPL")], s_range).Frequency.Should().Be(DataFrequency.Daily);
    }

    [Fact]
    public void PartitionKeys_IsTheSymbolsInstance()
    {
        var request = new SplitHistoryRequest([new Symbol("AAPL"), new Symbol("NVDA")], s_range);

        request.PartitionKeys.Should().BeSameAs(request.Symbols,
            because: "the batch splitter locates the writable property whose value is this very collection");
    }

    [Fact]
    public void PartitionKeys_SatisfiesTheReflectiveBatchSplitterContract()
    {
        // Mirrors the orchestration package's reflective splitter, which this project cannot reference.
        var request = new SplitHistoryRequest([new Symbol("MSFT"), new Symbol("AAPL")], s_range)
        {
            Exchange = ExchangeCode.XNAS,
        };
        var requestType = request.GetType();

        var batchInterface = Array.Find(
            requestType.GetInterfaces(),
            i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IBatchDataRequest<>));
        batchInterface.Should().NotBeNull();

        var partitionKeysValue = batchInterface!
            .GetProperty(nameof(IBatchDataRequest<object>.PartitionKeys))!
            .GetValue(request);
        var keys = ((IEnumerable)partitionKeysValue!).Cast<object>().ToList();
        keys.Should().HaveCount(2);

        var partitionListProperty = Array.Find(
            requestType.GetProperties(),
            p => p.CanWrite && ReferenceEquals(p.GetValue(request), partitionKeysValue));
        partitionListProperty.Should().NotBeNull();
        partitionListProperty!.Name.Should().Be(nameof(SplitHistoryRequest.Symbols));

        var cloneMethod = requestType.GetMethod("<Clone>$");
        cloneMethod.Should().NotBeNull();
        var part = (SplitHistoryRequest)cloneMethod!.Invoke(request, null)!;
        partitionListProperty.SetValue(part, new[] { (Symbol)keys[0] });

        part.Symbols.Should().ContainSingle().Which.Ticker.Should().Be("MSFT");
        part.Range.Should().Be(s_range);
        part.DatasetKey.Should().Be("splits/MSFT/XNAS");
    }

    [Fact]
    public void Type_IsASealedRecordImplementingTheBatchContract()
    {
        var type = typeof(SplitHistoryRequest);

        type.IsSealed.Should().BeTrue();
        type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance).Should().NotBeNull();
        typeof(IDataRequest).IsAssignableFrom(type).Should().BeTrue();
        typeof(IBatchDataRequest<Symbol>).IsAssignableFrom(type).Should().BeTrue();
        type.GetProperty(nameof(SplitHistoryRequest.Exchange))!.PropertyType.Should().Be(typeof(ExchangeCode?));
    }
}
