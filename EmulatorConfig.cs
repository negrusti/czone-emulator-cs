using System.Text.Json;

namespace CZoneSwitchingEmulator;

public sealed class EmulatorConfig
{
    public string Channel { get; set; } = "Usb01";
    public string Bitrate { get; set; } = "Pcan250";
    public byte SourceAddress { get; set; } = 67;
    public string DipSwitch { get; set; } = "00011000";
    public ushort ProductCode { get; set; } = 0;
    public ushort Nmea2000Version { get; set; } = 0;
    public string ProductModelId { get; set; } = "DEVICE";
    public string ProductSoftwareVersion { get; set; } = "1.00";
    public string ProductModelVersion { get; set; } = "Switching Module";
    public string ProductSerialCode { get; set; } = "00000000";
    public byte CertificationLevel { get; set; } = 0;
    public byte LoadEquivalency { get; set; } = 1;
    public string ConfigurationInformationField1 { get; set; } = "Device";
    public string ConfigurationInformationField2 { get; set; } = "Switching Module";
    public string ConfigurationInformationField3 { get; set; } = "CZONE";

    public byte GetDipSwitchValue()
    {
        if (DipSwitch.Length != 8 || DipSwitch.Any(c => c is not '0' and not '1'))
        {
            throw new InvalidOperationException($"DipSwitch must be an 8-character binary string, but was '{DipSwitch}'.");
        }

        return Convert.ToByte(DipSwitch, 2);
    }

    public static EmulatorConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<EmulatorConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new EmulatorConfig();
    }
}
