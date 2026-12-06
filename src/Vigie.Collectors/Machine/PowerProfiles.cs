using System.Runtime.InteropServices;

namespace Vigie.Collectors.Machine;

public sealed record PowerScheme(Guid Id, string Name, bool Active, string? BuiltInRole);

public sealed record PowerSettingValue(string Label, uint? Ac, uint? Dc, string Unit, string? Note = null);

/// <summary>Reads power plans and their key processor settings through powrprof.dll (no rights needed).</summary>
public static partial class PowerProfiles
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    public static readonly Guid AmdRyzenBalanced = new("9897998c-92de-4669-853f-b7cd3ecb2790");

    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MinState = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid MaxState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    private static readonly Guid CoreParkingMin = new("0cc5b647-c1df-4637-891a-dec35c318583");
    private static readonly Guid SubPci = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid Aspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
    private static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid SleepAfter = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid SubDisk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    private static readonly Guid DiskOff = new("6738e2c4-e8a5-4a42-b16a-e040e769756e");

    public static string? RoleOf(Guid id) =>
        id == Balanced ? "Équilibré (Windows)" :
        id == HighPerformance ? "Performances élevées (Windows)" :
        id == PowerSaver ? "Économie d'énergie (Windows)" :
        id == Ultimate ? "Performances optimales (Windows)" :
        id == AmdRyzenBalanced ? "AMD Ryzen Balanced (ancien pilote chipset)" : null;

    public static IReadOnlyList<PowerScheme> Schemes()
    {
        var active = Active();
        var list = new List<PowerScheme>();
        for (uint i = 0; ; i++)
        {
            var size = (uint)Marshal.SizeOf<Guid>();
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, i, buffer, ref size) != 0)
                {
                    break;
                }

                var id = Marshal.PtrToStructure<Guid>(buffer);
                list.Add(new PowerScheme(id, NameOf(id) ?? id.ToString(), id == active, RoleOf(id)));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return list;
    }

    public static Guid Active()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0)
        {
            return Guid.Empty;
        }

        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public static string? NameOf(Guid scheme)
    {
        uint size = 0;
        var g = scheme;
        if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size) != 0 || size == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            return PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0 ? Marshal.PtrToStringUni(buffer) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static IReadOnlyList<PowerSettingValue> KeySettings(Guid scheme) =>
    [
        Setting(scheme, SubProcessor, MinState, "État minimal du processeur", "%", "Au repos, Windows peut descendre jusqu'à cette valeur ; 100 % empêche toute baisse de fréquence."),
        Setting(scheme, SubProcessor, MaxState, "État maximal du processeur", "%", "En dessous de 100 %, le boost est bridé."),
        Setting(scheme, SubProcessor, BoostMode, "Mode de boost du processeur", "mode", "0 = désactivé, 1 = activé, 2 = agressif..."),
        Setting(scheme, SubProcessor, CoreParkingMin, "Cœurs minimum non parqués", "%"),
        Setting(scheme, SubPci, Aspm, "Économie d'énergie PCIe (ASPM)", "mode", "0 = désactivé, 1 = modérée, 2 = maximale"),
        Setting(scheme, SubUsb, UsbSuspend, "Suspension sélective USB", "mode", "0 = désactivée, 1 = activée"),
        Setting(scheme, SubSleep, SleepAfter, "Mise en veille après", "s", "0 = jamais"),
        Setting(scheme, SubDisk, DiskOff, "Arrêt des disques après", "s", "0 = jamais"),
    ];

    private static PowerSettingValue Setting(Guid scheme, Guid sub, Guid setting, string label, string unit, string? note = null)
    {
        uint? Read(bool ac)
        {
            var s = scheme;
            var g = sub;
            var k = setting;
            var r = ac ? PowerReadACValueIndex(IntPtr.Zero, ref s, ref g, ref k, out var v) : PowerReadDCValueIndex(IntPtr.Zero, ref s, ref g, ref k, out v);
            return r == 0 ? v : null;
        }

        return new PowerSettingValue(label, Read(true), Read(false), unit, note);
    }

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroup, uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroup, IntPtr setting, IntPtr buffer, ref uint bufferSize);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, out uint value);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr LocalFree(IntPtr mem);
}
