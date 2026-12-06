using System;
using MonCore.Headless;
using MonCore.Mcp;
using MonCore.Monitoring;
using MonCore.Terminal;

Console.WriteLine($"{typeof(HeadlessRuntime).Assembly.GetName().Version} {typeof(TerminalTable).Assembly.GetName().Version} {typeof(McpResponseBudget).Assembly.GetName().Version} {ProcessIdentityPolicy.ExactPaths.Id}");
