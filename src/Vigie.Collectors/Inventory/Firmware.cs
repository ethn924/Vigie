using System.Runtime.InteropServices;

namespace Vigie.Collectors.Inventory;

public static partial class Firmware
{
    /// <summary>"UEFI", "BIOS hérité" or null, from the kernel32 GetFirmwareType API.</summary>
    public static string? Type() => GetFirmwareType(out var t) ? t switch
    {
        1 => "BIOS hérité",
        2 => "UEFI",
        _ => null,
    } : null;

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFirmwareType(out int firmwareType);
}
