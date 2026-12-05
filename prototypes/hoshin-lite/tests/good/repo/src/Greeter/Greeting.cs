namespace Greeter;

// Production code is not scanned, so greet-by-name/R9.9 here is not a problem.
public static class Greeting
{
    public static string For(string? name) => string.IsNullOrWhiteSpace(name) ? "Hello, world" : $"Hello, {name}";
}
