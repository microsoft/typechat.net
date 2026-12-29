// Copyright (c) Microsoft. All rights reserved.

using Multimodal;

namespace Microsoft.TypeChat.UnitTests;

[CollectionDefinition(nameof(ConsoleTests), DisableParallelization = true)]
public class ConsoleTests { }

[Collection(nameof(ConsoleTests))]
public class TestConsoleApp
{
    private sealed class Recorder : ConsoleApp
    {
        public List<string> Requests { get; } = new();
        public List<string> Commands { get; } = new();

        public override Task ProcessInputAsync(string input, CancellationToken cancelToken)
        {
            Requests.Add(input);
            return Task.CompletedTask;
        }

        public override Task ProcessCommandAsync(string cmd, IList<string> args)
        {
            Commands.Add(cmd);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("  QuIt\t\nnot a request")]
    [InlineData("\tEXIT \nnot a request")]
    [InlineData("")]
    public async Task InteractiveInputPreservesRequestsAndStopsOnExitOrEof(string ending)
    {
        var app = new Recorder();
        var original = Console.In;
        using var input = new StringReader("\n \t \n  hello\t\n  @clear  \n" + ending);
        try
        {
            Console.SetIn(input);
            await app.RunAsync();
        }
        finally
        {
            Console.SetIn(original);
        }

        Assert.Equal(["  hello\t"], app.Requests);
        Assert.Equal(["clear"], app.Commands);
    }

    [Fact]
    public async Task FileInputDistinguishesCommentsAndCommandsFromRequests()
    {
        var app = new Recorder();
        var original = Console.Out;
        using var output = new StringWriter();
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "#\r\n# comment\n\t \n#latte\n  # indented\t\r\nquit\n@clear\nexit\nlast");
            Console.SetOut(output);
            await app.RunBatchAsync(path);
        }
        finally
        {
            Console.SetOut(original);
            File.Delete(path);
        }

        Assert.Equal(["#latte", "  # indented\t", "quit", "exit", "last"], app.Requests);
        Assert.Equal(["clear"], app.Commands);
        Assert.Contains(">  # indented\t" + Environment.NewLine, output.ToString());
        Assert.DoesNotContain("# comment", output.ToString());
    }

    [Theory]
    [InlineData("https://example.invalid/image.png")]
    [InlineData("microsoft-logo.png")]
    public async Task MultimodalExampleTrimsImageLocationsBeforeInterpretingThem(string location)
    {
        var model = new RecordingModel("""{"caption":"image","objects":[],"colors":[],"containsText":false}""");
        var app = new MultimodalApp(model);

        await app.ProcessInputAsync($" \t{location}\t ", default);

        var section = Assert.IsAssignableFrom<IMultimodalPromptSection>(Assert.Single(model.Calls).Last().Original);
        var image = Assert.Single(section.ContentParts, part => part.IsImage).Image;
        Assert.Equal(location == "microsoft-logo.png" ? PromptImage.FromFile(location).Url : location, image.Url);
    }
}
