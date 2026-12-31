using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal readonly record struct ToolCall(CancellationToken Token, Func<int, int, CancellationToken, Task>? ReportProgress);

internal sealed class McpTools(bool allowControl)
{
    private readonly Dictionary<string, Func<JsonNode, ToolCall, ValueTask<JsonElement>>> _handlers = [];
    public List<Tool> Definitions { get; } = [];

    public void Add<TInput, TOutput>(string name, string description, JsonTypeInfo<TInput> input,
        JsonTypeInfo<TOutput> output, Func<TInput, TOutput> call, bool control = false) =>
        AddAsync(name, description, input, output, (args, _) => ValueTask.FromResult(call(args)), control);

    public void AddAsync<TInput, TOutput>(string name, string description, JsonTypeInfo<TInput> input,
        JsonTypeInfo<TOutput> output, Func<TInput, ToolCall, ValueTask<TOutput>> call, bool control = false)
    {
        if (control && !allowControl)
            return;

        Definitions.Add(new Tool
        {
            Name = name,
            Description = description,
            InputSchema = Schema(input),
            OutputSchema = Schema(output),
            Annotations = new ToolAnnotations { ReadOnlyHint = !control, DestructiveHint = control, OpenWorldHint = false }
        });
        _handlers.Add(name, async (arguments, context) =>
        {
            var args = arguments.Deserialize(input) ?? throw new JsonException("Tool arguments must be an object.");
            return JsonSerializer.SerializeToElement(await call(args, context), output);
        });
    }

    public ValueTask<JsonElement> InvokeAsync(string name, JsonNode? arguments, ToolCall context)
    {
        if (!_handlers.TryGetValue(name, out var call))
            throw new McpProtocolException($"Unknown or disabled tool '{name}'. Control requires --allow-control.",
                McpErrorCode.InvalidParams);
        return call(arguments ?? new JsonObject(), context);
    }

    private static readonly JsonSchemaExporterOptions _schemaOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = AddConstraints
    };

    private static JsonElement Schema(JsonTypeInfo type) =>
        JsonSerializer.SerializeToElement(type.GetJsonSchemaAsNode(_schemaOptions), CliJson.Default.JsonNode);

    // The serializer knows the JSON types and required properties. Add the device-specific constraints.
    private static JsonNode AddConstraints(JsonSchemaExporterContext context, JsonNode schema)
    {
        var type = context.TypeInfo.Type;
        if (type == typeof(NoArguments))
            schema["properties"] = new JsonObject();
        if (schema is not JsonObject || schema["properties"] is not JsonObject properties)
            return schema;

        if (type == typeof(SelectDeviceArguments))
            properties["port"]!["minLength"] = 1;
        if (type == typeof(MeasureSeriesArguments))
        {
            properties["count"]!["minimum"] = 1;
            properties["count"]!["maximum"] = MeasureSeriesArguments._maxCount;
            properties["intervalMs"]!["minimum"] = 1;
            properties["intervalMs"]!["maximum"] = MeasureSeriesArguments._maxIntervalMs;
        }
        if (type == typeof(VoltageSetpoint) || type == typeof(WaveformStepInput))
            Setpoint(properties["volts"]!, Dc310s.VoltageRange);
        if (type == typeof(CurrentLimit) || type == typeof(WaveformStepInput))
            Setpoint(properties["amps"]!, Dc310s.CurrentRange);
        if (type == typeof(WaveformStepInput))
        {
            properties["duration"]!["description"] = "Hold time, e.g. 00:00:01.500 (minimum 1 ms).";
            schema["anyOf"] = new JsonArray(
                new JsonObject { ["required"] = new JsonArray("volts") },
                new JsonObject { ["required"] = new JsonArray("amps") });
        }
        if (type == typeof(StartWaveformArguments))
        {
            var steps = properties["steps"]!;
            steps["minItems"] = 1;
            var first = steps["items"]!.DeepClone().AsObject();
            first.Remove("anyOf");
            first["required"] = new JsonArray("volts", "amps", "duration");
            steps["prefixItems"] = new JsonArray(first);
        }
        return schema;
    }

    private static void Setpoint(JsonNode property, SetpointRange range)
    {
        property["type"] = "number"; // Optional step values can be omitted but cannot be null.
        property["minimum"] = range.Minimum;
        property["maximum"] = range.Maximum;
        property["multipleOf"] = range.Step;
    }
}
