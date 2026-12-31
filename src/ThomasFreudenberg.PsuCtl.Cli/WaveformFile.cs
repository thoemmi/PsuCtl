using System.Globalization;
using System.Text.Json;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal record struct WaveformStepInput
{
    // Omission keeps the previous setpoint. An explicit JSON null is invalid.
    public decimal? Volts { get; set => field = value ?? throw new JsonException("Expected a number for 'volts'."); }
    public decimal? Amps { get; set => field = value ?? throw new JsonException("Expected a number for 'amps'."); }
    public required string Duration { get; set; }
}

internal static class WaveformFile
{
    public static WaveformStep[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        var steps = JsonSerializer.Deserialize(stream, CliJson.Default.WaveformStepInputArray)
            ?? throw new JsonException("Expected an array of waveform steps.");
        return Parse(steps);
    }

    internal static WaveformStep[] Parse(WaveformStepInput[] input)
    {
        var steps = new WaveformStep[input.Length];
        for (var index = 0; index < input.Length; index++)
        {
            var step = input[index];
            // TimeSpan also accepts "2" as two days. Require hours, minutes and seconds.
            if (step.Duration.AsSpan().Count(':') != 2 ||
                !TimeSpan.TryParseExact(step.Duration, "c", CultureInfo.InvariantCulture, out var duration))
                throw new JsonException($"Step {index + 1} needs a duration like \"00:00:02.500\".");

            steps[index] = new WaveformStep(step.Volts, step.Amps, duration);
        }

        Dc310s.ValidateWaveform(steps);
        return steps;
    }
}
