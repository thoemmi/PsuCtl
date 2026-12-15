using System.Globalization;
using System.IO.Ports;
using ThomasFreudenberg.PsuCtl;
using ThomasFreudenberg.PsuCtl.Cli;

// Keep help and diagnostics in English while respecting the user's number format.
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
return PowerSupplyCli.Run(args, CliOutput.Create(Console.Out), CliOutput.Create(Console.Error),
    SerialPort.GetPortNames, Dc310s.Open);
