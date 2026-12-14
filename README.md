# PsuCtl

PsuCtl is a .NET library and command-line tool for programmable bench power supplies.
The library communicates with the Kiprim DC310S over USB serial.

## Read a DC310S

Connect the rear USB port and pass the serial port name to your application,
for example `/dev/cu.usbserial-21120` on macOS, `COM3` on Windows or
`/dev/ttyUSB0` on Linux. Use `System.IO.Ports.SerialPort.GetPortNames()`
to list ports. This example leaves the output and setpoints unchanged.

```csharp
using ThomasFreudenberg.PsuCtl;

using var supply = Dc310s.Open(args[0]);
var settings = supply.ReadSettings();
var measured = supply.ReadMeasurements();
Console.WriteLine($"{supply.Identity.Model} ({supply.Identity.Firmware})");
Console.WriteLine($"Output enabled: {supply.ReadOutputEnabled()}");
Console.WriteLine($"Set: {settings.VoltageSetpoint} V, {settings.CurrentSetpoint} A");
Console.WriteLine($"Measured: {measured.Volts} V, {measured.Amps} A, {measured.Watts} W");
```

`Open` checks the manufacturer and model with `*IDN?`. Measurements are read
sequentially. `ReadSettings()` also returns the overvoltage and overcurrent
protection thresholds.

## Control the output

- `SetVoltage(decimal volts)` accepts 0 to 30 V in steps of 0.01 V.
- `SetCurrent(decimal amps)` accepts 0 to 10 A in steps of 0.001 A.
- `SetOutputEnabled(bool enabled)` switches the output on or off.

Each write reads back the setting. Changes take effect immediately when the
output is on. **Disposing the connection leaves the output unchanged.**
If a write fails, the device may already have applied it. Check the output
at the device before proceeding. Reopen the connection after a communication
error or timeout.

## Build and run

Use the .NET 11 SDK and a full Git clone. GitVersion derives release versions
from tags such as `v0.1-preview.1` and `v0.1`. The next commit on `main` after
`v0.1` starts `0.2-preview.1`. NuGet packages keep the patch component at zero
(`0.2.0-preview.1`).

```sh
dotnet build
dotnet test
dotnet run --project src/ThomasFreudenberg.PsuCtl.Cli -- --help
```

The library targets .NET 10. The CLI currently provides `--help` and `--version`.
To build a native executable for your platform, install the
[Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
and run the following command.

```sh
dotnet publish src/ThomasFreudenberg.PsuCtl.Cli -c Release
```

On macOS, if the Homebrew .NET SDK cannot find OpenSSL during linking, run
`export LIBRARY_PATH="$(brew --prefix)/lib${LIBRARY_PATH:+:$LIBRARY_PATH}"` before publishing.

## Contributing

You can contribute without owning a power supply. The [contributing guide][contributing]
explains how to run tests, report bugs and suggest features.
Please follow the [code of conduct][conduct] and [report security concerns privately][security].

## License

[MIT](https://github.com/thoemmi/PsuCtl/blob/main/LICENSE)

[contributing]: https://github.com/thoemmi/PsuCtl/blob/main/CONTRIBUTING.md
[conduct]: https://github.com/thoemmi/PsuCtl/blob/main/CODE_OF_CONDUCT.md
[security]: https://github.com/thoemmi/PsuCtl/blob/main/SECURITY.md
