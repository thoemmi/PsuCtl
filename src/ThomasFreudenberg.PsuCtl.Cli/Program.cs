using System.CommandLine;

var root = new RootCommand("Control a programmable bench power supply.");
return root.Parse(args.Length == 0 ? ["--help"] : args).Invoke();
