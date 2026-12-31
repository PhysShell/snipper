using System.Text.RegularExpressions;
using Snipper.VisualStudio;
using Xunit;

namespace Snipper.VisualStudio.Tests;

public class LspSnippetConverterTests
{
    [Fact]
    public void IndentContinuationLines_IndentsEveryLineAfterTheFirst()
    {
        var text = LspSnippetConverter.IndentContinuationLines("public C()\n{\n\t$0\n}", "        ");

        Assert.Equal("public C()\n        {\n        \t$0\n        }", text);
    }

    [Fact]
    public void SingleTabstop_ConvertedToVsId()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("public ${1:ClassName}() { }");

        Assert.Contains("$ClassName$", xml);
        Assert.Contains("<ID>ClassName</ID>", xml);
        Assert.Contains("<Default>ClassName</Default>", xml);
    }

    [Fact]
    public void FinalCursor_ConvertedToEnd()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("foo $0 bar");

        Assert.Contains("$end$", xml);
        Assert.DoesNotContain("$0", xml);
    }

    [Fact]
    public void MultipleTabstops_AllDeclared()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("${1:Type} ${2:Name} { get; set; }");

        Assert.Contains("$Type$", xml);
        Assert.Contains("$Name$", xml);
        Assert.Contains("<ID>Type</ID>", xml);
        Assert.Contains("<ID>Name</ID>", xml);
    }

    [Fact]
    public void ScaffoldConstructorBody_FullRoundTrip()
    {
        var body = "public ${1:ClassName}()\n{\n    $0\n}";
        var xml = LspSnippetConverter.ToVsSnippetXml(body, "Scaffold constructor");

        Assert.Contains("$ClassName$", xml);
        Assert.Contains("$end$", xml);
        Assert.Contains("<ID>ClassName</ID>", xml);
        Assert.Contains("CDATA", xml);
        Assert.Contains("public $ClassName$()", xml);
    }

    [Fact]
    public void DuplicateTabstopNumber_SingleDeclaration()
    {
        // ${1:Name} appears twice — only one <Literal> should be emitted.
        var xml = LspSnippetConverter.ToVsSnippetXml("${1:Name}(${1:Name} param)");

        var count = Regex.Matches(xml, "<ID>Name</ID>").Count;
        Assert.Equal(1, count);
    }

    [Fact]
    public void NoTabstops_ValidXmlWithoutDeclarations()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("Console.WriteLine(\"hello\");");

        Assert.Contains("<CodeSnippets", xml);
        Assert.DoesNotContain("<Declarations>", xml);
    }

    [Theory]
    [InlineData("scaffoldConstructor", "scaffoldConstructor")]
    [InlineData("My Label", "MyLabel")]
    [InlineData("123abc", "123abc")]
    [InlineData("hello world!", "helloworld")]
    public void SanitizeId_StripNonAlphanumeric(string label, string expectedFragment)
    {
        // Indirectly test via placeholder with that label.
        var xml = LspSnippetConverter.ToVsSnippetXml($"${{{1}:{label}}}");

        Assert.Contains($"<ID>{expectedFragment}</ID>", xml);
    }

    private static string CodeOf(string xml) =>
        Regex.Match(xml, @"<!\[CDATA\[(.*)\]\]>", RegexOptions.Singleline).Groups[1].Value;

    private static string DelimiterOf(string xml)
    {
        var match = Regex.Match(xml, "<Code Language=\"CSharp\" Delimiter=\"(.)\"");
        return match.Success ? match.Groups[1].Value : "$";
    }

    [Fact]
    public void LiteralDollar_KeptWithAnotherDelimiter()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("Console.WriteLine($\"{${1:name}}\");$0");

        var delimiter = DelimiterOf(xml);
        Assert.NotEqual("$", delimiter);
        Assert.Equal($"Console.WriteLine($\"{{{delimiter}name{delimiter}}}\");{delimiter}end{delimiter}", CodeOf(xml));
    }

    [Fact]
    public void EscapedDollar_BecomesLiteralDollar()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("var price = \"\\$5\";");

        var delimiter = DelimiterOf(xml);
        Assert.NotEqual("$", delimiter);
        Assert.Equal("var price = \"$5\";", CodeOf(xml));
    }

    [Fact]
    public void BareTabstops_BecomeFields()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("Call($1, ${2});$0");

        Assert.Equal("Call($field1$, $field2$);$end$", CodeOf(xml));
        Assert.Contains("<ID>field1</ID>", xml);
        Assert.Contains("<ID>field2</ID>", xml);
    }

    [Fact]
    public void SameLabelOnDifferentNumbers_TwoFields()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("${1:x} = ${2:x};");

        Assert.Equal("$x$ = $x2$;", CodeOf(xml));
        Assert.Equal(2, Regex.Matches(xml, "<Literal>").Count);
    }

    [Fact]
    public void ReservedIds_NotUsedForFields()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("for (${1:end}; ${2:Selected}) {$0}");

        Assert.Equal("for ($end1$; $Selected2$) {$end$}", CodeOf(xml));
    }

    [Fact]
    public void SuffixedId_DoesNotCollideWithAnotherLabel()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("${1:x2} ${3:x} ${2:x}");

        Assert.Equal("$x2$ $x$ $x2_2$", CodeOf(xml));
        Assert.Equal(3, Regex.Matches(xml, "<Literal>").Count);
    }

    [Fact]
    public void LaterLabel_IsTheDefaultOfAnEarlierBareReference()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("$1 = ${1:value};");

        Assert.Equal("$value$ = $value$;", CodeOf(xml));
        Assert.Contains("<Default>value</Default>", xml);
    }

    [Fact]
    public void EscapedBackslashAndBrace_AreLiteral()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("@\"\\\\$1\" ${2:a\\}b}");

        Assert.Equal("@\"\\$field1$\" $ab$", CodeOf(xml));
        Assert.Contains("<Default>a}b</Default>", xml);
    }

    [Fact]
    public void OtherBackslashesInADefault_AreKept()
    {
        var body = "${1:C:\\Temp\\new} ${2:@\"\\d+\"}";

        Assert.Equal("C:\\Temp\\new @\"\\d+\"", LspSnippetConverter.ToPlainText(body));
        Assert.Contains("<Default>C:\\Temp\\new</Default>", LspSnippetConverter.ToVsSnippetXml(body));
    }

    [Fact]
    public void EveryUsualDelimiterInText_StillConverts()
    {
        var xml = LspSnippetConverter.ToVsSnippetXml("\\$ ~ ` § ¤ \u2063 ${1:name}");

        var delimiter = DelimiterOf(xml);
        Assert.DoesNotContain(delimiter, "$~`§¤\u2063");
        Assert.Equal($"$ ~ ` § ¤ \u2063 {delimiter}name{delimiter}", CodeOf(xml));
    }

    [Fact]
    public void PlainText_MatchesTheSnippetText()
    {
        var text = LspSnippetConverter.ToPlainText("var price = \"\\$5\"; Call($1, ${1:value}, ${2});$0");

        Assert.Equal("var price = \"$5\"; Call(value, value, );", text);
    }
}