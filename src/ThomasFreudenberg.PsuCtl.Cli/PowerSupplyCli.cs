using System.Globalization;
using System.IO.Ports;
using System.Text.Json;
using ConsoleAppFramework;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal sealed class PowerSupplyCli(CliOutput output, CliOutput error, Func<string, Dc310s> open,
    Func<IReadOnlyList<DiscoveredDevice>> discover)
{
    internal static IEnumerable<string> ListPorts(string[] names, bool macOS) =>
        names.Where(name => !macOS || name.StartsWith("/dev/cu.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    /// <summary>List serial ports without opening them.</summary>
    public int Ports(ConsoleAppContext context) =>
        List(context, static () => ListPorts(SerialPort.GetPortNames(), OperatingSystem.IsMacOS()));

    /// <summary>Probe serial ports with *IDN? and list detected Kiprim DC310S devices.</summary>
    public int Devices(ConsoleAppContext context) => List(context, () => discover().Select(Describe));

    private int List(ConsoleAppContext context, Func<IEnumerable<string>> lines)
    {
        if (!context.CommandArguments.IsEmpty)
            return UsageError($"The {context.CommandName} command takes no arguments.");

        try
        {
            foreach (var line in lines())
                output.Writer.WriteLine(line);
            return 0;
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            return DeviceError(ex);
        }
    }

    /// <summary>Show device details, output, setpoints, readings and protection limits.</summary>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    public int Status(string? port = null) => WithDevice(port, (supply, name) =>
        output.WriteStatus(name, supply.Identity, supply.ReadOutputEnabled(),
            supply.ReadSettings(), supply.ReadMeasurements()));

    /// <summary>Read voltage, current and power once.</summary>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    public int Measure(string? port = null) => WithDevice(port, (supply, _) =>
        output.WriteMeasurements(supply.ReadMeasurements()));

    /// <summary>Set and verify the voltage in volts.</summary>
    /// <param name="volts">Voltage from 0 to 30 V in steps of 10 mV.</param>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    public int SetVoltage([Argument] string volts, string? port = null)
    {
        var range = Dc310s.VoltageRange;
        if (!TrySetpoint(volts, range, out var value))
            return InvalidSetpoint(volts, nameof(volts), range);
        return WithDevice(port, (supply, _) => supply.SetVoltage(value), $"Voltage set to {value:F2} V.");
    }

    /// <summary>Set and verify the current limit in amperes.</summary>
    /// <param name="amps">Current limit from 0 to 10 A in steps of 1 mA.</param>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    public int SetCurrent([Argument] string amps, string? port = null)
    {
        var range = Dc310s.CurrentRange;
        if (!TrySetpoint(amps, range, out var value))
            return InvalidSetpoint(amps, nameof(amps), range);
        return WithDevice(port, (supply, _) => supply.SetCurrent(value), $"Current limit set to {value:F3} A.");
    }

    /// <summary>Switch the output on or off and verify its state.</summary>
    /// <param name="state">Requested output state (on or off).</param>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    public int Output([Argument] string state, string? port = null)
    {
        var enabled = state.Equals("on", StringComparison.OrdinalIgnoreCase);
        if (!enabled && !state.Equals("off", StringComparison.OrdinalIgnoreCase))
            return UsageError("Specify on or off.");
        return WithDevice(port, (supply, _) => supply.SetOutputEnabled(enabled), enabled ? "Output is on." : "Output is off.");
    }

    /// <summary>Play a JSON waveform. Enables the output. Press Ctrl+C to stop.</summary>
    /// <param name="file">JSON waveform file.</param>
    /// <param name="port">-p, Serial port. Omit to discover a single DC310S.</param>
    /// <param name="keepOutputOn">Leave the output on after successful playback only.</param>
    /// <param name="cancellationToken">Stop playback and switch off the output.</param>
    public async Task<int> Waveform([Argument] string file, string? port = null,
        bool keepOutputOn = false, CancellationToken cancellationToken = default)
    {
        if (InvalidPort(port))
            return UsageError("Specify a serial port after --port or -p.");

        WaveformStep[] steps;
        try
        {
            steps = WaveformFile.Read(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return UsageError($"Cannot read waveform '{file}'. {ex.Message}");
        }

        try
        {
            using var supply = OpenDevice(port, out _);
            var started = false;
            try
            {
                await supply.PlayWaveformAsync(steps, keepOutputOn, cancellationToken, (index, step) =>
                {
                    started = true;
                    output.WriteWaveformStep(index + 1, steps.Length, step, supply.ReadMeasurements());
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Once playback starts, the library verifies shutdown before reporting cancellation.
                if (!started && supply.ReadOutputEnabled())
                    return DeviceError("Waveform canceled. The output is still on.");
                output.WriteConfirmation("Waveform stopped. Output is off.");
                return 130;
            }

            if (keepOutputOn && !supply.ReadOutputEnabled())
                return DeviceError("Waveform complete. The output is unexpectedly off.");
            output.WriteConfirmation(keepOutputOn
                ? "Waveform complete. Output is on."
                : "Waveform complete. Output is off.");
            return 0;
        }
        catch (ArgumentException ex) when (ex.ParamName == nameof(steps))
        {
            return UsageError(ex.Message);
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            return DeviceError(ex);
        }
    }

    /// <summary>Run a local MCP server over standard input and output. Read-only by default.</summary>
    /// <param name="port">-p, Restrict the session to this serial port. Omit to discover devices.</param>
    /// <param name="allowControl">Allow changes to setpoints, output and waveform playback.</param>
    /// <param name="cancellationToken">Stop the server and release the device.</param>
    public async Task<int> Mcp(string? port = null, bool allowControl = false,
        CancellationToken cancellationToken = default)
    {
        if (InvalidPort(port))
            return UsageError("Specify a serial port after --port or -p.");

        try
        {
            await using var session = new McpSession(open, discover, port, allowControl);
            await session.RunAsync(cancellationToken);
            return 0;
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            return DeviceError(ex);
        }
    }

    private static bool InvalidPort(string? port) =>
        port is not null && (string.IsNullOrWhiteSpace(port) || port.StartsWith('-'));

    private static string Describe(DiscoveredDevice device)
    {
        var (port, id) = device;
        return $"{port}   {id.Manufacturer} {id.Model}   Serial {id.SerialNumber}   Firmware {id.Firmware}";
    }

    private Dc310s OpenDevice(string? port, out string name)
    {
        if (port is not null)
        {
            name = port;
            return open(port);
        }

        var devices = discover();
        if (devices.Count == 0)
            throw new InvalidOperationException("No Kiprim DC310S found. Use 'psuctl ports' to list ports and --port to select one.");
        if (devices.Count > 1)
            throw new InvalidOperationException("Multiple DC310S devices found. Select one with --port or -p." + Environment.NewLine +
                string.Join(Environment.NewLine, devices.Select(Describe)));

        var device = devices[0];
        name = device.Port;
        var supply = open(name);
        if (supply.Identity == device.Identity)
            return supply;

        supply.Dispose();
        throw new IOException($"The device on '{name}' changed after discovery.");
    }

    private int WithDevice(string? port, Action<Dc310s, string> action, string? confirmation = null)
    {
        if (InvalidPort(port))
            return UsageError("Specify a serial port after --port or -p.");

        var changePending = false;
        try
        {
            using var supply = OpenDevice(port, out var name);
            changePending = confirmation != null;
            action(supply, name);
            changePending = false;
            if (confirmation != null)
                output.WriteConfirmation(confirmation);
            return 0;
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            return DeviceError(ex, changePending);
        }
    }

    public int UsageError(string message)
    {
        error.WriteError($"psuctl: {message}");
        return 2;
    }

    internal static bool IsDeviceError(Exception ex) => ex is IOException or InvalidDataException or TimeoutException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    private int DeviceError(Exception ex, bool changePending = false) => DeviceError(ex.Message, changePending);

    private int DeviceError(string message, bool changePending = false)
    {
        error.WriteError($"psuctl: {message}");
        if (changePending)
            error.WriteError("Change unconfirmed. Check the settings and output on the device.");
        return 1;
    }

    private int InvalidSetpoint(string input, string name, SetpointRange range) =>
        UsageError($"Invalid value '{input}' for <{name}>. Use {range.Minimum} to {range.Maximum} in steps of {range.Step}.");

    private static bool TrySetpoint(string input, SetpointRange range, out decimal value)
    {
        // Check the original digits before decimal.TryParse can round long inputs.
        var separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        var point = input.IndexOf(separator, StringComparison.Ordinal);
        var precision = point < 0 ? 0 : input.AsSpan(point + separator.Length).TrimEnd('0').Length;
        return decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.CurrentCulture, out value) && precision <= range.Step.Scale && range.Contains(value);
    }
}
