using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The text check behind the scaffold judge: every added member body only throws.</summary>
public sealed class StubBodiesTests
{
    private static List<string> Check(string text, string? old = null) => StubBodies.Problems("src/A.cs", text, old);

    [Theory]
    [InlineData("public class A { public int M() { throw new System.NotImplementedException(); } }")]
    [InlineData("public class A { public int M() => throw new System.NotImplementedException(); }")]
    [InlineData("public class A { public int P { get => throw new System.NotImplementedException(); set => throw new System.NotImplementedException(); } }")]
    [InlineData("public class A { public int P { get { throw new System.NotImplementedException(); } } }")]
    [InlineData("public class A { public A(int x = 1) : base() { throw new System.NotImplementedException(); } }")]
    [InlineData("public class A { public int P { get; set; } public int F = 3; public System.Func<int> G = () => 1; }")]
    [InlineData("public interface I { int M(); }")]
    [InlineData("public abstract class A { public abstract int M(); }")]
    [InlineData("public class A { public int M<T>() where T : class { /* TODO */ throw new System.NotImplementedException(\"a; b {\"); } }")]
    public void Throwing_or_bodiless_members_pass(string source)
    {
        Assert.Empty(Check(source));
    }

    [Theory]
    [InlineData("public class A { public int M() { return 1; } }")]
    [InlineData("public class A { public int M() => 1; }")]
    [InlineData("public class A { public int P { get { return 1; } } }")]
    [InlineData("public class A { public int P => 1; }")]
    [InlineData("public class A { public void M() { } }")]
    [InlineData("public class A { public int M() { throw new System.Exception(); return 1; } }")]
    [InlineData("public class A { public int M<T>() where T : class { return 1; } }")]
    [InlineData("namespace N { public class A { public int M() { var s = \"}\"; return 1; } } }")]
    public void Logic_in_a_body_fails(string source)
    {
        Assert.Single(Check(source));
    }

    [Fact]
    public void An_untouched_body_is_not_checked()
    {
        const string Old = "public class A\n{\n    public int Old()\n    {\n        return 1;\n    }\n}\n";
        const string New = "public class A\n{\n    public int Old()\n    {\n        return 1;\n    }\n\n    public int Added()\n    {\n        throw new System.NotImplementedException();\n    }\n}\n";

        Assert.Empty(Check(New, Old));
    }

    [Fact]
    public void A_body_that_gained_a_line_is_checked()
    {
        const string Old = "public class A\n{\n    public int M()\n    {\n        throw new System.NotImplementedException();\n    }\n}\n";
        const string New = "public class A\n{\n    public int M()\n    {\n        var x = 1;\n        throw new System.NotImplementedException();\n    }\n}\n";

        var problems = Check(New, Old);

        Assert.Single(problems);
        Assert.Contains("src/A.cs:4", problems[0], StringComparison.Ordinal);
    }
}
