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

/// <summary>Supported setpoints for a voltage or current setting.</summary>
public sealed class SetpointRange
{
    internal SetpointRange(decimal minimum, decimal maximum, decimal step) =>
        (Minimum, Maximum, Step) = (minimum, maximum, step);

    /// <summary>Lowest supported value, inclusive.</summary>
    public decimal Minimum { get; }

    /// <summary>Highest supported value, inclusive.</summary>
    public decimal Maximum { get; }

    /// <summary>Increment between consecutive setpoints.</summary>
    public decimal Step { get; }

    /// <summary>Checks both the bounds and the step size.</summary>
    public bool Contains(decimal value) => value >= Minimum && value <= Maximum && value % Step == 0;

    internal void Validate(decimal value, string parameterName, string unit)
    {
        if (!Contains(value))
            throw new ArgumentOutOfRangeException(parameterName, value, string.Create(CultureInfo.InvariantCulture,
                $"Use {Minimum} to {Maximum} {unit} in steps of {Step} {unit}."));
    }
}

/// <summary>A USB serial connection to a Kiprim DC310S.</summary>
/// <remarks>
/// Multiple threads can safely share one instance. Each synchronous call and each
/// waveform step or series sample has exclusive access during its commands and
/// readbacks. During a hold, reads are allowed and manual changes are rejected,
/// except that switching the output off stops playback.
/// <see cref="Dispose"/> waits for an active exchange to finish before closing the port.
/// Another thread can run between separate calls. Synchronize those calls in your
/// application if they must run as a single operation.
/// </remarks>
public sealed partial class Dc310s : IDisposable
{
    private readonly IScpiPort _port;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>Supported voltage setpoints in volts.</summary>
    public static SetpointRange VoltageRange { get; } = new(0, 30, 0.01m);

    /// <summary>Supported current limits in amperes.</summary>
    public static SetpointRange CurrentRange { get; } = new(0, 10, 0.001m);

    /// <summary>Opens the serial port and verifies the device identity without changing the output.</summary>
    /// <exception cref="InvalidDataException">The device did not identify itself as a Kiprim DC310S.</exception>
    public static Dc310s Open(string portName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        return new Dc310s(new ScpiPort(portName, TimeSpan.FromSeconds(2)));
    }

    internal Dc310s(IScpiPort port)
    {
        _port = port;
        Identity = Execute(static device => device.Connect());
    }

    /// <summary>The identity read when the connection was opened.</summary>
    public DeviceIdentity Identity { get; }

    /// <summary>Reads voltage, current and power in three consecutive queries.</summary>
    public Measurements ReadMeasurements() => Execute(static device =>
    {
        var (volts, amps, watts) = device.QueryMeasurements();
        return new Measurements(volts, amps, watts);
    });

    private (decimal Volts, decimal Amps, decimal Watts) QueryMeasurements() =>
        (ReadNumber("MEASure:VOLTage?"), ReadNumber("MEASure:CURRent?"), ReadNumber("MEASure:POWer?"));

    /// <summary>Reads the configured voltage, current and protection thresholds.</summary>
    public DeviceSettings ReadSettings() => Execute(static device => new DeviceSettings(
        device.ReadNumber("VOLTage?"),
        device.ReadNumber("CURRent?"),
        device.ReadNumber("VOLTage:LIMit?"),
        device.ReadNumber("CURRent:LIMit?")));

    /// <summary>Reads whether the output is enabled.</summary>
    public bool ReadOutputEnabled() => Execute(static device => device.QueryOutput());

    /// <summary>Sets and verifies the voltage in volts. See <see cref="VoltageRange"/> for supported values.</summary>
    public void SetVoltage(decimal volts)
    {
        ValidateVoltage(volts);
        lock (_gate)
        {
            EnsureManualControl();
            WriteVoltage(volts);
        }
    }

    /// <summary>Sets and verifies the current limit in amperes. See <see cref="CurrentRange"/> for supported values.</summary>
    public void SetCurrent(decimal amps)
    {
        ValidateCurrent(amps);
        lock (_gate)
        {
            EnsureManualControl();
            WriteCurrent(amps);
        }
    }

    private void WriteVoltage(decimal volts) => SetAndVerify("VOLTage", "VOLTage?", volts);

    private void WriteCurrent(decimal amps) => SetAndVerify("CURRent", "CURRent?", amps);

    private static void ValidateVoltage(decimal volts) => VoltageRange.Validate(volts, nameof(volts), "V");

    private static void ValidateCurrent(decimal amps) => CurrentRange.Validate(amps, nameof(amps), "A");

    /// <summary>Switches the output and verifies the reported state.</summary>
    /// <remarks>Switching off stops an active waveform. If verification fails, the output may still be on.</remarks>
    public void SetOutputEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (!enabled && _waveform is { } run)
            {
                StopWaveform(run);
                return;
            }

            EnsureManualControl();
            SetOutputAndVerify(enabled);
        }
    }

    private void SetOutputAndVerify(bool enabled, bool reconnect = false)
    {
        var actual = Execute((enabled, reconnect), static (device, request) =>
        {
            device._port.WriteLine(request.enabled ? "OUTPut 1" : "OUTPut 0");
            return request.enabled ? device.QueryOutput() : device.ConfirmOutputOff(request.reconnect);
        });

        if (actual != enabled)
            throw new InvalidOperationException("The reported output state differs from the requested state.");
    }

    /// <summary>Stops any active waveform, then closes the connection. Otherwise leaves the output unchanged.</summary>
    public void Dispose()
    {
        lock (_gate)
            Close();
    }

    private void Close(Exception? exchangeError = null)
    {
        try
        {
            if (_waveform is { } run)
                StopWaveform(run, exchangeError);
        }
        finally
        {
            if (!_disposed)
            {
                _disposed = true;
                _port.Dispose();
            }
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

            var sent = device._series?.Elapsed ?? default;
            device._port.WriteLine(line[..length]);
            var reading = device.ReadNumber(request.query);
            if (reading == request.value)
                device._series?.Record(request.command == "VOLTage" ? SetpointQuantity.Voltage : SetpointQuantity.Current,
                    reading, sent, SetpointTiming.Command);
            return reading;
        });

        if (actual != value)
            throw new InvalidOperationException($"{command} requested {value}, but the device reported {actual}.");
    }

    private bool ConfirmOutputOff(bool reconnect)
    {
        // The DC310S can miss a query immediately after switching off.
        Thread.Sleep(100);
        if (reconnect)
            return ReconnectAndQueryOutput();

        try
        {
            return QueryOutput();
        }
        catch (TimeoutException)
        {
            // A late reply must not count as confirmation. Never replay the write.
            return ReconnectAndQueryOutput();
        }
    }

    private bool ReconnectAndQueryOutput()
    {
        _port.Close();
        if (Connect() != Identity)
            throw new IOException("The device changed while verifying that the output is off.");

        return QueryOutput();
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
            catch (Exception error)
            {
                // A failed exchange can leave the next reply out of sync.
                Close(error);
                throw;
            }
        }
    }
}
