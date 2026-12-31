using System.CommandLine;

RootCommand root = new("Command-line tools of ExitPilot. No commands yet.");
return root.Parse(args).Invoke();
