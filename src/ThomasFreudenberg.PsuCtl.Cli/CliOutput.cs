using Spectre.Console;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal sealed class CliOutput
{
    private static readonly Style _voltage = new(Color.Aqua, decoration: Decoration.Bold);
    private static readonly Style _current = new(Color.Yellow, decoration: Decoration.Bold);
    private static readonly Style _power = new(Color.Fuchsia, decoration: Decoration.Bold);
    private static readonly Style _muted = new(Color.Grey);
    private static readonly Style _bold = new(decoration: Decoration.Bold);
    private readonly IAnsiConsole? _terminal;

    public TextWriter Writer { get; }

    private CliOutput(TextWriter writer) => Writer = writer;

    internal CliOutput(IAnsiConsole console) : this(console.Profile.Out.Writer)
    {
        if (console.Profile.Width >= 60 &&
            console.Profile.Capabilities is { Ansi: true, Unicode: true, ColorSystem: not ColorSystem.NoColors })
            _terminal = console;
    }

    public static CliOutput Create(TextWriter writer)
    {
        var output = new AnsiConsoleOutput(writer);
        if (!output.IsTerminal || Environment.GetEnvironmentVariable("NO_COLOR") != null ||
            Environment.GetEnvironmentVariable("TERM") == "dumb")
            return new CliOutput(writer);

        return new CliOutput(AnsiConsole.Create(new AnsiConsoleSettings { Out = output }));
    }

    public void WriteConfirmation(string message)
    {
        _terminal?.Write("✓ ", new Style(Color.Lime));
        Writer.WriteLine(message);
    }

    public void WriteError(string message)
    {
        if (_terminal is null)
            Writer.WriteLine(message);
        else
            _terminal.WriteLine($"✗ {message}", new Style(Color.Red));
    }

    public void WriteMeasurements(Measurements readings)
    {
        if (_terminal is null)
        {
            Writer.WriteLine(FormatMeasurements(readings));
            return;
        }

        _terminal.Write($"{readings.Volts:F3} V", _voltage);
        _terminal.Write("   │   ", _muted);
        _terminal.Write($"{readings.Amps:F3} A", _current);
        _terminal.Write("   │   ", _muted);
        _terminal.WriteLine($"{readings.Watts:F3} W", _power);
    }

    public void WriteWaveformStep(int number, int total, WaveformStep step, Measurements readings)
    {
        var heading = $"Step {number}/{total}";
        var target = $"Set {step.Volts:F2} V   {step.Amps:F3} A   {step.Duration:g}";
        if (_terminal is null)
            Writer.WriteLine($"{heading}   {target}");
        else
        {
            if (number == 1)
                _terminal.WriteLine("Playing waveform. Press Ctrl+C to stop.", _muted);
            _terminal.Write($"▶ {heading}", _bold);
            _terminal.WriteLine($"   {target}", _muted);
        }

        Writer.Write("Measured   ");
        WriteMeasurements(readings);
    }

    public void WriteStatus(string port, DeviceIdentity id, bool enabled, DeviceSettings settings, Measurements readings)
    {
        if (_terminal is null)
        {
            Writer.WriteLine($"{id.Manufacturer} {id.Model}   {port}");
            Writer.WriteLine($"Serial      {id.SerialNumber}");
            Writer.WriteLine($"Firmware    {id.Firmware}");
            Writer.WriteLine($"Output      {(enabled ? "on" : "off")}");
            Writer.WriteLine($"Setpoints   {settings.VoltageSetpoint:F2} V   {settings.CurrentSetpoint:F3} A");
            Writer.WriteLine($"Measured    {FormatMeasurements(readings)}");
            Writer.WriteLine($"Protection  {settings.OvervoltageProtection:F3} V (OVP)   {settings.OvercurrentProtection:F3} A (OCP)");
            return;
        }

        _terminal.Write($"⚡ {id.Manufacturer} {id.Model}", _bold);
        _terminal.Write($"   {port}    ", _muted);
        _terminal.WriteLine(enabled ? "● OUTPUT ON" : "○ OUTPUT OFF",
            new Style(enabled ? Color.Lime : Color.Silver, decoration: Decoration.Bold));

        var table = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey);
        table.AddColumn(new TableColumn(Text.Empty).Width(9));
        table.AddColumn(new TableColumn(new Text("Measured", _bold)).RightAligned().Width(10));
        table.AddColumn(new TableColumn(new Text("Setpoint", _bold)).RightAligned().Width(10));
        table.AddColumn(new TableColumn(new Text("Protection", _bold)).RightAligned().Width(14));
        table.AddRow(new Text("Voltage"), new Text($"{readings.Volts:F3} V", _voltage),
            new Text($"{settings.VoltageSetpoint:F2} V"), new Text($"{settings.OvervoltageProtection:F3} V OVP"));
        table.AddRow(new Text("Current"), new Text($"{readings.Amps:F3} A", _current),
            new Text($"{settings.CurrentSetpoint:F3} A"), new Text($"{settings.OvercurrentProtection:F3} A OCP"));
        table.AddRow(new Text("Power"), new Text($"{readings.Watts:F3} W", _power),
            new Text("—", _muted), new Text("—", _muted));
        _terminal.Write(table);
        _terminal.WriteLine($" Serial {id.SerialNumber}   ·   Firmware {id.Firmware}", _muted);
    }

    private static string FormatMeasurements(Measurements readings) =>
        $"{readings.Volts:F3} V   {readings.Amps:F3} A   {readings.Watts:F3} W";
}
