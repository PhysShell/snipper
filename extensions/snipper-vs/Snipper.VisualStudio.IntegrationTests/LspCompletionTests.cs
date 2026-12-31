using Newtonsoft.Json.Linq;
using Snipper.VisualStudio;
using Xunit;

namespace Snipper.VisualStudio.IntegrationTests;

public class LspCompletionTests
{
    private const string Item =
        "{\"label\":\"constructor\",\"filterText\":\"ctor\",\"textEdit\":{\"range\":{\"start\":{\"line\":3,\"character\":8},\"end\":{\"line\":3,\"character\":12}},\"newText\":\"public ${1:C}()\"}}";

    [Fact]
    public void FromResult_ReadsArrayAndCompletionList()
    {
        var fromArray = LspCompletion.FromResult(JToken.Parse("[" + Item + "]"));
        var fromList = LspCompletion.FromResult(JToken.Parse("{\"isIncomplete\":false,\"items\":[" + Item + "]}"));

        foreach (var completions in new[] { fromArray, fromList })
        {
            var completion = Assert.Single(completions);
            Assert.Equal("constructor", completion.Label);
            Assert.Equal("ctor", completion.FilterText);
            Assert.Equal("public ${1:C}()", completion.NewText);
            Assert.Equal(3, completion.StartLine);
            Assert.Equal(8, completion.StartCharacter);
        }
    }

    [Fact]
    public void FromResult_SkipsItemsWithoutTextEditOrWithNegativePosition()
    {
        var result = JToken.Parse(
            "[{\"label\":\"plain\"}," +
            "{\"label\":\"negative\",\"textEdit\":{\"range\":{\"start\":{\"line\":-1,\"character\":0}},\"newText\":\"x\"}}," +
            Item + "]");

        var completion = Assert.Single(LspCompletion.FromResult(result));
        Assert.Equal("constructor", completion.Label);
    }

    [Fact]
    public void FromResult_NullGivesNoItems()
    {
        Assert.Empty(LspCompletion.FromResult(null));
    }
}
