using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal sealed record NoArguments;
internal sealed record SelectDeviceArguments(string Port);
internal sealed record SetOutputArguments(bool Enabled);
internal sealed record StartWaveformArguments(WaveformStepInput[] Steps);
internal sealed record MeasureSeriesArguments(int Count, int IntervalMs)
{
    public const int _maxCount = 1000;
    public const int _maxIntervalMs = 60_000;
}

// A verified setpoint has the same shape in the request and the response.
internal sealed record VoltageSetpoint(decimal Volts);
internal sealed record CurrentLimit(decimal Amps);

internal sealed record DeviceListResult(IReadOnlyList<DiscoveredDevice> Devices, string? SelectedPort);
internal sealed record SelectionResult(string SelectedPort);
internal sealed record MeasurementResult(string Port, decimal Volts, decimal Amps, decimal Watts);
internal sealed record SeriesResult(string Port, SeriesSetpoints InitialSetpoints,
    SeriesSample[] Samples, IReadOnlyList<SeriesChange> SetpointChanges);
[method: JsonConstructor]
internal readonly record struct SeriesSetpoints(decimal Volts, decimal Amps);
[method: JsonConstructor]
internal readonly record struct SeriesSample(DateTimeOffset Utc, double ElapsedMs, decimal Volts, decimal Amps, decimal Watts);
[method: JsonConstructor]
internal readonly record struct SeriesChange(DateTimeOffset Utc, double ElapsedMs, SetpointQuantity Quantity,
    decimal From, decimal To, SetpointTiming Timing);
internal sealed record StatusResult(string Port, DeviceIdentity Identity, DeviceSettings Settings,
    Measurements Measurements, WaveformStatus Waveform, bool OutputEnabled);
internal sealed record WaveformStatus(string State, string? Error);
internal sealed record StartWaveformResult(int Steps, WaveformStatus Waveform);
internal sealed record OutputResult(bool OutputEnabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WaveformStatus? Waveform = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Strict, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata, Converters = [typeof(QuantityConverter), typeof(TimingConverter)])]
[JsonSerializable(typeof(NoArguments))]
[JsonSerializable(typeof(SelectDeviceArguments))]
[JsonSerializable(typeof(SetOutputArguments))]
[JsonSerializable(typeof(WaveformStepInput[]))]
[JsonSerializable(typeof(StartWaveformArguments))]
[JsonSerializable(typeof(VoltageSetpoint))]
[JsonSerializable(typeof(CurrentLimit))]
[JsonSerializable(typeof(DeviceListResult))]
[JsonSerializable(typeof(SelectionResult))]
[JsonSerializable(typeof(MeasurementResult))]
[JsonSerializable(typeof(MeasureSeriesArguments))]
[JsonSerializable(typeof(SeriesResult))]
[JsonSerializable(typeof(StatusResult))]
[JsonSerializable(typeof(StartWaveformResult))]
[JsonSerializable(typeof(OutputResult))]
[JsonSerializable(typeof(JsonNode))]
internal partial class CliJson : JsonSerializerContext;

internal sealed class QuantityConverter() : JsonStringEnumConverter<SetpointQuantity>(JsonNamingPolicy.CamelCase, false);
internal sealed class TimingConverter() : JsonStringEnumConverter<SetpointTiming>(JsonNamingPolicy.CamelCase, false);
