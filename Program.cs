using CZoneSwitchingEmulator;
using EmulatorApp = CZoneSwitchingEmulator.CZoneSwitchingEmulator;

try
{
    var runtimeOptions = new EmulatorRuntimeOptions
    {
        Debug = args.Any(arg => string.Equals(arg, "--debug", StringComparison.OrdinalIgnoreCase))
    };
    var config = EmulatorConfig.Load("appsettings.json");
    using var bus = new PcanBus(config.Channel, config.Bitrate);
    using var emulator = new EmulatorApp(bus, config, runtimeOptions);

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, args) =>
    {
        args.Cancel = true;
        cts.Cancel();
    };

    Console.WriteLine($"Starting {nameof(EmulatorApp)} on channel {config.Channel} at {config.Bitrate}.");
    if (runtimeOptions.Debug)
    {
        Console.WriteLine("Debug logging enabled.");
    }

    Console.WriteLine("Press Ctrl+C to stop.");

    await emulator.RunAsync(cts.Token);
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}
