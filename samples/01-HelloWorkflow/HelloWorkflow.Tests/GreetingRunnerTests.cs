using HelloWorkflow;
using Shouldly;
using Xunit;

namespace HelloWorkflow.Tests;

[Trait("Category", "Fast")]
public class GreetingRunnerTests
{
    [Fact]
    public async Task RunAsync_Greets_Waits_Then_Finishes_On_Continue()
    {
        var output = new StringWriter();

        var result = await GreetingRunner.RunAsync("Alice", output);

        output.ToString().ShouldContain("Hello, Alice!");
        output.ToString().ShouldContain("Welcome aboard, Alice.");
        result.FirstStatus.ShouldBe("Handled");
        result.StateString.ShouldContain("Greeted");
        result.FinalStatus.ShouldBe("Finished");
        result.FinalResult.ShouldBe("Alice was greeted");
    }

    [Fact]
    public async Task RunAsync_Does_Not_Repeat_Persisted_Greeting_On_Resume()
    {
        var output = new StringWriter();

        await GreetingRunner.RunAsync("Bob", output);

        output.ToString().Split("Hello, Bob!").Length.ShouldBe(2, "greeting printed exactly once");
    }
}
