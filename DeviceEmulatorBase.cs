namespace CZoneSwitchingEmulator;

public abstract class DeviceEmulatorBase : IDisposable
{
    private readonly List<CancellationTokenSource> _scheduleTokens = new();
    private readonly FastPacketAssembler _fastPacketAssembler = new();
    private readonly FastPacketWriter _fastPacketWriter = new();
    private readonly object _packetLogSync = new();
    private StreamWriter? _packetLogWriter;

    protected DeviceEmulatorBase(PcanBus bus, EmulatorConfig config, EmulatorRuntimeOptions runtimeOptions)
    {
        Bus = bus;
        Config = config;
        RuntimeOptions = runtimeOptions;
    }

    protected PcanBus Bus { get; }
    protected EmulatorConfig Config { get; }
    protected EmulatorRuntimeOptions RuntimeOptions { get; }
    protected bool DebugEnabled => RuntimeOptions.Debug;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (DebugEnabled)
        {
            InitializePacketLogging();
        }

        Bus.FrameReceived += Bus_FrameReceived;
        Bus.Start();

        try
        {
            await OnStartedAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await StopSchedulesAsync().ConfigureAwait(false);
            Bus.FrameReceived -= Bus_FrameReceived;
            DisposePacketLogging();
        }
    }

    protected virtual async Task OnStartedAsync(CancellationToken cancellationToken)
    {
        var addressClaimPayload = BuildAddressClaimPayload();
        if (addressClaimPayload.Length > 0)
        {
            await SendMessageAsync(60928, 6, 0xFF, addressClaimPayload, cancellationToken).ConfigureAwait(false);
        }

        ConfigurePeriodicMessages();
    }

    protected abstract void ConfigurePeriodicMessages();
    protected abstract bool IsFastPacketPgn(uint pgn);
    protected abstract Task HandleMessageAsync(Nmea2000Message message, CancellationToken cancellationToken);
    protected virtual bool ShouldLogPgn(uint pgn) => false;
    protected virtual string PacketLogPath => Path.GetFullPath("packet-debug.log");

    protected virtual byte[] BuildAddressClaimPayload()
    {
        return new byte[] { 0xDB, 0x5B, 0xA3, 0x59, 0x18, 0x8C, 0xF0, 0xC0 };
    }

    protected void RegisterPeriodicMessage(TimeSpan interval, Func<CancellationToken, Task> action)
    {
        var cts = new CancellationTokenSource();
        _scheduleTokens.Add(cts);

        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(interval);
                while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    await action(cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Periodic message task failed: {ex}");
            }
        }, cts.Token);
    }

    protected async Task SendMessageAsync(uint pgn, byte priority, byte destinationAddress, byte[] payload, CancellationToken cancellationToken)
    {
        var canId = CanIdEncoding.Build(pgn, Config.SourceAddress, destinationAddress, priority);
        if (payload.Length <= 8)
        {
            if (!Bus.TryTransmit(new CanFrame(canId, payload, 0), out var errorMessage))
            {
                throw new InvalidOperationException(errorMessage);
            }

            LogPacket("TX", new Nmea2000Message
            {
                CanId = canId,
                Pgn = pgn,
                Priority = priority,
                SourceAddress = Config.SourceAddress,
                DestinationAddress = destinationAddress,
                Payload = payload.ToArray(),
                IsDestinationSpecific = destinationAddress != 0xFF
            });
            return;
        }

        foreach (var framePayload in _fastPacketWriter.Split(payload))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Bus.TryTransmit(new CanFrame(canId, framePayload.ToArray(), 0), out var errorMessage))
            {
                throw new InvalidOperationException(errorMessage);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(5), cancellationToken).ConfigureAwait(false);
        }

        LogPacket("TX", new Nmea2000Message
        {
            CanId = canId,
            Pgn = pgn,
            Priority = priority,
            SourceAddress = Config.SourceAddress,
            DestinationAddress = destinationAddress,
            Payload = payload.ToArray(),
            IsDestinationSpecific = destinationAddress != 0xFF
        });
    }

    protected static bool TryParseIsoRequest(ReadOnlySpan<byte> payload, out uint requestedPgn)
    {
        if (payload.Length < 3)
        {
            requestedPgn = 0;
            return false;
        }

        requestedPgn = payload[0] | ((uint)payload[1] << 8) | ((uint)payload[2] << 16);
        return true;
    }

    protected void WriteDebugLine(string message)
    {
        if (DebugEnabled)
        {
            Console.WriteLine($"{DateTimeOffset.Now:O} {message}");
        }
    }

    private async void Bus_FrameReceived(CanFrame frame)
    {
        try
        {
            var message = CanIdEncoding.Parse(frame);
            if (message.SourceAddress == Config.SourceAddress)
            {
                return;
            }

            if (!IsFastPacketPgn(message.Pgn))
            {
                LogPacket("RX", message);
                await HandleMessageAsync(message, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            if (_fastPacketAssembler.TryAccept(message, out var assembledMessage) && assembledMessage != null)
            {
                LogPacket("RX", assembledMessage);
                await HandleMessageAsync(assembledMessage, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
    }

    private Task StopSchedulesAsync()
    {
        foreach (var cts in _scheduleTokens)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _scheduleTokens.Clear();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        StopSchedulesAsync().GetAwaiter().GetResult();
        DisposePacketLogging();
    }

    private void InitializePacketLogging()
    {
        var path = PacketLogPath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _packetLogWriter = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true
        };
    }

    private void DisposePacketLogging()
    {
        lock (_packetLogSync)
        {
            _packetLogWriter?.Dispose();
            _packetLogWriter = null;
        }
    }

    private void LogPacket(string direction, Nmea2000Message message)
    {
        if (!DebugEnabled || !ShouldLogPgn(message.Pgn))
        {
            return;
        }

        var payloadHex = BitConverter.ToString(message.Payload).Replace("-", " ");
        var line = $"{DateTimeOffset.UtcNow:O} {direction} PGN={message.Pgn} Pri={message.Priority} Src={message.SourceAddress} Dst={message.DestinationAddress} Len={message.Payload.Length} Data={payloadHex}";

        lock (_packetLogSync)
        {
            _packetLogWriter?.WriteLine(line);
        }
    }
}
