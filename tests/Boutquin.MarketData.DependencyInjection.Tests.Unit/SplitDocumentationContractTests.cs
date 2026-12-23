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

using System.Globalization;
using System.Text.RegularExpressions;

using FluentAssertions;

using Xunit;

namespace Boutquin.MarketData.DependencyInjection.Tests.Unit;

/// <summary>
/// Parses the worked example in <c>docs/splits.md</c> and recomputes every stated figure from the
/// document's own inputs: the split factor, the listed-cash table, the as-of price and the holding.
/// </summary>
/// <remarks>
/// Pure functions over text, so each check also runs against a deliberately falsified copy of the
/// page; an assertion that has never been seen to fail is not evidence.
/// </remarks>
internal static class SplitDocumentationContract
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    private static readonly Regex s_asOf = new(@"As-of date \*\*(?<asof>\d{4}-\d{2}-\d{2})\*\*", Options);

    private static readonly Regex s_window = new(
        @"\*\*\((?<open>\d{4}-\d{2}-\d{2}),\s*(?<close>\d{4}-\d{2}-\d{2})\]\*\*", Options);

    private static readonly Regex s_split = new(
        @"Split effective \*\*(?<date>\d{4}-\d{2}-\d{2})\*\*, factor \*\*(?<factor>[0-9.]+)\*\*", Options);

    private static readonly Regex s_row = new(
        @"^\|\s*(?<date>\d{4}-\d{2}-\d{2})\s*\|\s*(?<listed>[0-9]+\.[0-9]+)\s*\|\s*(?<restated>[0-9]+\.[0-9]+)\s*\|\s*(?<window>in|out)\b",
        RegexOptions.Multiline | Options);

    private static readonly Regex s_cash = new(
        @"\*\*Trailing-12M cash\*\*\s*=\s*(?<addends>[0-9.\s+]+?)=\s*\*\*(?<total>[0-9]+\.[0-9]+)\*\*", Options);

    private static readonly Regex s_price = new(
        @"\*\*Price on (?<date>\d{4}-\d{2}-\d{2})\*\*\s*=\s*\*\*(?<price>[0-9]+\.[0-9]+)\*\*", Options);

    private static readonly Regex s_yield = new(
        @"\*\*Trailing-12M yield\*\*\s*=\s*(?<numerator>[0-9]+\.[0-9]+)\s*/\s*(?<denominator>[0-9]+\.[0-9]+)"
            + @"\s*=\s*(?<decimalYield>[0-9]+\.[0-9]+)\s*→\s*\*\*(?<percent>[0-9]+\.[0-9]+)\s*%",
        Options);

    private static readonly Regex s_unadjusted = new(
        @"Summing the listed amounts without restating them gives (?<addends>[0-9.\s+]+?)=\s*(?<total>[0-9]+\.[0-9]+) and a yield of (?<percent>[0-9]+\.[0-9]+) %",
        Options);

    private static readonly Regex s_holding = new(
        @"\*\*(?<shares>[0-9]+)\*\* shares on (?<date>\d{4}-\d{2}-\d{2}).*?closing at \*\*(?<close>[0-9]+\.[0-9]+)\*\* become\s+\*\*(?<sharesAfter>[0-9]+)\*\* shares"
            + @".*?restates to \*\*(?<closeAfter>[0-9]+\.[0-9]+)\*\*.*?worth\s+\*\*(?<value>[0-9]+\.[0-9]+)\*\*",
        RegexOptions.Singleline | Options);

    private static readonly Regex s_received = new(
        @"is (?<pre>[0-9]+\.[0-9]+) \+ (?<post>[0-9]+\.[0-9]+) =\s+(?<total>[0-9]+\.[0-9]+), which is (?<shares>[0-9]+) × (?<cash>[0-9]+\.[0-9]+)",
        Options);

    internal sealed record Row(DateOnly ExDate, decimal Listed, decimal Restated, bool InWindow);

    internal sealed record WorkedExample(
        DateOnly AsOf,
        DateOnly WindowOpen,
        DateOnly WindowClose,
        DateOnly SplitDate,
        decimal Factor,
        IReadOnlyList<Row> Rows,
        IReadOnlyList<decimal> CashAddends,
        decimal CashTotal,
        DateOnly PriceDate,
        decimal Price,
        decimal YieldNumerator,
        decimal YieldDenominator,
        decimal DecimalYield,
        decimal PercentYield,
        IReadOnlyList<decimal> UnadjustedAddends,
        decimal UnadjustedTotal,
        decimal UnadjustedPercent,
        int Shares,
        DateOnly HoldingDate,
        decimal Close,
        int SharesAfter,
        decimal CloseAfter,
        decimal Value,
        decimal ReceivedPre,
        decimal ReceivedPost,
        decimal ReceivedTotal,
        int ReceivedShares,
        decimal ReceivedCash);

    private static DateOnly D(Group g) => DateOnly.ParseExact(g.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static decimal M(Group g) => decimal.Parse(g.Value, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static int I(Group g) => int.Parse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static decimal[] Addends(Group g) =>
        g.Value.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => decimal.Parse(a, NumberStyles.Number, CultureInfo.InvariantCulture))
            .ToArray();

    internal static WorkedExample? ParseWorkedExample(string document)
    {
        var text = Regex.Replace(document, @"[ \t]*\r?\n[ \t]*", "\n");
        var flat = Regex.Replace(document, @"\s+", " ");
        var asOf = s_asOf.Match(text);
        var window = s_window.Match(text);
        var split = s_split.Match(text);
        var cash = s_cash.Match(flat);
        var price = s_price.Match(flat);
        var yield = s_yield.Match(flat);
        var unadjusted = s_unadjusted.Match(flat);
        var holding = s_holding.Match(flat);
        var received = s_received.Match(flat);
        var rows = s_row.Matches(text)
            .Select(m => new Row(D(m.Groups["date"]), M(m.Groups["listed"]), M(m.Groups["restated"]),
                m.Groups["window"].Value == "in"))
            .ToArray();

        if (!asOf.Success || !window.Success || !split.Success || !cash.Success || !price.Success
            || !yield.Success || !unadjusted.Success || !holding.Success || !received.Success || rows.Length == 0)
        {
            return null;
        }

        return new WorkedExample(
            D(asOf.Groups["asof"]), D(window.Groups["open"]), D(window.Groups["close"]),
            D(split.Groups["date"]), M(split.Groups["factor"]),
            rows,
            Addends(cash.Groups["addends"]), M(cash.Groups["total"]),
            D(price.Groups["date"]), M(price.Groups["price"]),
            M(yield.Groups["numerator"]), M(yield.Groups["denominator"]),
            M(yield.Groups["decimalYield"]), M(yield.Groups["percent"]),
            Addends(unadjusted.Groups["addends"]), M(unadjusted.Groups["total"]), M(unadjusted.Groups["percent"]),
            I(holding.Groups["shares"]), D(holding.Groups["date"]), M(holding.Groups["close"]),
            I(holding.Groups["sharesAfter"]), M(holding.Groups["closeAfter"]), M(holding.Groups["value"]),
            M(received.Groups["pre"]), M(received.Groups["post"]), M(received.Groups["total"]),
            I(received.Groups["shares"]), M(received.Groups["cash"]));
    }

    internal static IReadOnlyList<string> FindWorkedExampleDefects(WorkedExample e)
    {
        var defects = new List<string>();

        if (e.Factor <= 0m)
        {
            defects.Add($"split factor {e.Factor} must be greater than zero");
            return defects;
        }

        if (e.WindowClose != e.AsOf)
        {
            defects.Add($"window closes {e.WindowClose}, not on the as-of date {e.AsOf}");
        }

        if (e.WindowOpen != e.AsOf.AddDays(-365))
        {
            defects.Add($"window opens {e.WindowOpen}, not 365 days before {e.AsOf}");
        }

        if (e.SplitDate <= e.WindowOpen || e.SplitDate > e.AsOf)
        {
            defects.Add("the split must fall inside the trailing window for the example to exercise it");
        }

        foreach (var row in e.Rows)
        {
            // Strictly before the effective date: a payment on the effective date is already post-split.
            var expected = row.ExDate < e.SplitDate ? row.Listed / e.Factor : row.Listed;
            if (Math.Round(expected, 2, MidpointRounding.AwayFromZero) != row.Restated)
            {
                defects.Add($"{row.ExDate}: listed {row.Listed} restates to {expected}, table states {row.Restated}");
            }

            var inWindow = row.ExDate > e.WindowOpen && row.ExDate <= e.WindowClose;
            if (inWindow != row.InWindow)
            {
                defects.Add($"{row.ExDate}: window membership is {(inWindow ? "in" : "out")}, table states otherwise");
            }
        }

        var inRows = e.Rows.Where(r => r.InWindow).ToArray();
        if (!inRows.Any(r => r.ExDate < e.SplitDate) || !inRows.Any(r => r.ExDate >= e.SplitDate))
        {
            defects.Add("the window must hold payments on both sides of the split");
        }

        if (!e.CashAddends.SequenceEqual(inRows.Select(r => r.Restated)))
        {
            defects.Add("trailing cash addends are not the in-window restated amounts");
        }

        if (e.CashAddends.Sum() != e.CashTotal)
        {
            defects.Add($"trailing cash addends sum to {e.CashAddends.Sum()}, stated {e.CashTotal}");
        }

        if (e.PriceDate != e.AsOf)
        {
            defects.Add($"price is dated {e.PriceDate}, not the as-of date");
        }

        if (e.YieldNumerator != e.CashTotal || e.YieldDenominator != e.Price)
        {
            defects.Add("yield operands are not the stated trailing cash and price");
        }

        var yield = e.CashTotal / e.Price;
        if (Math.Round(yield, 6, MidpointRounding.AwayFromZero) != e.DecimalYield)
        {
            defects.Add($"yield is {yield}, stated {e.DecimalYield}");
        }

        if (Math.Round(yield * 100m, 2, MidpointRounding.AwayFromZero) != e.PercentYield)
        {
            defects.Add($"percent yield is {yield * 100m}, stated {e.PercentYield}");
        }

        if (!e.UnadjustedAddends.SequenceEqual(inRows.Select(r => r.Listed))
            || e.UnadjustedAddends.Sum() != e.UnadjustedTotal
            || Math.Round(e.UnadjustedTotal / e.Price * 100m, 2, MidpointRounding.AwayFromZero) != e.UnadjustedPercent)
        {
            defects.Add("the unadjusted counter-example does not recompute from the listed amounts");
        }

        if (e.HoldingDate >= e.SplitDate)
        {
            defects.Add("the holding must be dated before the split");
        }

        if (e.Shares * e.Factor != e.SharesAfter)
        {
            defects.Add($"{e.Shares} shares × {e.Factor} = {e.Shares * e.Factor}, stated {e.SharesAfter}");
        }

        if (Math.Round(e.Close / e.Factor, 2, MidpointRounding.AwayFromZero) != e.CloseAfter)
        {
            defects.Add($"close {e.Close} ÷ {e.Factor} = {e.Close / e.Factor}, stated {e.CloseAfter}");
        }

        if (e.Shares * e.Close != e.Value || e.SharesAfter * e.CloseAfter != e.Value)
        {
            defects.Add($"position value is not {e.Value} on both bases");
        }

        var pre = inRows.Where(r => r.ExDate < e.SplitDate).Sum(r => r.Listed) * e.Shares;
        var post = inRows.Where(r => r.ExDate >= e.SplitDate).Sum(r => r.Listed) * e.SharesAfter;
        if (pre != e.ReceivedPre || post != e.ReceivedPost || pre + post != e.ReceivedTotal
            || e.ReceivedShares != e.SharesAfter || e.ReceivedCash != e.CashTotal
            || e.ReceivedShares * e.ReceivedCash != e.ReceivedTotal)
        {
            defects.Add($"cash received is {pre} + {post} = {pre + post} and must equal {e.SharesAfter} × {e.CashTotal}");
        }

        return defects;
    }
}

public sealed class SplitDocumentationContractTests
{
    private const string SplitsDoc = "docs/splits.md";
    private const string DividendsDoc = "docs/dividends.md";
    private const string Readme = "README.md";
    private const string Changelog = "CHANGELOG.md";

    private static string RepoRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("CODE_ARENA_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot)
            && File.Exists(Path.Combine(configuredRoot, "Boutquin.MarketData.slnx")))
        {
            return configuredRoot;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "Boutquin.MarketData.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull(because: "the repository root carries Boutquin.MarketData.slnx");
        return directory!.FullName;
    }

    private static string ReadRepoFile(string relativePath)
    {
        var path = Path.Combine(RepoRoot(), relativePath);
        File.Exists(path).Should().BeTrue(because: $"{relativePath} is a shipped file; looked in {path}");
        return File.ReadAllText(path);
    }

    [Fact]
    public void SplitsDoc_WorkedExample_RecomputesFromItsOwnInputs()
    {
        var example = SplitDocumentationContract.ParseWorkedExample(ReadRepoFile(SplitsDoc));

        example.Should().NotBeNull(
            because: "the worked example must be laid out so a reader — and this test — can recompute it");
        SplitDocumentationContract.FindWorkedExampleDefects(example!).Should().BeEmpty();
    }

    [Theory]
    [InlineData("| 2025-09-15 | 1.20 | 0.30 |", "| 2025-09-15 | 1.20 | 1.20 |")]
    [InlineData("= 0.30 + 0.30 + 0.32 + 0.32 = **1.24**", "= 1.20 + 1.20 + 0.32 + 0.32 = **3.04**")]
    [InlineData("1.24 / 31.00 = 0.040000 → **4.00 %**", "1.24 / 31.00 = 0.040000 → **4.10 %**")]
    [InlineData("become **400** shares", "become **25** shares")]
    [InlineData("restates to **30.00**", "restates to **480.00**")]
    [InlineData("factor **4**", "factor **0.25**")]
    [InlineData("| 2026-03-16 | 0.32 | 0.32 | in |", "| 2026-03-16 | 0.32 | 0.08 | in |")]
    public void Contract_RejectsAFalsifiedWorkedExample(string truth, string falsehood)
    {
        var shipped = ReadRepoFile(SplitsDoc);
        shipped.Should().Contain(truth, because: "the falsification must replace text the shipped page contains");

        var example = SplitDocumentationContract.ParseWorkedExample(shipped.Replace(truth, falsehood, StringComparison.Ordinal));

        (example is null || SplitDocumentationContract.FindWorkedExampleDefects(example).Count > 0)
            .Should().BeTrue(because: $"replacing '{truth}' with '{falsehood}' makes the example wrong");
    }

    [Fact]
    public void SplitsDoc_StatesTheEmptyWindowRuleWithCompleteCoverageOnly()
    {
        var text = Regex.Replace(ReadRepoFile(SplitsDoc), @"\s+", " ");

        text.Should().Contain("an empty payload carrying `Complete` coverage is accepted as an **empty success**");
        text.Should().Contain("An empty payload with `Partial` or `Missing` coverage is still rejected");
        text.Should().Contain("`PARTITION_FAILED`");
    }

    [Fact]
    public void SplitsDoc_StatesFactorSemanticsAndOwnershipBoundary()
    {
        var text = Regex.Replace(ReadRepoFile(SplitsDoc), @"\s+", " ");

        text.Should().Contain("new shares per old share, always greater than zero");
        text.Should().Contain("divide prices and per-share cash by `Factor` and multiply share counts by it");
        text.Should().Contain("There is no split-adjustment helper in this kernel.");
        text.Should().Contain("`splits/EXMPL/XNAS`");
    }

    [Fact]
    public void DividendsDoc_LinksTheSplitGuide()
    {
        ReadRepoFile(DividendsDoc).Should().Contain("](splits.md)");
    }

    [Fact]
    public void Readme_ListsTheSplitGuideAndMapsTheRequestToItsRecord()
    {
        var readme = ReadRepoFile(Readme);

        readme.Should().MatchRegex(@"\[Split History\]\(https://github\.com/boutquin/Boutquin\.MarketData/blob/[^/)]+/docs/splits\.md\)");
        readme.Should().MatchRegex(@"(?m)^\| `SplitHistoryRequest` \| `CorporateAction` \|");
    }

    [Fact]
    public void Changelog_AnnouncesTheAdditiveRelease()
    {
        var changelog = ReadRepoFile(Changelog);
        var release = Regex.Match(changelog, @"## \[3\.1\.0\](?<body>.*?)\n## \[", RegexOptions.Singleline);

        release.Success.Should().BeTrue();
        release.Groups["body"].Value.Should().Contain("Additive release")
            .And.Contain("**`SplitHistoryRequest`**")
            .And.Contain("**`docs/splits.md`**");
    }
}
