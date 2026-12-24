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

`PlayWaveformAsync` enables the output and plays a sequence of voltage,
current limit and duration steps. The host times each step.

```csharp
await supply.PlayWaveformAsync([
    new(1m, 0.1m, TimeSpan.FromSeconds(5)),
    new(2m, 0.1m, TimeSpan.FromSeconds(5))
]);
```

By default the output switches off after the last step. Pass
`keepOutputOn: true` to keep it on after a successful run. Cancel with
`cancellationToken` and await the task to let the library verify shutdown.
Canceling, disposing during playback or encountering a playback error always
triggers a shutdown attempt. If verification fails, check the output on the device.

See the [project README](https://github.com/thoemmi/PsuCtl#net-library) for
port discovery, supported ranges and error handling.
