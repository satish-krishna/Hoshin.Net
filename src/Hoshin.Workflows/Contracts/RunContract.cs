using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hoshin.Workflows.Contracts;

/// <summary>The serialization and embedded schemas of the contract with the Kata Workbench.</summary>
public static class RunContract
{
    /// <summary>The embedded schema of <see cref="RunRequest"/>.</summary>
    public const string RunRequestSchema = "run-request.schema.json";

    /// <summary>The embedded schema of <see cref="KataOutcome"/>.</summary>
    public const string KataOutcomeSchema = "kata-outcome.schema.json";

    /// <summary>camelCase property names and camelCase string enums, as the Workbench reads them.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The text of an embedded schema.</summary>
    public static string ReadSchema(string name)
    {
        var resource = $"Hoshin.Workflows.Contracts.{name}";
        using var stream = typeof(RunContract).GetTypeInfo().Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded schema '{resource}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
