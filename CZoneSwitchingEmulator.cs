using System.Text;

namespace CZoneSwitchingEmulator;

public sealed class CZoneSwitchingEmulator : DeviceEmulatorBase
{
    private const byte CzoneManufacturerCodeLow = 0x27;
    private const byte CzoneManufacturerCodeHigh = 0x99;
    private const uint PgnCircuitStateBroadcast = 65280;
    private const uint PgnCircuitStateBitmap = 65284;
    private const uint PgnSwitchBankStatus = 127501;
    private const uint PgnSwitchBankControl = 127502;
    private const uint PgnStatusExtendedMessage = 130817;
    private const uint PgnIsoRequest = 59904;
    private const uint PgnIsoAddressClaim = 60928;
    private const uint PgnAddressedStandardizedSingleFrame = 59392;
    private const uint PgnProductInformation = 126996;
    private const uint PgnConfigurationInformation = 126998;
    private const uint PgnPgnList = 126464;

    private const byte FirstCircuitId = 0x0D;
    private const byte SwitchBankInstance = 0x17;
    private const byte CircuitStateType = 0x0F;
    private const byte CommandOn = 0xF1;
    private const byte CommandOff = 0xF2;
    private const byte CircuitStateQueryCode = 0xC8;
    private const byte CircuitStateQueryScope = 0x10;
    private const int SupportedSwitchCount = 6;
    private const int StatusBitsPerSwitch = 2;
    private const int SwitchesPerStatusByte = 4;
    private const int AnalogBaseOffset = 4;
    private const int AnalogStride = 3;
    private const byte ExtendedStatusPage = 0x01;
    private const byte ExtendedStatusPositiveValueFlag = 0x04;

    private static readonly byte[] ObservedTrafficPgn65284SamplePayload = { 0x27, 0x99, 0xFF, 0x0F, 0x00, 0x00, 0x00, 0x00 };
    private static readonly byte[] ObservedTrafficPgn127501SamplePayload = { 0x17, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
    private static readonly byte[] ObservedTrafficPgn130817SamplePayload = { 0x27, 0x99, 0x01, 0x18, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };

    private readonly byte _dipSwitchValue;
    private readonly bool[] _switchStates = new bool[SupportedSwitchCount];

    public CZoneSwitchingEmulator(PcanBus bus, EmulatorConfig config, EmulatorRuntimeOptions runtimeOptions) : base(bus, config, runtimeOptions)
    {
        _dipSwitchValue = config.GetDipSwitchValue();
    }

    protected override void ConfigurePeriodicMessages()
    {
        RegisterPeriodicMessage(TimeSpan.FromMilliseconds(1996.163), ct => SendPgn65284Async(0xFF, ct));
        RegisterPeriodicMessage(TimeSpan.FromMilliseconds(1996.011), ct => SendPgn127501Async(0xFF, ct));
        RegisterPeriodicMessage(TimeSpan.FromMilliseconds(1498.932), ct => SendPgn130817Async(0xFF, ct));
    }

    protected override bool IsFastPacketPgn(uint pgn)
    {
        return pgn switch
        {
            126996 => true,
            PgnPgnList => true,
            PgnConfigurationInformation => true,
            PgnStatusExtendedMessage => true,
            _ => false
        };
    }

    protected override bool ShouldLogPgn(uint pgn)
    {
        return pgn switch
        {
            PgnIsoRequest => true,
            PgnIsoAddressClaim => true,
            PgnAddressedStandardizedSingleFrame => true,
            PgnProductInformation => true,
            PgnPgnList => true,
            PgnConfigurationInformation => true,
            PgnCircuitStateBroadcast => true,
            PgnCircuitStateBitmap => true,
            PgnSwitchBankStatus => true,
            PgnSwitchBankControl => true,
            PgnStatusExtendedMessage => true,
            _ => false
        };
    }

    protected override async Task HandleMessageAsync(Nmea2000Message message, CancellationToken cancellationToken)
    {
        switch (message.Pgn)
        {
            case 59904:
                await OnPgn59904ReceivedAsync(message, cancellationToken).ConfigureAwait(false);
                break;
            case PgnCircuitStateBroadcast:
                await OnPgn65280ReceivedAsync(message, cancellationToken).ConfigureAwait(false);
                break;
            case PgnCircuitStateBitmap:
                await OnPgn65284ReceivedAsync(message, cancellationToken).ConfigureAwait(false);
                break;
            default:
                break;
        }
    }

    private async Task OnPgn59904ReceivedAsync(Nmea2000Message message, CancellationToken cancellationToken)
    {
        if (message.IsDestinationSpecific &&
            message.DestinationAddress != Config.SourceAddress)
        {
            return;
        }

        // ISO Request
        // Observed 6 time(s) from source(s): 15.
        // Sample payload: 00 EE 00
        if (TryParseIsoRequest(message.Payload, out var requestedPgn))
        {
            WriteDebugLine($"ISO Request from {message.SourceAddress} for PGN {requestedPgn}.");

            if (requestedPgn == PgnIsoAddressClaim)
            {
                await SendPgn60928Async(message.SourceAddress, cancellationToken).ConfigureAwait(false);
                WriteDebugLine($"Replied with PGN {PgnIsoAddressClaim} to {message.SourceAddress}.");
                return;
            }

            if (requestedPgn == PgnProductInformation)
            {
                await SendPgn126996Async(message.SourceAddress, cancellationToken).ConfigureAwait(false);
                WriteDebugLine($"Replied with PGN {PgnProductInformation} to {message.SourceAddress}.");
                return;
            }

            if (requestedPgn == PgnPgnList)
            {
                await SendPgn126464Async(message.SourceAddress, cancellationToken).ConfigureAwait(false);
                WriteDebugLine($"Replied with PGN {PgnPgnList} to {message.SourceAddress}.");
                return;
            }

            if (requestedPgn == PgnConfigurationInformation)
            {
                await SendPgn126998Async(message.SourceAddress, cancellationToken).ConfigureAwait(false);
                WriteDebugLine($"Replied with PGN {PgnConfigurationInformation} to {message.SourceAddress}.");
                return;
            }
        }
    }

    private async Task OnPgn65280ReceivedAsync(Nmea2000Message message, CancellationToken cancellationToken)
    {
        if (!TryParseCircuitStateCommand(message.Payload, out var circuitId, out var switchState))
        {
            return;
        }

        if (!TryGetSwitchIndex(circuitId, out var switchIndex))
        {
            Console.WriteLine($"{DateTimeOffset.Now:O} Ignored unsupported CZone switch command for circuit 0x{circuitId:X2}.");
            return;
        }

        var previousState = _switchStates[switchIndex];
        _switchStates[switchIndex] = switchState;
        Console.WriteLine($"{DateTimeOffset.Now:O} Switch {switchIndex + 1} circuit 0x{circuitId:X2} {(switchState ? "ON" : "OFF")} (previous {(previousState ? "ON" : "OFF")}). States: {FormatSwitchStates()}");

        await SendPgn127501Async(0xFF, cancellationToken).ConfigureAwait(false);
        await SendPgn127502Async(0xFF, circuitId, switchState, cancellationToken).ConfigureAwait(false);
        await SendPgn65284Async(0xFF, cancellationToken).ConfigureAwait(false);
        await SendPgn130817Async(0xFF, cancellationToken).ConfigureAwait(false);
    }

    private async Task OnPgn65284ReceivedAsync(Nmea2000Message message, CancellationToken cancellationToken)
    {
        if (!IsCircuitStateQuery(message.Payload))
        {
            return;
        }

        await SendPgn65284Async(0xFF, cancellationToken).ConfigureAwait(false);
        await SendPgn127501Async(0xFF, cancellationToken).ConfigureAwait(false);
        await SendPgn130817Async(0xFF, cancellationToken).ConfigureAwait(false);
    }

    private static bool TryParseCircuitStateCommand(ReadOnlySpan<byte> payload, out byte circuitId, out bool switchState)
    {
        circuitId = 0;
        switchState = false;

        if (payload.Length < 8)
        {
            return false;
        }

        if (payload[0] != CzoneManufacturerCodeLow || payload[1] != CzoneManufacturerCodeHigh)
        {
            return false;
        }

        circuitId = payload[2];
        switchState = payload[6] switch
        {
            CommandOn => true,
            CommandOff => false,
            _ => false
        };

        return payload[6] is CommandOn or CommandOff;
    }

    private static bool IsCircuitStateQuery(ReadOnlySpan<byte> payload)
    {
        return payload.Length >= 4 &&
               payload[0] == CzoneManufacturerCodeLow &&
               payload[1] == CzoneManufacturerCodeHigh &&
               payload[2] == CircuitStateQueryCode &&
               payload[3] == CircuitStateQueryScope;
    }

    public Task SendPgn59392Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // 0xE800-0xEE00: Standardized single-frame addressed
        // Observed 4 time(s) to destination(s): 15.
        // Average observed interval: 1666.336 ms.
        return SendMessageAsync(PgnAddressedStandardizedSingleFrame, 6, destinationAddress, BuildPgn59392Payload(), cancellationToken);
    }

    private byte[] BuildPgn59392Payload()
    {
        // Sample payload from the capture. Replace this with a typed serializer when you implement PGN 59392.
        return new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0x1F, 0xFF, 0x01 };
    }

    public Task SendPgn60928Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // ISO Address Claim
        // Observed 1 time(s) to destination(s): 255.
        return SendMessageAsync(60928, 6, destinationAddress, BuildPgn60928Payload(), cancellationToken);
    }

    private byte[] BuildPgn60928Payload()
    {
        // Sample payload from the capture. Replace this with a typed serializer when you implement PGN 60928.
        return new byte[] { 0xDB, 0x5B, 0xA3, 0x59, 0x18, 0x8C, 0xF0, 0xC0 };
    }

    public Task SendPgn65284Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // CZone: Circuit State Bitmap
        // Observed 17 time(s) to destination(s): 255.
        // Average observed interval: 1996.163 ms.
        return SendMessageAsync(PgnCircuitStateBitmap, 7, destinationAddress, BuildPgn65284Payload(), cancellationToken);
    }

    private byte[] BuildPgn65284Payload()
    {
        // The original scaffold sample payload remains in ObservedTrafficPgn65284SamplePayload for side-by-side comparison.
        var payload = ObservedTrafficPgn65284SamplePayload.ToArray();
        payload[0] = CzoneManufacturerCodeLow;
        payload[1] = CzoneManufacturerCodeHigh;
        payload[2] = _dipSwitchValue;
        payload[3] = CircuitStateType;
        WriteCircuitStateBitmap(payload);
        return payload;
    }

    public Task SendPgn65290Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // Simnet: Paddle Wheel Speed Configuration
        // Observed 1 time(s) to destination(s): 255.
        return SendMessageAsync(65290, 7, destinationAddress, BuildPgn65290Payload(), cancellationToken);
    }

    private byte[] BuildPgn65290Payload()
    {
        // Sample payload from the capture. Replace this with a typed serializer when you implement PGN 65290.
        return new byte[] { CzoneManufacturerCodeLow, CzoneManufacturerCodeHigh, 0x3B, 0xB1, 0x0D, 0x00, 0x00, 0x18 };
    }

    public Task SendPgn126996Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // Product Information
        // Observed 1 time(s) to destination(s): 255.
        return SendMessageAsync(126996, 6, destinationAddress, BuildPgn126996Payload(), cancellationToken);
    }

    public async Task SendPgn126464Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        await SendMessageAsync(PgnPgnList, 6, destinationAddress, BuildPgn126464TransmitPayload(), cancellationToken).ConfigureAwait(false);
        await SendMessageAsync(PgnPgnList, 6, destinationAddress, BuildPgn126464ReceivePayload(), cancellationToken).ConfigureAwait(false);
    }

    private byte[] BuildPgn126464TransmitPayload()
    {
        return BuildPgnListPayload(
            0x00,
            PgnAddressedStandardizedSingleFrame,
            PgnIsoAddressClaim,
            PgnPgnList,
            PgnProductInformation,
            PgnConfigurationInformation,
            PgnCircuitStateBitmap,
            65290,
            PgnSwitchBankStatus,
            PgnSwitchBankControl,
            PgnStatusExtendedMessage);
    }

    private byte[] BuildPgn126464ReceivePayload()
    {
        return BuildPgnListPayload(
            0x01,
            PgnIsoRequest,
            PgnPgnList,
            PgnConfigurationInformation,
            PgnCircuitStateBroadcast,
            PgnCircuitStateBitmap);
    }

    public Task SendPgn126998Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        return SendMessageAsync(PgnConfigurationInformation, 6, destinationAddress, BuildPgn126998Payload(), cancellationToken);
    }

    private byte[] BuildPgn126998Payload()
    {
        return BuildConfigurationInformationPayload(
            Config.ConfigurationInformationField1,
            Config.ConfigurationInformationField2,
            Config.ConfigurationInformationField3);
    }

    private byte[] BuildPgn126996Payload()
    {
        // PGN 126996 is fixed-layout product information:
        // two 16-bit values, four 32-byte ASCII fields, then certification and load equivalency.
        var payload = new byte[134];
        WriteUInt16LittleEndian(payload, 0, Config.ProductCode);
        WriteUInt16LittleEndian(payload, 2, Config.Nmea2000Version);
        WriteFixedLengthAscii(payload, 4, 32, Config.ProductModelId);
        WriteFixedLengthAscii(payload, 36, 32, Config.ProductSoftwareVersion);
        WriteFixedLengthAscii(payload, 68, 32, Config.ProductModelVersion);
        WriteFixedLengthAscii(payload, 100, 32, Config.ProductSerialCode);
        payload[132] = Config.CertificationLevel;
        payload[133] = Config.LoadEquivalency;
        return payload;
    }

    public Task SendPgn127501Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // Binary Switch Bank Status
        // Observed 17 time(s) to destination(s): 255.
        // Average observed interval: 1996.011 ms.
        return SendMessageAsync(PgnSwitchBankStatus, 3, destinationAddress, BuildPgn127501Payload(), cancellationToken);
    }

    private byte[] BuildPgn127501Payload()
    {
        // The original scaffold sample payload remains in ObservedTrafficPgn127501SamplePayload for side-by-side comparison.
        var payload = ObservedTrafficPgn127501SamplePayload.ToArray();
        payload[0] = SwitchBankInstance;

        for (var switchIndex = 0; switchIndex < SupportedSwitchCount; switchIndex++)
        {
            if (_switchStates[switchIndex])
            {
                SetTwoBitSwitchField(payload, 1 + (switchIndex / SwitchesPerStatusByte), switchIndex % SwitchesPerStatusByte, 0x01);
            }
        }

        return payload;
    }

    public Task SendPgn127502Async(byte destinationAddress, byte circuitId, bool isOn, CancellationToken cancellationToken)
    {
        return SendMessageAsync(PgnSwitchBankControl, 3, destinationAddress, BuildPgn127502Payload(circuitId, isOn), cancellationToken);
    }

    private byte[] BuildPgn127502Payload(byte circuitId, bool isOn)
    {
        var payload = new byte[8];
        payload[0] = SwitchBankInstance;
        for (var i = 1; i < payload.Length; i++)
        {
            payload[i] = 0xFF;
        }

        if (!TryGetSwitchIndex(circuitId, out var switchIndex))
        {
            return payload;
        }

        var statusByteIndex = 1 + (switchIndex / SwitchesPerStatusByte);
        var bitSlotIndex = switchIndex % SwitchesPerStatusByte;
        SetTwoBitSwitchField(payload, statusByteIndex, bitSlotIndex, isOn ? (byte)0x01 : (byte)0x00);
        return payload;
    }

    public Task SendPgn130817Async(byte destinationAddress, CancellationToken cancellationToken)
    {
        // CZone: Status Extended Message
        // Observed 8 time(s) to destination(s): 255.
        // Average observed interval: 1498.932 ms.
        return SendMessageAsync(PgnStatusExtendedMessage, 7, destinationAddress, BuildPgn130817Payload(), cancellationToken);
    }

    private byte[] BuildPgn130817Payload()
    {
        // The original scaffold sample payload remains in ObservedTrafficPgn130817SamplePayload for side-by-side comparison.
        var payload = ObservedTrafficPgn130817SamplePayload.ToArray();
        payload[0] = CzoneManufacturerCodeLow;
        payload[1] = CzoneManufacturerCodeHigh;
        payload[2] = ExtendedStatusPage;
        payload[3] = _dipSwitchValue;

        for (var switchIndex = 0; switchIndex < SupportedSwitchCount; switchIndex++)
        {
            var analogOffset = AnalogBaseOffset + (switchIndex * AnalogStride);
            if (analogOffset < payload.Length)
            {
                WriteExtendedStatusRecord(payload, analogOffset, _switchStates[switchIndex]);
            }
        }

        return payload;
    }

    private void WriteCircuitStateBitmap(byte[] payload)
    {
        payload[4] = 0x00;
        payload[5] = 0x00;
        payload[6] = 0x00;
        payload[7] = 0x00;

        for (var switchIndex = 0; switchIndex < SupportedSwitchCount; switchIndex++)
        {
            if (!_switchStates[switchIndex] || switchIndex >= 32)
            {
                continue;
            }

            var payloadByteIndex = 4 + (switchIndex / 8);
            var payloadBitIndex = switchIndex % 8;
            payload[payloadByteIndex] |= (byte)(1 << payloadBitIndex);
        }
    }

    private static void SetTwoBitSwitchField(byte[] payload, int byteIndex, int switchSlotIndex, byte fieldValue)
    {
        var shift = switchSlotIndex * StatusBitsPerSwitch;
        var mask = (byte)(0x03 << shift);
        payload[byteIndex] = (byte)((payload[byteIndex] & ~mask) | ((fieldValue & 0x03) << shift));
    }

    private static void WriteExtendedStatusRecord(byte[] payload, int recordOffset, bool isOn)
    {
        if (recordOffset + 2 >= payload.Length)
        {
            return;
        }

        // PGN 130817 is parsed as 3-byte records. The first byte is the only byte whose
        // switch-state meaning is grounded in captures; the trailing bytes are still synthetic.
        // Keep them stable and non-zero for the ON case so the MFD continues to accept the record.
        payload[recordOffset] = isOn ? (byte)0x01 : (byte)0x00;
        payload[recordOffset + 1] = isOn ? (byte)0x01 : (byte)0x00;
        payload[recordOffset + 2] = ExtendedStatusPositiveValueFlag;
    }

    private static byte[] BuildPgnListPayload(byte listType, params uint[] pgns)
    {
        var payload = new byte[1 + (pgns.Length * 3)];
        payload[0] = listType;

        for (var index = 0; index < pgns.Length; index++)
        {
            var offset = 1 + (index * 3);
            payload[offset] = (byte)(pgns[index] & 0xFF);
            payload[offset + 1] = (byte)((pgns[index] >> 8) & 0xFF);
            payload[offset + 2] = (byte)((pgns[index] >> 16) & 0xFF);
        }

        return payload;
    }

    private static byte[] BuildConfigurationInformationPayload(params string[] fields)
    {
        var payload = new List<byte>();
        foreach (var field in fields)
        {
            var valueBytes = Encoding.ASCII.GetBytes(field);
            payload.Add((byte)valueBytes.Length);
            payload.Add(0x01);
            payload.AddRange(valueBytes);
        }

        payload.Add(0xFF);
        payload.Add(0xFF);
        return payload.ToArray();
    }

    private static void WriteUInt16LittleEndian(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteFixedLengthAscii(byte[] buffer, int offset, int length, string value)
    {
        Array.Fill(buffer, (byte)0x20, offset, length);
        var encoded = Encoding.ASCII.GetBytes(value);
        var copyLength = Math.Min(length, encoded.Length);
        Array.Copy(encoded, 0, buffer, offset, copyLength);
    }

    private static bool TryGetSwitchIndex(byte circuitId, out int switchIndex)
    {
        switchIndex = circuitId - FirstCircuitId;
        return switchIndex >= 0 && switchIndex < SupportedSwitchCount;
    }

    private string FormatSwitchStates()
    {
        return string.Join(" ", Enumerable.Range(0, SupportedSwitchCount).Select(index => $"S{index + 1}={(_switchStates[index] ? "1" : "0")}"));
    }
}
