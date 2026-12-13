# Contributing to PsuCtl

[Open an issue](https://github.com/thoemmi/PsuCtl/issues/new/choose) to report
a bug or suggest a feature. Please report [security concerns](SECURITY.md)
privately and follow the [code of conduct](CODE_OF_CONDUCT.md).

## Build and test

Use the .NET 11 SDK and a full Git clone. You can run these checks from
the repository root without a power supply.

```sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
```

## Pull requests

Branch from `main` and keep each change focused. Use English and follow
[.editorconfig](.editorconfig). Briefly explain what changed and how you tested it.
