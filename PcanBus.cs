using Peak.Can.Basic;

namespace CZoneSwitchingEmulator;

public sealed class PcanBus : IDisposable
{
    private readonly Worker _worker;
    private readonly string _channelName;
    private readonly string _bitrateName;
    private bool _started;

    public PcanBus(string channelName, string bitrateName)
    {
        _channelName = channelName;
        _bitrateName = bitrateName;
        var channel = ParseEnum<PcanChannel>(channelName, nameof(channelName));
        var bitrate = ParseEnum<Bitrate>(bitrateName, nameof(bitrateName));
        _worker = new Worker(channel, bitrate);
    }

    public event Action<CanFrame>? FrameReceived;

    public void Start()
    {
        if (_started)
        {
            return;
        }

        try
        {
            _worker.MessageAvailable += Worker_MessageAvailable;
            _worker.Start();
            _started = true;
        }
        catch (PcanBasicException ex)
        {
            _worker.MessageAvailable -= Worker_MessageAvailable;
            throw new InvalidOperationException(
                $"Unable to start PCAN channel '{_channelName}' at bitrate '{_bitrateName}'. Verify the adapter is connected and the configured channel/bitrate are correct. {ex.Message}",
                ex);
        }
    }

    public bool TryTransmit(CanFrame frame, out string? errorMessage)
    {
        var message = new PcanMessage(
            frame.CanId,
            MessageType.Extended,
            (byte)frame.Payload.Length,
            frame.Payload.ToArray(),
            false);

        if (_worker.Transmit(message, out var error))
        {
            errorMessage = null;
            return true;
        }

        errorMessage = error.ToString();
        return false;
    }

    private void Worker_MessageAvailable(object? sender, MessageAvailableEventArgs e)
    {
        while (_worker.Dequeue(out var message, out var timestamp))
        {
            var payload = new byte[message.Length];
            for (var i = 0; i < message.Length; i++)
            {
                payload[i] = message.Data[i];
            }

            FrameReceived?.Invoke(new CanFrame(message.ID, payload, timestamp));
        }
    }

    public void Dispose()
    {
        if (_started)
        {
            _worker.MessageAvailable -= Worker_MessageAvailable;
            _worker.Stop();
            _started = false;
        }
    }

    private static TEnum ParseEnum<TEnum>(string value, string settingName) where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        throw new InvalidOperationException($"Invalid PCAN {settingName} '{value}'. Check appsettings.json.");
    }
}
