using System.Globalization;
using System.Text.Json;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal static class WaveformFile
{
    public static WaveformStep[] Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected an array of waveform steps.");

        var steps = new WaveformStep[root.GetArrayLength()];
        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            var number = index + 1;
            if (item.ValueKind != JsonValueKind.Object)
                throw new JsonException($"Step {number} must be an object.");

            var volts = ReadNumber(item, "volts", number);
            var amps = ReadNumber(item, "amps", number);
            // TimeSpan also accepts "2" as two days. Require hours, minutes and seconds.
            if (!item.TryGetProperty("duration", out var time) || time.ValueKind != JsonValueKind.String ||
                time.GetString() is not { } text || text.AsSpan().Count(':') != 2 ||
                !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var duration))
                throw new JsonException($"Step {number} needs a duration like \"00:00:02.500\".");

            foreach (var property in item.EnumerateObject())
            {
                if (!property.NameEquals("volts") && !property.NameEquals("amps") && !property.NameEquals("duration"))
                    throw new JsonException($"Unknown property '{property.Name}' in step {number}.");
            }

            steps[index++] = new WaveformStep(volts, amps, duration);
        }

        Dc310s.ValidateWaveform(steps);
        return steps;
    }

    private static decimal? ReadNumber(JsonElement step, string name, int number)
    {
        if (!step.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var result))
            return result;

        throw new JsonException($"Step {number} needs a number for '{name}'.");
    }
}
