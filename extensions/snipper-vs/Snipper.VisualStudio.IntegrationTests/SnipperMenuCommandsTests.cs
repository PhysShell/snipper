using System.IO;
using Snipper.VisualStudio;
using Xunit;

namespace Snipper.VisualStudio.IntegrationTests;

public class SnipperMenuCommandsTests
{
    [Fact]
    public void EnsureUserSnippetsFile_CreatesCSharpFileOnceAndKeepsEdits()
    {
        var folder = Path.Combine(Path.GetTempPath(), "snipper-user-" + Path.GetRandomFileName());
        try
        {
            var file = SnipperMenuCommands.EnsureUserSnippetsFile(folder);

            Assert.Equal(Path.Combine(folder, "csharp", "snippets.toml"), file);
            Assert.Contains("# [[rules]]", File.ReadAllText(file));

            File.WriteAllText(file, "[[rules]]\ntrigger = \"mine\"\nbody = \"x\"\n");
            SnipperMenuCommands.EnsureUserSnippetsFile(folder);

            Assert.Equal("[[rules]]\ntrigger = \"mine\"\nbody = \"x\"\n", File.ReadAllText(file));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
