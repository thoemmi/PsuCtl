# PsuCtl

PsuCtl is a .NET library and command-line tool for programmable bench power supplies.
The first planned device is the Kiprim DC310S over USB serial.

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
