# ThomasFreudenberg.PsuCtl

Read and control a Kiprim DC310S bench power supply over USB serial from .NET 10
or later.

Connect the rear USB port. `Dc310s.Discover()` sends `*IDN?` to Windows COM
ports or common USB serial ports on macOS and Linux, then closes each port.
To skip discovery, pass a known port such as `COM3` or `/dev/ttyUSB0` to
`Dc310s.Open`.

```csharp
using ThomasFreudenberg.PsuCtl;

var devices = Dc310s.Discover();
if (devices.Count != 1)
{
    Console.Error.WriteLine($"Expected one DC310S, found {devices.Count}.");
    foreach (var device in devices)
        Console.WriteLine($"{device.Port}   {device.Identity.SerialNumber}");
    return;
}

using var supply = Dc310s.Open(devices[0].Port);
var settings = supply.ReadSettings();
var measured = supply.ReadMeasurements();
Console.WriteLine($"Set: {settings.VoltageSetpoint} V, {settings.CurrentSetpoint} A");
Console.WriteLine($"Measured: {measured.Volts} V, {measured.Amps} A, {measured.Watts} W");
```

Use `SetVoltage`, `SetCurrent` and `SetOutputEnabled` to control the supply.
Changes take effect immediately when the output is on.
Disposing an idle connection leaves the output unchanged.

### Measurement series

Use `MeasureSeriesAsync` to stream readings as they arrive. One series can
run per connection, including during waveform playback.

```csharp
await foreach (var sample in supply.MeasureSeriesAsync(20, TimeSpan.FromMilliseconds(500)))
{
    Console.WriteLine($"{sample.Elapsed}  {sample.Volts} V  {sample.Amps} A  {sample.Watts} W");
    foreach (var change in sample.SetpointChanges)
        Console.WriteLine($"{change.Elapsed}  {change.Quantity}  {change.From} → {change.To} ({change.Timing})");
}
```

The first sample starts immediately. Serial queries and processing can
extend the interval. Use `Elapsed` for timing and `Utc` for the host timestamp.
Pass a cancellation token or leave the loop to stop sampling independently
of playback.

Each sample includes the voltage setpoint, current limit and changes since
the previous sample. `Command` timestamps a verified write when the host
sent it. `Observed` marks the first read of a different setting. Changes at
the front panel between reads can go undetected.

### Waveforms

`PlayWaveformAsync` enables the output. Set both the voltage and current
limit in the first step. Each later step must specify at least one of them
and a duration. The host times each step.

```csharp
await supply.PlayWaveformAsync([
    new(1m, 0.050m, TimeSpan.FromSeconds(2)),
    new(TimeSpan.FromSeconds(3), volts: 2m),
    new(TimeSpan.FromSeconds(1), amps: 0.025m)
]);
```

The second step keeps the 50 mA limit. The third keeps 2 V and changes
the limit to 25 mA. An omitted or `null` setpoint keeps its previous value.
An explicit `0m` sets it to zero. Each specified setpoint is written and
verified, even if it matches the previous value.

Use `Dc310s.ValidateWaveform(steps)` to check a sequence offline.
At the start of each hold, the optional `stepStarted` callback receives
the zero-based index and a step with both active setpoints and the duration.

By default the output switches off after the last step. Pass
`keepOutputOn: true` to keep it on after a successful run. Cancel with
`cancellationToken` and await the task to let the library verify shutdown.
Canceling, disposing during playback or encountering a playback error always
triggers a shutdown attempt. If verification fails, check the output on the device.

See the [project README](https://github.com/thoemmi/PsuCtl#net-library) for
port discovery, supported ranges and error handling.
