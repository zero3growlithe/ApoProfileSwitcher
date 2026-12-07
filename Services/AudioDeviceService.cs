using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ApoProfileSwitcher.Models;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Thin Core Audio wrapper: the current default playback endpoint, plus the two endpoint properties
/// that tell the application whether a headphone jack is in use (form factor and jack sub type).
/// Polled from the UI thread, so every call is short lived and every failure degrades to "unknown".
/// </summary>
public static class AudioDeviceService
{
    private const int DeviceStateActive = 0x00000001;
    private const int DeviceStateDisabled = 0x00000002;
    private const int DeviceStateNotPresent = 0x00000004;
    private const int DeviceStateUnplugged = 0x00000008;
    private const int StorageRead = 0;
    private const int VariantTypeInteger = 3;
    private const int VariantTypeUnsignedInteger = 19;
    private const int VariantTypeString = 31;

    private static readonly PropertyKey FriendlyNameKey = new PropertyKey
    {
        FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        PropertyId = 14,
    };

    private static readonly PropertyKey FormFactorKey = new PropertyKey
    {
        FormatId = new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"),
        PropertyId = 0,
    };

    private static readonly PropertyKey JackSubTypeKey = new PropertyKey
    {
        FormatId = new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"),
        PropertyId = 8,
    };

    /// <summary>The endpoint Windows currently uses for sound (the "Default Device" of the tray flyout).</summary>
    public static AudioDeviceInfo? GetDefaultOutputDevice()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator == null)
            {
                return null;
            }
            int result = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out device);
            if (result != 0 || device == null)
            {
                return null;
            }
            return ReadDevice(device, true);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ReleaseComObject(device);
            ReleaseComObject(enumerator);
        }
    }

    /// <summary>Every playback endpoint known to Windows, for the settings device list.</summary>
    public static List<AudioDeviceInfo> EnumerateOutputDevices()
    {
        List<AudioDeviceInfo> devices = new List<AudioDeviceInfo>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator == null)
            {
                return devices;
            }

            int stateMask = DeviceStateActive | DeviceStateDisabled | DeviceStateNotPresent | DeviceStateUnplugged;
            int result = enumerator.EnumAudioEndpoints(EDataFlow.Render, stateMask, out collection);
            if (result != 0 || collection == null)
            {
                return devices;
            }

            int count;
            if (collection.GetCount(out count) != 0)
            {
                return devices;
            }

            for (int index = 0; index < count; index++)
            {
                IMMDevice? device = null;
                try
                {
                    if (collection.Item(index, out device) != 0 || device == null)
                    {
                        continue;
                    }
                    AudioDeviceInfo? info = ReadDevice(device, false);
                    if (info != null)
                    {
                        devices.Add(info);
                    }
                }
                catch (Exception)
                {
                    // one unreadable endpoint must not hide the rest
                }
                finally
                {
                    ReleaseComObject(device);
                }
            }
        }
        catch (Exception)
        {
            return devices;
        }
        finally
        {
            ReleaseComObject(collection);
            ReleaseComObject(enumerator);
        }

        AudioDeviceInfo? defaultDevice = GetDefaultOutputDevice();
        string defaultDeviceId = defaultDevice == null ? string.Empty : defaultDevice.DeviceId;
        foreach (AudioDeviceInfo device in devices)
        {
            device.IsDefaultOutput = string.Equals(device.DeviceId, defaultDeviceId, StringComparison.OrdinalIgnoreCase);
        }

        devices.Sort(CompareDevices);
        return devices;
    }

    private static int CompareDevices(AudioDeviceInfo first, AudioDeviceInfo second)
    {
        if (first.IsDefaultOutput != second.IsDefaultOutput)
        {
            return first.IsDefaultOutput ? -1 : 1;
        }
        return string.Compare(first.DisplayName, second.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static AudioDeviceInfo? ReadDevice(IMMDevice device, bool isDefaultOutput)
    {
        string deviceId;
        if (device.GetId(out deviceId) != 0 || string.IsNullOrEmpty(deviceId))
        {
            return null;
        }

        string friendlyName = string.Empty;
        int formFactor = -1;
        string jackSubType = string.Empty;
        IPropertyStore? propertyStore = null;

        try
        {
            if (device.OpenPropertyStore(StorageRead, out propertyStore) == 0 && propertyStore != null)
            {
                friendlyName = ReadStringProperty(propertyStore, FriendlyNameKey) ?? string.Empty;
                formFactor = ReadIntegerProperty(propertyStore, FormFactorKey, -1);
                jackSubType = ReadStringProperty(propertyStore, JackSubTypeKey) ?? string.Empty;
            }
        }
        catch (Exception)
        {
            // properties are a nice-to-have: the device id alone still drives switching
        }
        finally
        {
            ReleaseComObject(propertyStore);
        }

        AudioDeviceInfo info = new AudioDeviceInfo();
        info.DeviceId = deviceId;
        info.FriendlyName = friendlyName;
        info.FormFactor = formFactor;
        info.JackSubType = jackSubType;
        info.IsDefaultOutput = isDefaultOutput;
        return info;
    }

    private static string? ReadStringProperty(IPropertyStore propertyStore, PropertyKey key)
    {
        PropVariant value = new PropVariant();
        if (propertyStore.GetValue(ref key, out value) != 0)
        {
            return null;
        }
        try
        {
            if (value.VariantType != VariantTypeString || value.PrimaryValue == IntPtr.Zero)
            {
                return null;
            }
            return Marshal.PtrToStringUni(value.PrimaryValue);
        }
        finally
        {
            ClearPropVariant(ref value);
        }
    }

    private static int ReadIntegerProperty(IPropertyStore propertyStore, PropertyKey key, int fallback)
    {
        PropVariant value = new PropVariant();
        if (propertyStore.GetValue(ref key, out value) != 0)
        {
            return fallback;
        }
        try
        {
            if (value.VariantType != VariantTypeUnsignedInteger && value.VariantType != VariantTypeInteger)
            {
                return fallback;
            }
            return unchecked((int)value.PrimaryValue.ToInt64());
        }
        finally
        {
            ClearPropVariant(ref value);
        }
    }

    private static void ClearPropVariant(ref PropVariant value)
    {
        try
        {
            PropVariantClear(ref value);
        }
        catch (Exception)
        {
            // freeing a COM value cannot be allowed to break the poll loop
        }
    }

    private static IMMDeviceEnumerator? CreateEnumerator()
    {
        try
        {
            object instance = new MMDeviceEnumeratorComObject();
            return instance as IMMDeviceEnumerator;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void ReleaseComObject(object? instance)
    {
        if (instance == null)
        {
            return;
        }
        try
        {
            if (Marshal.IsComObject(instance))
            {
                Marshal.ReleaseComObject(instance);
            }
        }
        catch (Exception)
        {
            // releasing is best effort at shutdown
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant propVariant);

    // ── COM interop, declared in vtable order ──

    internal enum EDataFlow
    {
        Render = 0,
        Capture = 1,
        All = 2,
    }

    internal enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PropertyKey
    {
        public Guid FormatId;
        public int PropertyId;
    }

    /// <summary>
    /// PROPVARIANT: two DWORDs of type information followed by the value union. 24 bytes covers
    /// every union member Windows writes for the endpoint properties read here.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort VariantType;
        public ushort ReservedFirst;
        public ushort ReservedSecond;
        public ushort ReservedThird;
        public IntPtr PrimaryValue;
        public IntPtr SecondaryValue;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, int deviceStateMask, out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr notificationClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr notificationClient);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out int deviceCount);

        [PreserveSig]
        int Item(int deviceIndex, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid interfaceId, int classContext, IntPtr activationParameters, out IntPtr interfacePointer);

        [PreserveSig]
        int OpenPropertyStore(int storageAccess, out IPropertyStore properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out int state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out int propertyCount);

        [PreserveSig]
        int GetAt(int propertyIndex, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);

        [PreserveSig]
        int SetValue(ref PropertyKey key, ref PropVariant value);

        [PreserveSig]
        int Commit();
    }
}
