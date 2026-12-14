using System.Globalization;

namespace ThomasFreudenberg.PsuCtl;

/// <summary>Device identification returned by the power supply.</summary>
public sealed record DeviceIdentity(string Manufacturer, string Model, string SerialNumber, string Firmware);

/// <summary>Measured terminal voltage, load current and power.</summary>
public sealed record Measurements(decimal Volts, decimal Amps, decimal Watts);

/// <summary>Setpoints and protection thresholds in volts and amperes.</summary>
public sealed record DeviceSettings(
    decimal VoltageSetpoint,
    decimal CurrentSetpoint,
    decimal OvervoltageProtection,
    decimal OvercurrentProtection);

/// <summary>A synchronous USB serial connection to a Kiprim DC310S.</summary>
/// <remarks>
/// Multiple threads can safely share one instance. Each call has exclusive access to the
/// connection for all its commands and replies, including any readback or retry.
/// <see cref="Dispose"/> waits for an active exchange to finish before closing the port.
/// Another thread can run between separate calls. Synchronize those calls in your
/// application if they must run as a single operation.
/// </remarks>
public sealed class Dc310s : IDisposable
{
    private readonly IScpiPort _port;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>Opens the serial port and verifies the device identity without changing the output.</summary>
    /// <exception cref="InvalidDataException">The device did not identify itself as a Kiprim DC310S.</exception>
    public static Dc310s Open(string portName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        return new Dc310s(new ScpiPort(portName));
    }

    internal Dc310s(IScpiPort port)
    {
        _port = port;
        Identity = Execute(static device => device.Connect());
    }

    /// <summary>The identity read when the connection was opened.</summary>
    public DeviceIdentity Identity { get; }

    /// <summary>Reads voltage, current and power in three consecutive queries.</summary>
    public Measurements ReadMeasurements() => Execute(static device => new Measurements(
        device.ReadNumber("MEASure:VOLTage?"),
        device.ReadNumber("MEASure:CURRent?"),
        device.ReadNumber("MEASure:POWer?")));

    /// <summary>Reads the configured voltage, current and protection thresholds.</summary>
    public DeviceSettings ReadSettings() => Execute(static device => new DeviceSettings(
        device.ReadNumber("VOLTage?"),
        device.ReadNumber("CURRent?"),
        device.ReadNumber("VOLTage:LIMit?"),
        device.ReadNumber("CURRent:LIMit?")));

    /// <summary>Reads whether the output is enabled.</summary>
    public bool ReadOutputEnabled() => Execute(static device => device.QueryOutput());

    /// <summary>Sets and verifies the voltage in volts (0 to 30 in steps of 0.01).</summary>
    public void SetVoltage(decimal volts)
    {
        if (volts is < 0 or > 30 || volts % 0.01m != 0)
            throw new ArgumentOutOfRangeException(nameof(volts), volts, "Use 0 to 30 V in steps of 0.01 V.");

        SetAndVerify("VOLTage", "VOLTage?", volts);
    }

    /// <summary>Sets and verifies the current in amperes (0 to 10 in steps of 0.001).</summary>
    public void SetCurrent(decimal amps)
    {
        if (amps is < 0 or > 10 || amps % 0.001m != 0)
            throw new ArgumentOutOfRangeException(nameof(amps), amps, "Use 0 to 10 A in steps of 0.001 A.");

        SetAndVerify("CURRent", "CURRent?", amps);
    }

    /// <summary>Switches the output and verifies the reported state.</summary>
    /// <remarks>If verification fails, the output may still be on.</remarks>
    public void SetOutputEnabled(bool enabled)
    {
        var actual = Execute(enabled, static (device, turnOn) =>
        {
            device._port.WriteLine(turnOn ? "OUTPut 1" : "OUTPut 0");
            return turnOn ? device.QueryOutput() : device.ConfirmOutputOff();
        });

        if (actual != enabled)
            throw new InvalidOperationException("The reported output state differs from the requested state.");
    }

    /// <summary>Closes the connection without changing the output or setpoints.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _port.Dispose();
        }
    }

    private DeviceIdentity Connect()
    {
        _port.Open();
        var reply = Query("*IDN?");
        // A fifth range lets us reject extra fields instead of folding them into the firmware.
        Span<Range> fields = stackalloc Range[5];
        if (reply.Split(fields, ',', StringSplitOptions.TrimEntries) != 4 ||
            !reply[fields[0]].Equals("KIPRIM", StringComparison.OrdinalIgnoreCase) ||
            !reply[fields[1]].Equals("DC310S", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a Kiprim DC310S identification response.");

        var serialNumber = reply[fields[2]];
        var firmware = reply[fields[3]];
        if (firmware.StartsWith("FV:", StringComparison.OrdinalIgnoreCase))
            firmware = firmware[3..].Trim();

        if (serialNumber.IsEmpty || firmware.IsEmpty)
            throw new InvalidDataException("The device did not report a serial number and firmware version.");

        return new DeviceIdentity(reply[fields[0]].ToString(), reply[fields[1]].ToString(),
            serialNumber.ToString(), firmware.ToString());
    }

    private void SetAndVerify(string command, string query, decimal value)
    {
        var actual = Execute((command, query, value), static (device, request) =>
        {
            Span<char> line = stackalloc char[32];
            if (!line.TryWrite(CultureInfo.InvariantCulture, $"{request.command} {request.value:F3}", out var length))
                throw new InvalidOperationException("The setpoint command is too long.");

            device._port.WriteLine(line[..length]);
            return device.ReadNumber(request.query);
        });

        if (actual != value)
            throw new InvalidOperationException($"{command} requested {value}, but the device reported {actual}.");
    }

    private bool ConfirmOutputOff()
    {
        // The DC310S can miss a query immediately after switching off.
        Thread.Sleep(100);
        try
        {
            return QueryOutput();
        }
        catch (TimeoutException)
        {
            // A late reply must not count as confirmation. Never replay the write.
            _port.Close();
            if (Connect() != Identity)
                throw new IOException("The device changed while verifying that the output is off.");

            return QueryOutput();
        }
    }

    private bool QueryOutput()
    {
        var reply = Query("OUTPut?");
        if (reply is "1" || reply.Equals("ON", StringComparison.OrdinalIgnoreCase))
            return true;
        if (reply is "0" || reply.Equals("OFF", StringComparison.OrdinalIgnoreCase))
            return false;

        throw new InvalidDataException($"Unexpected output state '{reply}'.");
    }

    private decimal ReadNumber(string command)
    {
        var reply = Query(command);
        if (!decimal.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException($"Unexpected response to {command}: '{reply}'.");

        return value;
    }

    private ReadOnlySpan<char> Query(string command)
    {
        _port.WriteLine(command);
        var reply = _port.ReadLine().Trim();
        if (reply.Equals("ERR", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The power supply returned ERR for {command}.");

        return reply;
    }

    private T Execute<T>(Func<Dc310s, T> operation) =>
        Execute(operation, static (device, action) => action(device));

    private T Execute<TState, T>(TState state, Func<Dc310s, TState, T> operation)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                return operation(this, state);
            }
            catch
            {
                // A failed exchange can leave the next reply out of sync.
                Dispose();
                throw;
            }
        }
    }
}
