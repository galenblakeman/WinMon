using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinMon.Mcp;

if (args.Length > 0)
{
    var encoding = Console.OutputEncoding;
    try
    {
        if (!Console.IsOutputRedirected) Console.OutputEncoding = new UTF8Encoding(false);
        if (args[0] == "--installer-registration")
        {
            Environment.ExitCode =
                await McpCommandLine.RunAsync(args, RunInstallerRegistration, Console.Out, Console.Error);
        }
        else
        {
            using var cancellation = new CancellationTokenSource();
            var handlerLock = new Lock();
            var commandFinished = false;
            ConsoleCancelEventHandler handler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                lock (handlerLock)
                {
                    if (!commandFinished) cancellation.Cancel();
                }
            };
            Console.CancelKeyPress += handler;
            try
            {
                Environment.ExitCode = await McpCommandLine.RunAsync(args, RunInstallerRegistration, Console.Out,
                    Console.Error,
                    cancellationToken: cancellation.Token);
            }
            finally
            {
                Console.CancelKeyPress -= handler;
                // A console signal may have already captured the handler.
                lock (handlerLock)
                {
                    commandFinished = true;
                }
            }
        }
    }
    finally
    {
        if (!Console.IsOutputRedirected) Console.OutputEncoding = encoding;
    }

    return;
}

// Native collectors trace exceptions containing OS metadata; never forward these to an agent.
Trace.Listeners.Clear();
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    DisableDefaults = true
});
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var samplingOwner = new SamplingOwner();
var diagnosticTools = new DiagnosticTools(samplingOwner.Runtime, approveSensitive: LocalMcpApproval.Prompt);
builder.Services.AddSingleton(samplingOwner);
builder.Services.AddSingleton(diagnosticTools);
builder.Services.AddHostedService(services => services.GetRequiredService<SamplingOwner>());
builder.Services.AddMcpServer().WithStdioServerTransport().WithTools(diagnosticTools);
await builder.Build().RunAsync();

static InstallerRegistrationExitCode RunInstallerRegistration(string[] args)
{
    if (args.Length is not (4 or 5) || args[2] != "--install-path")
        return InstallerRegistrationExitCode.InvalidArguments;
    var client = args[1];
    var unregister = args.Length == 5 && args[4] == "--unregister";
    if (args.Length == 5 && !unregister) return InstallerRegistrationExitCode.InvalidArguments;
    // Inno Setup reads the output as UTF-8, and a reported CLI path can contain any user name.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var registration = new InstallerRegistration();
    return unregister
        ? registration.Unregister(client, args[3], Console.Error)
        : registration.Register(client, args[3], Console.Error);
}
