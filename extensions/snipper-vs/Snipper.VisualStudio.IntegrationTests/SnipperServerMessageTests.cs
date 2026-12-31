using System.IO.Pipelines;
using System.Threading.Tasks;
using Snipper.VisualStudio;
using StreamJsonRpc;
using Xunit;

namespace Snipper.VisualStudio.IntegrationTests;

public class SnipperServerMessageTests
{
    [Theory]
    [InlineData("window/logMessage")]
    [InlineData("window/showMessage")]
    public async Task ServerMessage_ReachesTheLog(string method)
    {
        var toExtension = new Pipe();
        var toServer = new Pipe();
        var received = new TaskCompletionSource<string>();
        using var extension = new JsonRpc(new HeaderDelimitedMessageHandler(
            toServer.Writer.AsStream(), toExtension.Reader.AsStream(), new JsonMessageFormatter()));
        SnipperServer.AddServerMessageHandlers(extension, message =>
        {
            received.TrySetResult(message);
            return Task.CompletedTask;
        });
        extension.StartListening();
        using var server = new JsonRpc(new HeaderDelimitedMessageHandler(
            toExtension.Writer.AsStream(), toServer.Reader.AsStream(), new JsonMessageFormatter()));
        server.StartListening();

        await server.NotifyWithParameterObjectAsync(method, new { type = 2, message = "skipped user rule pack mine.toml" });

        var first = await Task.WhenAny(received.Task, Task.Delay(5000));
        Assert.Same(received.Task, first);
        Assert.Equal("skipped user rule pack mine.toml", await received.Task);
    }
}
