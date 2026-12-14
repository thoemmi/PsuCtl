using System.Globalization;
using System.IO.Ports;
using ThomasFreudenberg.PsuCtl;
using ThomasFreudenberg.PsuCtl.Cli;

// Keep help and diagnostics in English while respecting the user's number format.
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
return PowerSupplyCli.Run(args, Console.Out, Console.Error, SerialPort.GetPortNames, Dc310s.Open);
