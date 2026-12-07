using System;
using System.Collections.Generic;

namespace ApoProfileSwitcher.Models;

public sealed class AudioDeviceInfo
{
    public string DeviceId { get; set; } = string.Empty;

    public string FriendlyName { get; set; } = string.Empty;

    public int FormFactor { get; set; } = -1;

    public string JackSubType { get; set; } = string.Empty;

    public bool IsDefaultOutput { get; set; }

    public string FormFactorName
    {
        get { return DescribeFormFactor(FormFactor); }
    }

    public string DisplayName
    {
        get
        {
            if (string.IsNullOrEmpty(FriendlyName))
            {
                return DeviceId;
            }
            return FriendlyName;
        }
    }

    public static string DescribeFormFactor(int formFactor)
    {
        switch (formFactor)
        {
            case 0: return "RemoteNetworkDevice";
            case 1: return "Speakers";
            case 2: return "LineLevel";
            case 3: return "Headphones";
            case 4: return "Microphone";
            case 5: return "Headset";
            case 6: return "Handset";
            case 7: return "DigitalPassthrough";
            case 8: return "SPDIF";
            case 9: return "HDMI";
            case 10: return "UnknownDigital";
            case 11: return "Unknown";
            default: return "not reported";
        }
    }
}

public sealed class ProfileDefinition
{
    public string Name { get; set; } = string.Empty;

    public string FilePath { get; set; } = string.Empty;

    public string HotkeyLabel { get; set; } = string.Empty;

    public string NormalizedContent { get; set; } = string.Empty;
}

public sealed class ObservedState
{
    public AudioDeviceInfo? Device { get; set; }

    public bool HeadphonesConnected { get; set; }

    public string ContextKey { get; set; } = string.Empty;

    public string JackReason { get; set; } = string.Empty;

    public string DeviceDisplayName
    {
        get
        {
            if (Device == null)
            {
                return "no output device";
            }
            return Device.DisplayName;
        }
    }

    public string JackLabel
    {
        get { return HeadphonesConnected ? "Headphones" : "Speakers"; }
    }
}

public sealed class JackEvaluation
{
    public bool IsHeadphones { get; set; }

    public string Reason { get; set; } = string.Empty;
}
