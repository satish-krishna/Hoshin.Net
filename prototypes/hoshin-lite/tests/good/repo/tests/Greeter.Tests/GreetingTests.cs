namespace Greeter.Tests;

public class GreetingTests
{
    [Fact]
    [Trait("Scenario", "greet-by-name/R1.1")]
    public void GreetsAPlainName() => Assert.Equal("Hello, Ada", Greeting.For("Ada"));

    [Theory]
    [Trait("Scenario", "greet-by-name/R2.1")]
    [InlineData("")]
    [InlineData("  ")]
    public void FallsBackToTheDefault(string name) => Assert.Equal("Hello, world", Greeting.For(name));
}
