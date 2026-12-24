# <img src="assets/psuctl.svg" width="64" height="64" align="middle" alt=""> PsuCtl

PsuCtl is a .NET library and command-line tool for programmable bench power supplies.
Both communicate with the Kiprim DC310S over USB serial.

## Command line

### WinGet (Windows)

Once the first stable release is available in the WinGet catalog, install
or update `psuctl` on x64 and ARM64 with these commands.

```powershell
winget install --id ThomasFreudenberg.PsuCtl --exact
psuctl --version
winget upgrade --id ThomasFreudenberg.PsuCtl --exact
```

### Homebrew (macOS and Linux)

The [Homebrew tap](https://github.com/thoemmi/homebrew-tap) provides
prebuilt packages (bottles) for Apple silicon, Intel Macs, Linux ARM64 and
Linux x64. Bottles run without the .NET SDK.

For stable releases, use `psuctl`.

```sh
brew install thoemmi/tap/psuctl
psuctl --version
brew upgrade psuctl
```

To try public previews, install `psuctl-preview`. It also receives every
stable release. Both commands can be installed side by side.

```sh
brew install thoemmi/tap/psuctl-preview
psuctl-preview --version
brew upgrade psuctl-preview
```

Each command becomes available with its first release. Use `psuctl-preview`
in place of `psuctl` in the examples below to run the preview channel.

### Prebuilt archives

Download the archive for your system from [GitHub Releases](https://github.com/thoemmi/PsuCtl/releases).
The native CLI runs without a separate .NET installation.

On macOS, we recommend [Homebrew](#homebrew-macos-and-linux). Gatekeeper
may block the downloaded `psuctl` executable because it lacks a Developer ID
signature and Apple notarization.

| Platform | x64 | ARM64 |
| --- | --- | --- |
| Windows | `win-x64.zip` | `win-arm64.zip` |
| macOS | `osx-x64.tar.gz` (Intel) | `osx-arm64.tar.gz` (Apple silicon) |
| Linux (glibc and ICU) | `linux-x64.tar.gz` | `linux-arm64.tar.gz` |

Each filename starts with the tool and release tag, for example
`psuctl-v0.1-linux-arm64.tar.gz`.

Extract the archive into its own directory and add that directory to your
`PATH`. Keep `libSystem.IO.Ports.Native.dylib` (macOS) or
`libSystem.IO.Ports.Native.so` (Linux) next to `psuctl`.
Run `psuctl --version` to check the installation.

### Usage

Connect the rear USB port and run `psuctl ports`. This lists serial ports
without opening them. On macOS it shows only `/dev/cu.*` names. Replace
`COM3` below with your port, such as `/dev/cu.usbserial-21120` on macOS or
`/dev/ttyUSB0` on Linux.

```sh
psuctl ports
psuctl status COM3
psuctl measure COM3
```

`status` shows the device identity, output state, setpoints, measured values
and protection limits. `measure` reads voltage, current and power once.
Both commands leave the output and setpoints unchanged.

On a color terminal, `status` shows readings, setpoints and protection
limits side by side. The same colors identify voltage, current and power
in `measure`. Set `NO_COLOR=1` for plain text. Redirected streams, terminals
narrower than 60 columns and terminals without ANSI or Unicode support
use plain text automatically. `ports` always prints one port per line.

| Command | Effect |
| --- | --- |
| `psuctl set-voltage COM3 3.30` | Set the voltage to 3.30 V |
| `psuctl set-current COM3 0.125` | Set the current limit to 125 mA |
| `psuctl output COM3 on` | Enable the output with the existing setpoints |
| `psuctl output COM3 off` | Disable the output |

Use your system's decimal separator, for example `3,30` on a German system.
Omit thousands separators. **Changes take effect immediately when the output
is on.** Each command verifies the write by reading the setting back.
If verification fails, check the device before retrying.

Run `psuctl --help` or `psuctl set-voltage --help` for details. The CLI
returns `0` on success, `1` for device or communication errors and `2` for
invalid arguments. Diagnostics go to standard error.

## .NET library

Install the library in a .NET 10 or later project. Add `--prerelease` to
include preview versions.

```sh
dotnet package add ThomasFreudenberg.PsuCtl
```

Use `System.IO.Ports.SerialPort.GetPortNames()` to list ports. Pass the
selected port name to `Dc310s.Open`.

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

### Control the output

- `SetVoltage(decimal volts)` accepts 0 to 30 V in steps of 0.01 V.
- `SetCurrent(decimal amps)` accepts 0 to 10 A in steps of 0.001 A.
- `SetOutputEnabled(bool enabled)` switches the output on or off.

Each write reads back the setting. Changes take effect immediately when the
output is on. Disposing an idle connection leaves the output unchanged.
If a write fails, the device may already have applied it. Check the output
at the device before proceeding. Reopen the connection after a communication
error or timeout.

### Play a waveform

Each step specifies volts, a current limit in amperes and a hold time.
**Starting playback enables the output.** This example uses the open connection
from above and returns to 1 V before switching the output off.

```csharp
WaveformStep[] steps =
[
    new(1m, 0.1m, TimeSpan.FromSeconds(5)),
    new(2m, 0.1m, TimeSpan.FromSeconds(5)),
    new(1m, 0.1m, TimeSpan.FromSeconds(5))
];

using var stop = new CancellationTokenSource();
await supply.PlayWaveformAsync(steps, cancellationToken: stop.Token);
```

The library checks all steps against the device ranges and protection limits
before changing the output. It configures the first step with the output off.
The host times each hold after verifying the settings, so serial communication
adds to the total playback time. You can read measurements during a hold.

Pass `keepOutputOn: true` to leave the last step active after successful
playback. Both modes retain the final setpoints. To stop early, call
`stop.Cancel()` and await the playback task. Cancellation, disposal and
playback errors trigger a shutdown attempt even with `keepOutputOn: true`.
If shutdown cannot be confirmed, check the output on the device.

## Build and run

Use the .NET 11 SDK and a full Git clone. GitVersion derives versions from
tags and commit history. A new tag such as `v0.1` automatically publishes
`0.1.0` to NuGet and attaches the native CLI archives to the GitHub release.
The next commit on `main` builds `0.2.0-preview.1`. Run **Publish release**
manually from `main` to create a preview. While the repository is private,
the workflow stages the NuGet package and creates a draft GitHub release
with the CLI archives. In a public repository it publishes both directly.

```sh
dotnet build
dotnet test
dotnet run --project src/ThomasFreudenberg.PsuCtl.Cli -- --help
dotnet run --project src/ThomasFreudenberg.PsuCtl.Cli -- ports
```

The library targets .NET 10 and the CLI targets .NET 11.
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

PsuCtl is licensed under the [MIT License](https://github.com/thoemmi/PsuCtl/blob/main/LICENSE).
See the [third-party notices](THIRD-PARTY-NOTICES.txt) for software included in the native CLI.

[contributing]: https://github.com/thoemmi/PsuCtl/blob/main/CONTRIBUTING.md
[conduct]: https://github.com/thoemmi/PsuCtl/blob/main/CODE_OF_CONDUCT.md
[security]: https://github.com/thoemmi/PsuCtl/blob/main/SECURITY.md
