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

using System.Text.RegularExpressions;

using FluentAssertions;
using Xunit;

namespace Boutquin.MarketData.Abstractions.Tests.Unit;

/// <summary>
/// Pins the split contract in the generated documentation file that ships inside the package:
/// the request's prefix rule and guide link, and the <c>CorporateAction</c> split semantics adapter
/// authors implement against.
/// </summary>
public sealed class SplitDocContractTests
{
    private const string SplitHistoryRequestDoc =
        "T:Boutquin.MarketData.Abstractions.Requests.SplitHistoryRequest";

    private const string SplitHistoryDatasetKeyDoc =
        "P:Boutquin.MarketData.Abstractions.Requests.SplitHistoryRequest.DatasetKey";

    private const string CorporateActionDoc =
        "T:Boutquin.MarketData.Abstractions.Records.CorporateAction";

    private const string CorporateActionTypeSplitDoc =
        "F:Boutquin.MarketData.Abstractions.Records.CorporateActionType.Split";

    private static readonly string s_generatedDocs = LoadGeneratedDocs();

    private static string LoadGeneratedDocs()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Boutquin.MarketData.Abstractions.xml");
        File.Exists(path).Should().BeTrue(because: $"the documentation file ships next to the assembly; looked in {path}");
        return File.ReadAllText(path);
    }

    private static string MemberDoc(string memberName)
    {
        var match = Regex.Match(
            s_generatedDocs,
            $"""<member name="{Regex.Escape(memberName)}">.*?</member>""",
            RegexOptions.Singleline);
        match.Success.Should().BeTrue(because: $"{memberName} must carry documentation in the shipped XML");
        return match.Value;
    }

    private static string ContractText(string doc)
    {
        var references = Regex.Replace(doc, "<see cref=\"[^\"]*[.:](?<name>[^\".:]+)\"\\s*/>", "${name}");
        return Regex.Replace(Regex.Replace(references, "<[^>]+>", " "), @"\s+", " ");
    }

    internal static bool HasAccurateRequestContract(string doc)
    {
        var text = ContractText(doc);
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var link = Regex.Match(doc, "href=\\\"(?<target>[^\\\"]*splits\\.md)\\\"", RegexOptions.CultureInvariant);

        return link.Success
            && link.Groups["target"].Value == "https://github.com/boutquin/Boutquin.MarketData/blob/main/docs/splits.md"
            && Regex.IsMatch(text, @"every request type returning CorporateAction must carry its own type prefix in DatasetKey", options)
            && Regex.IsMatch(text, @"This request's prefix is splits/", options)
            && Regex.IsMatch(text, @"is portfolio analytics, not data-kernel work", options)
            && !Regex.IsMatch(text,
                @"kernel(?: itself)?\s+(?:restates|adjusts|computes)\b"
                + @"|(?:may|can) share (?:a )?(?:the )?(?:same )?prefix",
                options);
    }

    internal static bool HasAccurateSplitRecordContract(string doc)
    {
        var text = ContractText(doc);
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        return Regex.IsMatch(text, @"new shares per old share", options)
            && Regex.IsMatch(text, @"greater than zero", options)
            && Regex.IsMatch(text, @"4\.0 for a 4-for-1 split, 0\.5 for a 1-for-2 reverse split", options)
            && Regex.IsMatch(text, @"between the last bar dated before (?:EffectiveDate|this date) and the first bar dated on or after it", options)
            && !Regex.IsMatch(text,
                @"Factor[^.]*\b(?:may|can) be (?:zero|negative)"
                + @"|old shares per new share",
                options);
    }

    [Fact]
    public void SplitHistoryRequestDoc_PinsPrefixRuleConsumerBoundaryAndPublicGuideLink()
    {
        HasAccurateRequestContract(MemberDoc(SplitHistoryRequestDoc)).Should().BeTrue();
    }

    [Theory]
    [InlineData("The MarketData kernel itself restates prices across splits.")]
    [InlineData("A spin-off request may share the same prefix.")]
    public void RequestDocContract_RejectsContradictions(string contradiction)
    {
        HasAccurateRequestContract(MemberDoc(SplitHistoryRequestDoc) + contradiction).Should().BeFalse();
    }

    [Fact]
    public void RequestDocContract_RejectsAMissingPrefixRule()
    {
        var doc = Regex.Replace(MemberDoc(SplitHistoryRequestDoc),
            "<para><b>Dataset identity:</b>.*?</para>", "", RegexOptions.Singleline);

        HasAccurateRequestContract(doc).Should().BeFalse();
    }

    [Fact]
    public void SplitHistoryDatasetKeyDoc_StatesThePrefixAndSharedEncoding()
    {
        var doc = MemberDoc(SplitHistoryDatasetKeyDoc);

        doc.Should().Contain("<c>splits/</c>");
        doc.Should().Contain("injective symbol-list encoding");
        doc.Should().Contain("DividendHistoryRequest.DatasetKey");
    }

    [Theory]
    [InlineData(CorporateActionDoc)]
    [InlineData(CorporateActionTypeSplitDoc)]
    public void SplitRecordDoc_StatesFactorAndEffectiveDateSemantics(string memberName)
    {
        HasAccurateSplitRecordContract(MemberDoc(memberName)).Should().BeTrue();
    }

    [Theory]
    [InlineData("Factor may be zero for a cancelled split.")]
    [InlineData("Factor is old shares per new share.")]
    public void SplitRecordDocContract_RejectsContradictions(string contradiction)
    {
        HasAccurateSplitRecordContract(MemberDoc(CorporateActionTypeSplitDoc) + contradiction).Should().BeFalse();
    }

    [Fact]
    public void CorporateActionDoc_WarnsThatTheNormalizerHidesAWrongSign()
    {
        var text = ContractText(MemberDoc(CorporateActionDoc));

        text.Should().Contain("CorporateActionNormalizer takes the absolute value of Factor");
        text.Should().Contain("conforming adapters reject a factor less than or equal to zero");
        text.Should().MatchRegex(@"Amount and Currency\b");
    }

    [Theory]
    [InlineData(SplitHistoryRequestDoc)]
    [InlineData(CorporateActionDoc)]
    [InlineData(CorporateActionTypeSplitDoc)]
    public void SplitDocs_CarryNoReferenceToInternalPlanningDocuments(string memberName)
    {
        var doc = MemberDoc(memberName);

        doc.Should().NotContain("specs/");
        doc.Should().NotContain("§");
        Regex.IsMatch(doc, @"\bfeature-[a-z0-9-]+\.md\b").Should().BeFalse();
    }
}
