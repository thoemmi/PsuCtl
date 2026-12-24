# ThomasFreudenberg.PsuCtl

Read and control a Kiprim DC310S bench power supply over USB serial from .NET 10
or later.

Connect the rear USB port and pass the port name as the first argument, for
example `COM3` on Windows or `/dev/cu.usbserial-21120` on macOS. This example
reads the setpoints and measurements without changing the output.

```csharp
using ThomasFreudenberg.PsuCtl;

using var supply = Dc310s.Open(args[0]);
var settings = supply.ReadSettings();
var measured = supply.ReadMeasurements();
Console.WriteLine($"Set: {settings.VoltageSetpoint} V, {settings.CurrentSetpoint} A");
Console.WriteLine($"Measured: {measured.Volts} V, {measured.Amps} A, {measured.Watts} W");
```

Use `SetVoltage`, `SetCurrent` and `SetOutputEnabled` to control the supply.
Changes take effect immediately when the output is on.
Disposing an idle connection leaves the output unchanged.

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
