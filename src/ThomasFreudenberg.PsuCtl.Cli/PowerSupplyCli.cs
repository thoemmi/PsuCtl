using System.Globalization;
using System.IO.Ports;
using ConsoleAppFramework;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal sealed class PowerSupplyCli(CliOutput output, CliOutput error, Func<string, Dc310s> open)
{
    internal static IEnumerable<string> ListPorts(string[] names, bool macOS) =>
        names.Where(name => !macOS || name.StartsWith("/dev/cu.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    /// <summary>List serial ports without opening them.</summary>
    public int Ports(ConsoleAppContext context)
    {
        if (!context.CommandArguments.IsEmpty)
            return UsageError("The ports command takes no arguments.");

        try
        {
            foreach (var name in ListPorts(SerialPort.GetPortNames(), OperatingSystem.IsMacOS()))
                output.Writer.WriteLine(name);
            return 0;
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            return DeviceError(ex);
        }
    }

    /// <summary>Show device details, output, setpoints, readings and protection limits.</summary>
    /// <param name="port">Serial port listed by 'psuctl ports'.</param>
    public int Status([Argument] string port) => WithDevice(port, supply =>
        output.WriteStatus(port, supply.Identity, supply.ReadOutputEnabled(),
            supply.ReadSettings(), supply.ReadMeasurements()));

    /// <summary>Read voltage, current and power once.</summary>
    /// <param name="port">Serial port listed by 'psuctl ports'.</param>
    public int Measure([Argument] string port) => WithDevice(port, supply =>
        output.WriteMeasurements(supply.ReadMeasurements()));

    /// <summary>Set and verify the voltage in volts.</summary>
    /// <param name="port">Serial port listed by 'psuctl ports'.</param>
    /// <param name="volts">Voltage in volts, from 0 to 30 V in steps of 10 mV.</param>
    public int SetVoltage([Argument] string port, [Argument] string volts)
    {
        if (!TrySetpoint(volts, 30, 0.01m, out var value))
            return UsageError($"Invalid value '{volts}' for <volts>. Use 0 to 30 in steps of {0.01m}.");
        return WithDevice(port, supply => supply.SetVoltage(value), $"Voltage set to {value:F2} V.");
    }

    /// <summary>Set and verify the current limit in amperes.</summary>
    /// <param name="port">Serial port listed by 'psuctl ports'.</param>
    /// <param name="amps">Current limit in amperes, from 0 to 10 A in steps of 1 mA.</param>
    public int SetCurrent([Argument] string port, [Argument] string amps)
    {
        if (!TrySetpoint(amps, 10, 0.001m, out var value))
            return UsageError($"Invalid value '{amps}' for <amps>. Use 0 to 10 in steps of {0.001m}.");
        return WithDevice(port, supply => supply.SetCurrent(value), $"Current limit set to {value:F3} A.");
    }

    /// <summary>Switch the output on or off and verify its state.</summary>
    /// <param name="port">Serial port listed by 'psuctl ports'.</param>
    /// <param name="state">Requested output state (on or off).</param>
    public int Output([Argument] string port, [Argument] string state)
    {
        var enabled = state.Equals("on", StringComparison.OrdinalIgnoreCase);
        if (!enabled && !state.Equals("off", StringComparison.OrdinalIgnoreCase))
            return UsageError("Specify on or off.");
        return WithDevice(port, supply => supply.SetOutputEnabled(enabled), enabled ? "Output is on." : "Output is off.");
    }

    private int WithDevice(string port, Action<Dc310s> action, string? confirmation = null)
    {
        if (string.IsNullOrWhiteSpace(port) || port.StartsWith('-'))
            return UsageError("Specify a serial port.");

        var changePending = false;
        try
        {
            using var supply = open(port);
            changePending = confirmation != null;
            action(supply);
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

    private static bool IsDeviceError(Exception ex) => ex is IOException or InvalidDataException or TimeoutException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    private int DeviceError(Exception ex, bool changePending = false)
    {
        error.WriteError($"psuctl: {ex.Message}");
        if (changePending)
            error.WriteError("Change unconfirmed. Check the settings and output on the device.");
        return 1;
    }

    private static bool TrySetpoint(string input, decimal maximum, decimal step, out decimal value)
    {
        // Check the original digits before decimal.TryParse can round long inputs.
        var separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        var point = input.IndexOf(separator, StringComparison.Ordinal);
        var precision = point < 0 ? 0 : input.AsSpan(point + separator.Length).TrimEnd('0').Length;
        return decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.CurrentCulture, out value) && value >= 0 && value <= maximum && precision <= step.Scale;
    }
}
