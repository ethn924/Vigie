using System.Runtime.InteropServices;

namespace Vigie.Collectors.Inventory;

public sealed record DisplayMode(string DeviceName, string Adapter, int Width, int Height, int RefreshHz, bool Primary, int MaxRefreshHz);

/// <summary>Current mode of every active display, through EnumDisplayDevices / EnumDisplaySettings (no rights needed).</summary>
public static partial class DisplayModes
{
    private const int EnumCurrentSettings = -1;
    private const int AttachedToDesktop = 0x1;
    private const int PrimaryDevice = 0x4;

    public static IReadOnlyList<DisplayMode> Current()
    {
        var result = new List<DisplayMode>();
        var dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref dev, 0); i++)
        {
            if ((dev.StateFlags & AttachedToDesktop) != 0)
            {
                var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                if (EnumDisplaySettingsW(dev.DeviceName, EnumCurrentSettings, ref mode))
                {
                    // Highest refresh rate the driver offers at the current resolution.
                    var max = mode.dmDisplayFrequency;
                    var any = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                    for (var m = 0; EnumDisplaySettingsW(dev.DeviceName, m, ref any); m++)
                    {
                        if (any.dmPelsWidth == mode.dmPelsWidth && any.dmPelsHeight == mode.dmPelsHeight && any.dmDisplayFrequency > max)
                        {
                            max = any.dmDisplayFrequency;
                        }

                        any = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                    }

                    result.Add(new DisplayMode(dev.DeviceName, dev.DeviceString, mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency, (dev.StateFlags & PrimaryDevice) != 0, max));
                }
            }

            dev = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

#pragma warning disable SYSLIB1054 // ByValTStr structs need the classic marshaller.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool EnumDisplayDevicesW(string? device, uint devNum, ref DisplayDevice displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DevMode devMode);
#pragma warning restore SYSLIB1054
}
