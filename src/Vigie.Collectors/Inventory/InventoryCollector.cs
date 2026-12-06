using System.Globalization;
using System.Net.NetworkInformation;
using Microsoft.Win32;
using Vigie.Collectors.Nvidia;
using Vigie.Core.Model;

namespace Vigie.Collectors.Inventory;

/// <summary>Builds the hardware and system inventory from sources readable without administrator rights.</summary>
public sealed class InventoryCollector
{
    private const string SrcCpu = "WMI Win32_Processor";
    private const string SrcSmbios = "SMBIOS (WMI)";
    private const string SrcStorage = "Storage WMI (MSFT_PhysicalDisk)";

    public HardwareInventory Collect(CancellationToken ct = default)
    {
        var components = new List<HardwareComponent>();
        Step(components, "Processeur", ComponentCategory.Cpu, Cpu);
        ct.ThrowIfCancellationRequested();
        Step(components, "Carte graphique", ComponentCategory.Gpu, Gpus);
        Step(components, "Mémoire", ComponentCategory.Memory, Memory);
        Step(components, "Carte mère", ComponentCategory.Motherboard, Motherboard);
        ct.ThrowIfCancellationRequested();
        Step(components, "Stockage", ComponentCategory.Storage, Disks);
        Step(components, "Volumes", ComponentCategory.Volume, Volumes);
        Step(components, "Réseau", ComponentCategory.Network, Network);
        ct.ThrowIfCancellationRequested();
        Step(components, "Écrans", ComponentCategory.Display, Displays);
        Step(components, "Audio", ComponentCategory.Audio, Audio);
        Step(components, "Périphériques", ComponentCategory.Input, Peripherals);
        Step(components, "Windows", ComponentCategory.OperatingSystem, OperatingSystem);
        Step(components, "Alimentation et refroidissement", ComponentCategory.Power, PowerAndCooling);
        return new HardwareInventory(DateTimeOffset.Now, components);
    }

    private static void Step(List<HardwareComponent> sink, string what, ComponentCategory category, Func<IEnumerable<HardwareComponent>> read)
    {
        try
        {
            sink.AddRange(read());
        }
        catch (Exception ex)
        {
            sink.Add(new HardwareComponent(category, what, [new InventoryField("error", "Lecture", null, Coverage.ReadError, what, Note: ex.Message)]));
        }
    }

    private static IEnumerable<HardwareComponent> Cpu()
    {
        var q = Wmi.Query(Wmi.Cimv2, "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, Architecture, SocketDesignation, VirtualizationFirmwareEnabled, Family, Stepping, ProcessorId FROM Win32_Processor");
        if (q.Rows.Count == 0)
        {
            yield return new HardwareComponent(ComponentCategory.Cpu, "Processeur", [InventoryField.Missing("name", "Modèle", SrcCpu, Coverage.ReadError, q.Error ?? "Aucun processeur renvoyé.")]);
            yield break;
        }

        foreach (var o in q.Rows)
        {
            var name = o.Str("Name") ?? "Processeur";
            var vendor = o.Str("Manufacturer") switch
            {
                "AuthenticAMD" => "AMD",
                "GenuineIntel" => "Intel",
                var v => v,
            };
            var l1 = CacheSize(1);
            var arch = o.Long("Architecture") switch
            {
                9 => "x64",
                12 => "ARM64",
                0 => "x86",
                var a => a?.ToString(CultureInfo.InvariantCulture),
            };
            yield return new HardwareComponent(ComponentCategory.Cpu, name,
            [
                InventoryField.Of("name", "Modèle", name, SrcCpu),
                InventoryField.Of("vendor", "Fabricant", vendor, SrcCpu),
                InventoryField.Of("microarchitecture", "Microarchitecture", Microarchitecture(name), "Table Vigie (nom du modèle)", Reliability.Medium, "Déduite du nom commercial."),
                InventoryField.Of("arch", "Architecture", arch, SrcCpu),
                InventoryField.Of("socket", "Socket", o.Str("SocketDesignation"), SrcSmbios),
                InventoryField.Of("cores", "Cœurs physiques", o.Str("NumberOfCores"), SrcCpu),
                InventoryField.Of("threads", "Threads", o.Str("NumberOfLogicalProcessors"), SrcCpu),
                InventoryField.Of("baseClock", "Fréquence de base", o.Long("MaxClockSpeed") is { } mhz ? $"{Units.Number(mhz / 1000.0, "0.0#")} GHz" : null, SrcCpu, Reliability.Medium,
                    "Valeur SMBIOS ; la fréquence effective est mesurée en direct."),
                l1 is null
                    ? InventoryField.Missing("l1", "Cache L1", "WMI Win32_CacheMemory", Coverage.NotAvailable, "Non exposé par le firmware.")
                    : InventoryField.Of("l1", "Cache L1", Units.Bytes(l1.Value * 1024.0), "WMI Win32_CacheMemory"),
                InventoryField.Of("l2", "Cache L2", o.Long("L2CacheSize") is { } l2 and > 0 ? Units.Bytes(l2 * 1024.0) : null, SrcCpu),
                InventoryField.Of("l3", "Cache L3", o.Long("L3CacheSize") is { } l3 and > 0 ? Units.Bytes(l3 * 1024.0) : null, SrcCpu),
                InventoryField.Of("virtualization", "Virtualisation (firmware)", YesNo(o.Bool("VirtualizationFirmwareEnabled")), SrcCpu),
                InventoryField.Of("x3d", "3D V-Cache", name.Contains("X3D", StringComparison.OrdinalIgnoreCase) ? "Oui" : "Non", "Nom du modèle", Reliability.Medium),
                InventoryField.Of("cpuid", "Identifiant CPUID", o.Str("ProcessorId"), SrcCpu, sensitive: true),
            ]);
        }
    }

    private static long? CacheSize(int level)
    {
        // Win32_CacheMemory Level: 3 = primary (L1), 4 = secondary, 5 = tertiary.
        var rows = Wmi.Rows(Wmi.Cimv2, $"SELECT InstalledSize FROM Win32_CacheMemory WHERE Level = {level + 2}");
        var sum = rows.Sum(r => r.Long("InstalledSize") ?? 0);
        return sum > 0 ? sum : null;
    }

    internal static string? Microarchitecture(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Contains("RYZEN"))
        {
            var m = System.Text.RegularExpressions.Regex.Match(n, @"RYZEN\s+\d+\s+(\d)(\d)\d\d");
            if (m.Success)
            {
                return m.Groups[1].Value switch
                {
                    "9" => "Zen 5 (Granite Ridge)",
                    "8" => n.Contains('G') ? "Zen 4 (Phoenix)" : "Zen 4",
                    "7" => "Zen 4 (Raphael)",
                    "5" => "Zen 3 (Vermeer/Cezanne)",
                    "3" => "Zen 2 (Matisse)",
                    _ => null,
                };
            }
        }

        if (n.Contains("CORE") && n.Contains("ULTRA"))
        {
            return n.Contains(" 2") || n.Contains("285") || n.Contains("265") || n.Contains("245") ? "Arrow Lake" : "Meteor Lake";
        }

        var intel = System.Text.RegularExpressions.Regex.Match(n, @"I[3579]-(\d{2})\d{3}");
        if (intel.Success)
        {
            return intel.Groups[1].Value switch
            {
                "14" => "Raptor Lake Refresh",
                "13" => "Raptor Lake",
                "12" => "Alder Lake",
                "11" => "Rocket Lake / Tiger Lake",
                "10" => "Comet Lake",
                _ => null,
            };
        }

        return null;
    }

    private static IEnumerable<HardwareComponent> Gpus()
    {
        var wmi = Wmi.Rows(Wmi.Cimv2, "SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, PNPDeviceID, AdapterRAM, VideoProcessor FROM Win32_VideoController");
        using var nvml = Nvml.TryOpen();
        var nvDevices = new List<(string Name, IntPtr Handle)>();
        if (nvml is not null)
        {
            for (var i = 0; i < nvml.DeviceCount(); i++)
            {
                if (nvml.Device(i) is { } h)
                {
                    nvDevices.Add((nvml.Name(h) ?? string.Empty, h));
                }
            }
        }

        foreach (var o in wmi)
        {
            var name = o.Str("Name") ?? "Adaptateur graphique";
            var pnp = o.Str("PNPDeviceID") ?? string.Empty;
            var isVirtual = pnp.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase) || pnp.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase);
            var fields = new List<InventoryField>
            {
                InventoryField.Of("name", "Modèle", name, "WMI Win32_VideoController"),
                InventoryField.Of("vendor", "Fabricant du GPU", o.Str("AdapterCompatibility"), "WMI Win32_VideoController"),
                InventoryField.Of("boardVendor", "Fabricant de la carte", BoardVendor(pnp), "Identifiant PCI (sous-système)", Reliability.Medium),
                InventoryField.Of("type", "Type", isVirtual ? "Adaptateur virtuel" : IsIntegrated(name, pnp) ? "Intégré (iGPU)" : "Dédié", "Identifiant PnP", Reliability.Medium),
                InventoryField.Of("driver", "Version du pilote (Windows)", o.Str("DriverVersion"), "WMI Win32_VideoController"),
                InventoryField.Of("driverDate", "Date du pilote", o.Date("DriverDate")?.ToString("d", CultureInfo.GetCultureInfo("fr-FR")), "WMI Win32_VideoController"),
                InventoryField.Of("pnp", "Identifiant matériel", pnp, "PnP", sensitive: true),
            };

            var nv = nvDevices.FirstOrDefault(d => !string.IsNullOrEmpty(d.Name) && name.Contains(d.Name.Replace("NVIDIA ", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));
            if (nvml is not null && nv.Handle != IntPtr.Zero)
            {
                var h = nv.Handle;
                const string src = "NVML (pilote NVIDIA)";
                var mem = nvml.Memory(h);
                fields.Add(InventoryField.Of("architecture", "Architecture", NvidiaArchitecture(name), "Table Vigie (nom du modèle)", Reliability.Medium));
                fields.Add(InventoryField.Of("vram", "VRAM", mem is { } m ? Units.Bytes(m.Total) : null, src));
                fields.Add(InventoryField.Of("nvDriver", "Pilote NVIDIA", nvml.DriverVersion(), src));
                fields.Add(InventoryField.Of("vbios", "BIOS du GPU", nvml.VbiosVersion(h), src));
                fields.Add(InventoryField.Of("powerLimit", "Limite de puissance appliquée", nvml.PowerLimitW(h) is { } pl ? $"{pl:0} W" : null, src));
                fields.Add(InventoryField.Of("powerDefault", "Limite de puissance par défaut", nvml.DefaultPowerLimitW(h) is { } dl ? $"{dl:0} W" : null, src));
                fields.Add(InventoryField.Of("maxGraphicsClock", "Fréquence GPU max", nvml.MaxClockMHz(h, Nvml.Clock.Graphics) is { } g ? $"{g:0} MHz" : null, src));
                fields.Add(InventoryField.Of("maxMemoryClock", "Fréquence mémoire max", nvml.MaxClockMHz(h, Nvml.Clock.Memory) is { } mc ? $"{mc:0} MHz" : null, src));
                var gen = nvml.PcieGeneration(h);
                var width = nvml.PcieWidth(h);
                fields.Add(InventoryField.Of("pcie", "Lien PCIe actuel", gen is null ? null : $"PCIe {gen}.0 x{width}", src, note: "Le lien descend en génération au repos : normal."));
                fields.Add(InventoryField.Of("pcieMax", "Lien PCIe maximal", nvml.PcieMaxGeneration(h) is { } mg ? $"PCIe {mg}.0 x{nvml.PcieMaxWidth(h)}" : null, src));
                fields.Add(InventoryField.Of("slowdown", "Seuil de ralentissement thermique", nvml.SlowdownThresholdC(h) is { } st ? $"{st:0} °C" : null, src));
            }
            else if (!isVirtual)
            {
                if (o.Long("AdapterRAM") is { } ram and > 0)
                {
                    fields.Add(new InventoryField("vram", "VRAM", Units.Bytes(ram), Coverage.Partial, "WMI Win32_VideoController", Reliability.Low,
                        "WMI plafonne cette valeur à 4 Go ; valeur exacte non disponible pour ce fabricant."));
                }
                else
                {
                    fields.Add(InventoryField.Missing("vram", "VRAM", "WMI", Coverage.NotAvailable, "Non exposée."));
                }
            }

            yield return new HardwareComponent(ComponentCategory.Gpu, name, fields);
        }
    }

    private static bool IsIntegrated(string name, string pnp) =>
        (pnp.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) && name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)) ||
        (pnp.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) && !name.Contains("Arc", StringComparison.OrdinalIgnoreCase));

    internal static string? BoardVendor(string pnp)
    {
        var m = System.Text.RegularExpressions.Regex.Match(pnp, "SUBSYS_[0-9A-F]{4}([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            return null;
        }

        return m.Groups[1].Value.ToUpperInvariant() switch
        {
            "1043" => "ASUS",
            "1462" => "MSI",
            "1458" => "Gigabyte",
            "3842" => "EVGA",
            "19DA" => "Zotac",
            "1569" => "Palit",
            "196E" => "PNY",
            "10DE" => "NVIDIA (Founders Edition)",
            "1DA2" => "Sapphire",
            "148C" => "PowerColor",
            "1682" => "XFX",
            "1849" => "ASRock",
            "7377" => "Colorful",
            "10B0" => "Gainward",
            "1B4C" => "KFA2 / Galax",
            "1002" => "AMD (référence)",
            "8086" => "Intel",
            var id => $"Sous-système {id}",
        };
    }

    internal static string? NvidiaArchitecture(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"RTX\s*(\d{2})\d{2}");
        if (!m.Success)
        {
            return null;
        }

        return m.Groups[1].Value switch
        {
            "50" => "Blackwell",
            "40" => "Ada Lovelace",
            "30" => "Ampere",
            "20" => "Turing",
            _ => null,
        };
    }

    private static IEnumerable<HardwareComponent> Memory()
    {
        var q = Wmi.Query(Wmi.Cimv2, "SELECT Manufacturer, PartNumber, SerialNumber, Capacity, Speed, ConfiguredClockSpeed, DeviceLocator, BankLabel, SMBIOSMemoryType, ConfiguredVoltage, FormFactor FROM Win32_PhysicalMemory");
        var modules = q.Rows;
        var total = modules.Sum(m => m.Long("Capacity") ?? 0);
        var slotsRow = Wmi.Rows(Wmi.Cimv2, "SELECT MemoryDevices, MaxCapacityEx FROM Win32_PhysicalMemoryArray").FirstOrDefault();
        var configured = modules.Select(m => m.Long("ConfiguredClockSpeed")).FirstOrDefault(v => v > 0);
        var rated = modules.Select(m => m.Long("Speed")).FirstOrDefault(v => v > 0);
        var type = modules.Select(m => MemoryType(m.Long("SMBIOSMemoryType"))).FirstOrDefault(t => t is not null);
        var channels = modules.Select(m => m.Str("BankLabel")).Where(b => b is not null).Distinct().Count();
        var partNumbers = modules.Select(m => m.Str("PartNumber")).Where(p => p is not null).Distinct().ToList();
        var expo = ExpoState(type, configured, partNumbers);

        yield return new HardwareComponent(ComponentCategory.Memory, "Mémoire vive",
        [
            InventoryField.Of("total", "Capacité totale", total > 0 ? Units.Bytes(total) : null, SrcSmbios),
            InventoryField.Of("type", "Type", type, SrcSmbios),
            InventoryField.Of("modules", "Barrettes installées", modules.Count > 0 ? modules.Count.ToString(CultureInfo.InvariantCulture) : null, SrcSmbios),
            InventoryField.Of("slots", "Emplacements", slotsRow?.Long("MemoryDevices")?.ToString(CultureInfo.InvariantCulture), SrcSmbios, Reliability.Medium),
            InventoryField.Of("configuredSpeed", "Vitesse configurée", configured is { } c ? $"{c} MT/s" : null, SrcSmbios,
                note: "SMBIOS donne la vitesse en MT/s (débit), deux fois la fréquence d'horloge réelle."),
            InventoryField.Of("jedecSpeed", "Vitesse JEDEC des barrettes", rated is { } r ? $"{r} MT/s" : null, SrcSmbios),
            InventoryField.Of("channels", "Canaux occupés", channels > 0 ? (channels >= 2 ? $"{channels} (double canal ou plus)" : "1 (simple canal)") : null, SrcSmbios, Reliability.Medium,
                "Déduit des étiquettes de banque SMBIOS."),
            expo,
            InventoryField.Missing("timings", "Timings (CL, tRCD...)", "Contrôleur mémoire", Coverage.NotSupported,
                "Les API Windows publiques n'exposent pas les timings ; ils exigent un accès au SMU AMD (ZenTimings, BIOS)."),
        ]);

        var index = 0;
        foreach (var m in modules)
        {
            index++;
            var label = $"{m.Str("BankLabel")} / {m.Str("DeviceLocator")}";
            yield return new HardwareComponent(ComponentCategory.Memory, $"Barrette {index}",
            [
                InventoryField.Of("slot", "Emplacement", label, SrcSmbios),
                InventoryField.Of("manufacturer", "Fabricant", m.Str("Manufacturer"), SrcSmbios),
                InventoryField.Of("part", "Référence", m.Str("PartNumber"), SrcSmbios),
                InventoryField.Of("capacity", "Capacité", m.Long("Capacity") is { } cap ? Units.Bytes(cap) : null, SrcSmbios),
                InventoryField.Of("voltage", "Tension configurée", m.Long("ConfiguredVoltage") is { } mv and > 0 ? $"{mv / 1000.0:0.00#} V" : null, SrcSmbios),
                InventoryField.Of("serial", "Numéro de série", m.Str("SerialNumber"), SrcSmbios, sensitive: true),
            ]);
        }
    }

    internal static string? MemoryType(long? smbios) => smbios switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => null,
    };

    internal static InventoryField ExpoState(string? type, long? configured, IReadOnlyList<string?> partNumbers)
    {
        const string key = "expo";
        const string label = "Profil EXPO / XMP";
        if (configured is null || type is null)
        {
            return InventoryField.Missing(key, label, SrcSmbios, Coverage.NotAvailable, "Vitesse configurée inconnue.");
        }

        // JEDEC base speeds for DDR5 top out at 5600 MT/s (6400 for newest bins); DDR4 at 3200 MT/s.
        var jedecMax = type == "DDR5" ? 5600 : type == "DDR4" ? 3200 : 0;
        var kitSpeed = partNumbers.Select(KitSpeedFromPart).FirstOrDefault(s => s is not null);
        if (jedecMax == 0)
        {
            return InventoryField.Missing(key, label, SrcSmbios, Coverage.NotSupported, "Type de mémoire non pris en charge par l'analyse.");
        }

        var value = configured > jedecMax ? "Actif (au-delà du JEDEC)" : "Inactif (vitesse JEDEC)";
        var note = kitSpeed is null
            ? "Déduit de la vitesse configurée ; le BIOS reste la référence."
            : $"Vitesse nominale du kit d'après sa référence : {kitSpeed} MT/s.";
        return new InventoryField(key, label, value, Coverage.Partial, "SMBIOS + référence du kit", Reliability.Medium, note);
    }

    internal static int? KitSpeedFromPart(string? part)
    {
        if (part is null)
        {
            return null;
        }

        // Kingston Fury: KF560C30-16 → 6000 MT/s. Corsair: CMK32GX5M2B6000C30 → 6000. G.Skill: F5-6000J3038F16G → 6000.
        // Kingston: KF<generation digit><speed / 100>C<CL>, e.g. KF560C30 = DDR5-6000, KF432C16 = DDR4-3200.
        var m = System.Text.RegularExpressions.Regex.Match(part, @"^KF[45](\d{2})C\d{2}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success)
        {
            return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 100;
        }

        m = System.Text.RegularExpressions.Regex.Match(part, @"(?:M2[A-Z]|^F[45]-)(\d{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static IEnumerable<HardwareComponent> Motherboard()
    {
        var board = Wmi.Rows(Wmi.Cimv2, "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Wmi.Rows(Wmi.Cimv2, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate, SMBIOSMajorVersion, SMBIOSMinorVersion, SerialNumber FROM Win32_BIOS").FirstOrDefault();
        var product = board?.Str("Product");
        var firmwareType = Firmware.Type();
        yield return new HardwareComponent(ComponentCategory.Motherboard, $"{board?.Str("Manufacturer")} {product}".Trim(),
        [
            InventoryField.Of("manufacturer", "Fabricant", board?.Str("Manufacturer"), SrcSmbios),
            InventoryField.Of("model", "Modèle", product, SrcSmbios),
            InventoryField.Of("revision", "Révision", board?.Str("Version"), SrcSmbios),
            InventoryField.Of("chipset", "Chipset", Chipset(product), "Déduit du modèle de carte", Reliability.Medium,
                "Windows n'expose pas le nom du chipset ; déduit de la référence commerciale."),
            InventoryField.Of("biosVendor", "Éditeur du firmware", bios?.Str("Manufacturer"), SrcSmbios),
            InventoryField.Of("biosVersion", "Version BIOS/UEFI", bios?.Str("SMBIOSBIOSVersion"), SrcSmbios),
            InventoryField.Of("biosDate", "Date du BIOS", bios?.Date("ReleaseDate")?.ToString("d", CultureInfo.GetCultureInfo("fr-FR")), SrcSmbios),
            InventoryField.Of("firmwareType", "Type de firmware", firmwareType, "API GetFirmwareType"),
            InventoryField.Of("smbios", "Version SMBIOS", bios is null ? null : $"{bios.Long("SMBIOSMajorVersion")}.{bios.Long("SMBIOSMinorVersion")}", SrcSmbios),
            InventoryField.Of("serial", "Numéro de série", board?.Str("SerialNumber"), SrcSmbios, sensitive: true),
        ]);
    }

    internal static string? Chipset(string? product)
    {
        if (product is null)
        {
            return null;
        }

        var m = System.Text.RegularExpressions.Regex.Match(product, @"\b([ABXHZQW]\d{3}E?)(?:[^0-9]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            return null;
        }

        var c = m.Groups[1].Value.ToUpperInvariant();
        var amd = c.StartsWith('X') || c.StartsWith('A') || (c.StartsWith('B') && (c[1] is '4' or '5' or '6' or '8'));
        return (amd ? "AMD " : "Intel ") + c;
    }

    private static IEnumerable<HardwareComponent> Disks()
    {
        var q = Wmi.Query(Wmi.Storage, "SELECT DeviceId, FriendlyName, SerialNumber, MediaType, BusType, Size, HealthStatus, OperationalStatus, FirmwareVersion, SpindleSpeed, AllocatedSize FROM MSFT_PhysicalDisk");
        if (q.Rows.Count == 0)
        {
            yield return new HardwareComponent(ComponentCategory.Storage, "Stockage", [InventoryField.Missing("disks", "Disques", SrcStorage, Coverage.ReadError, q.Error ?? "Aucun disque renvoyé.")]);
            yield break;
        }

        var partitions = Wmi.Rows(Wmi.Storage, "SELECT DiskNumber, DriveLetter, Size FROM MSFT_Partition");
        var disks = Wmi.Rows(Wmi.Storage, "SELECT Number, PartitionStyle, IsBoot, IsSystem FROM MSFT_Disk");
        foreach (var d in q.Rows)
        {
            var id = d.Str("DeviceId");
            var number = long.TryParse(id, out var n) ? n : -1;
            var disk = disks.FirstOrDefault(x => x.Long("Number") == number);
            var letters = partitions.Where(p => p.Long("DiskNumber") == number)
                .Select(p => p.Raw("DriveLetter") is char c && c != '\0' ? c.ToString() + ":" : null)
                .Where(l => l is not null).ToList();
            var parts = partitions.Count(p => p.Long("DiskNumber") == number);
            var media = d.Long("MediaType") switch
            {
                3 => "HDD",
                4 => "SSD",
                5 => "SCM",
                _ => null,
            };
            var bus = BusType(d.Long("BusType"));
            if (media == "SSD" && bus == "NVMe")
            {
                media = "SSD NVMe";
            }

            yield return new HardwareComponent(ComponentCategory.Storage, d.Str("FriendlyName") ?? $"Disque {id}",
            [
                InventoryField.Of("model", "Modèle", d.Str("FriendlyName"), SrcStorage),
                InventoryField.Of("number", "Numéro de disque", id, SrcStorage),
                InventoryField.Of("media", "Type", media, SrcStorage, note: media is null ? "Type non déclaré par le contrôleur." : null),
                InventoryField.Of("bus", "Interface", bus, SrcStorage),
                InventoryField.Of("capacity", "Capacité", d.Long("Size") is { } s ? Units.Bytes(s) : null, SrcStorage),
                InventoryField.Of("health", "État (Windows)", d.Long("HealthStatus") switch { 0 => "Sain", 1 => "Avertissement", 2 => "Défaillant", _ => null }, SrcStorage),
                InventoryField.Of("firmware", "Firmware", d.Str("FirmwareVersion"), SrcStorage),
                InventoryField.Of("partitionStyle", "Table de partitions", disk?.Long("PartitionStyle") switch { 1 => "MBR", 2 => "GPT", 0 => "Non initialisé", _ => null }, SrcStorage),
                InventoryField.Of("partitions", "Partitions", parts.ToString(CultureInfo.InvariantCulture), SrcStorage),
                InventoryField.Of("letters", "Lecteurs", letters.Count > 0 ? string.Join(" ", letters) : null, SrcStorage),
                InventoryField.Of("role", "Rôle", disk?.Bool("IsBoot") == true || disk?.Bool("IsSystem") == true ? "Disque système" : "Données", SrcStorage),
                InventoryField.Missing("smart", "SMART détaillé", "Service Vigie", Coverage.NotAvailable, "Lecture SMART : nécessite le service Vigie (droits élevés)."),
                InventoryField.Of("serial", "Numéro de série", d.Str("SerialNumber"), SrcStorage, sensitive: true),
            ]);
        }
    }

    internal static string? BusType(long? bus) => bus switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        4 => "IEEE 1394",
        5 => "SSA",
        6 => "Fibre Channel",
        7 => "USB",
        8 => "RAID",
        9 => "iSCSI",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        13 => "MMC",
        15 => "Fichier virtuel",
        16 => "Espaces de stockage",
        17 => "NVMe",
        _ => null,
    };

    private static IEnumerable<HardwareComponent> Volumes()
    {
        foreach (var v in Wmi.Rows(Wmi.Cimv2, "SELECT DeviceID, VolumeName, FileSystem, Size, FreeSpace, DriveType FROM Win32_LogicalDisk WHERE DriveType = 2 OR DriveType = 3"))
        {
            var size = v.Long("Size") ?? 0;
            var free = v.Long("FreeSpace") ?? 0;
            var letter = v.Str("DeviceID") ?? "?";
            yield return new HardwareComponent(ComponentCategory.Volume, $"{letter} {v.Str("VolumeName")}".Trim(),
            [
                InventoryField.Of("letter", "Lecteur", letter, "WMI Win32_LogicalDisk"),
                InventoryField.Of("label", "Nom", v.Str("VolumeName"), "WMI Win32_LogicalDisk"),
                InventoryField.Of("fs", "Système de fichiers", v.Str("FileSystem"), "WMI Win32_LogicalDisk"),
                InventoryField.Of("size", "Taille", size > 0 ? Units.Bytes(size) : null, "WMI Win32_LogicalDisk"),
                InventoryField.Of("free", "Espace libre", size > 0 ? $"{Units.Bytes(free)} ({100.0 * free / size:0} %)" : null, "WMI Win32_LogicalDisk"),
                InventoryField.Of("used", "Espace utilisé", size > 0 ? $"{Units.Bytes(size - free)} ({100.0 * (size - free) / size:0} %)" : null, "WMI Win32_LogicalDisk"),
                InventoryField.Of("kind", "Type", v.Long("DriveType") == 2 ? "Amovible" : "Fixe", "WMI Win32_LogicalDisk"),
            ]);
        }
    }

    private static IEnumerable<HardwareComponent> Network()
    {
        var adapters = Wmi.Rows(Wmi.StandardCimv2, "SELECT Name, InterfaceDescription, DeviceID, DriverVersionString, DriverDate, DriverProvider, MediaConnectState, Speed, Virtual, HardwareInterface, PermanentAddress, NdisPhysicalMedium, InterfaceOperationalStatus FROM MSFT_NetAdapter");
        var nics = NetworkInterface.GetAllNetworkInterfaces();
        // InterfaceOperationalStatus 6 = NotPresent: ghost adapters left by removed or re-installed devices.
        foreach (var a in adapters.Where(a => a.Bool("HardwareInterface") == true && a.Long("InterfaceOperationalStatus") != 6))
        {
            var desc = a.Str("InterfaceDescription") ?? a.Str("Name") ?? "Adaptateur";
            var nic = nics.FirstOrDefault(n => string.Equals(n.Id, a.Str("DeviceID"), StringComparison.OrdinalIgnoreCase));
            var connected = a.Long("MediaConnectState") == 1;
            var props = nic?.GetIPProperties();
            var ipv4 = props?.UnicastAddresses.Where(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(u => u.Address.ToString()).ToList();
            var dns = props?.DnsAddresses.Select(d => d.ToString()).Distinct().ToList();
            var gw = props?.GatewayAddresses.Select(g => g.Address.ToString()).ToList();
            var medium = a.Long("NdisPhysicalMedium") switch
            {
                9 => "Wi-Fi",
                14 => "Ethernet",
                10 => "Bluetooth",
                0 => "Ethernet",
                _ => null,
            };
            yield return new HardwareComponent(ComponentCategory.Network, a.Str("Name") + " — " + desc,
            [
                InventoryField.Of("description", "Contrôleur", desc, "MSFT_NetAdapter"),
                InventoryField.Of("medium", "Type", medium, "MSFT_NetAdapter"),
                InventoryField.Of("state", "État", connected ? "Connecté" : "Déconnecté", "MSFT_NetAdapter"),
                InventoryField.Of("speed", "Débit du lien", connected && a.Long("Speed") is { } bps and > 0 ? LinkSpeed(bps) : null, "MSFT_NetAdapter"),
                InventoryField.Of("maxSpeed", "Débit maximal du contrôleur", MaxSpeedFromName(desc), "Nom du contrôleur", Reliability.Medium),
                InventoryField.Of("driver", "Pilote", a.Str("DriverVersionString"), "MSFT_NetAdapter"),
                InventoryField.Of("driverProvider", "Fournisseur du pilote", a.Str("DriverProvider"), "MSFT_NetAdapter"),
                InventoryField.Of("ipv4", "Adresse IPv4", ipv4 is { Count: > 0 } ? string.Join(", ", ipv4) : null, "NetworkInterface", sensitive: true),
                InventoryField.Of("gateway", "Passerelle", gw is { Count: > 0 } ? string.Join(", ", gw) : null, "NetworkInterface", sensitive: true),
                InventoryField.Of("dns", "Serveurs DNS", dns is { Count: > 0 } ? string.Join(", ", dns) : null, "NetworkInterface"),
                InventoryField.Of("mac", "Adresse MAC", a.Str("PermanentAddress"), "MSFT_NetAdapter", sensitive: true),
            ]);
        }

        var bt = Wmi.Rows(Wmi.Cimv2, "SELECT Name, Status FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth' AND Name LIKE '%Adapter%' OR PNPClass = 'Bluetooth' AND Name LIKE '%Bluetooth(R)%'").FirstOrDefault()
            ?? Wmi.Rows(Wmi.Cimv2, "SELECT Name, Status FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth'").FirstOrDefault();
        yield return new HardwareComponent(ComponentCategory.Network, "Bluetooth",
        [
            bt is null
                ? InventoryField.Missing("bluetooth", "Bluetooth", "WMI Win32_PnPEntity", Coverage.NotAvailable, "Aucun contrôleur Bluetooth détecté.")
                : InventoryField.Of("bluetooth", "Contrôleur", bt.Str("Name"), "WMI Win32_PnPEntity"),
            InventoryField.Of("btStatus", "État", bt?.Str("Status") == "OK" ? "Fonctionnel" : bt?.Str("Status"), "WMI Win32_PnPEntity"),
        ]);
    }

    internal static string LinkSpeed(long bps) => bps >= 1_000_000_000
        ? $"{Units.Number(bps / 1e9)} Gbit/s"
        : $"{bps / 1_000_000} Mbit/s";

    internal static string? MaxSpeedFromName(string desc)
    {
        var d = desc.ToUpperInvariant();
        if (d.Contains("10GBE") || d.Contains("10G "))
        {
            return "10 Gbit/s";
        }

        if (d.Contains("2.5GBE") || d.Contains("2.5G ") || d.Contains("I225") || d.Contains("I226") || d.Contains("E3100"))
        {
            return "2,5 Gbit/s";
        }

        if (d.Contains("5GBE"))
        {
            return "5 Gbit/s";
        }

        if (d.Contains("WIFI 7") || d.Contains("BE200") || d.Contains("8922"))
        {
            return "Wi-Fi 7";
        }

        return null;
    }

    private static IEnumerable<HardwareComponent> Displays()
    {
        var ids = Wmi.Rows(Wmi.RootWmi, "SELECT InstanceName, ManufacturerName, UserFriendlyName, ProductCodeID, YearOfManufacture FROM WmiMonitorID");
        var modes = DisplayModes.Current();
        var i = 0;
        foreach (var m in ids)
        {
            var name = Wmi.DecodeUInt16String(m.Raw("UserFriendlyName"));
            var maker = Wmi.DecodeUInt16String(m.Raw("ManufacturerName"));
            var mode = i < modes.Count ? modes[i] : null;
            i++;
            yield return new HardwareComponent(ComponentCategory.Display, string.IsNullOrEmpty(name) ? $"Écran {i}" : name,
            [
                InventoryField.Of("model", "Modèle", name, "EDID (WmiMonitorID)"),
                InventoryField.Of("maker", "Fabricant (code EDID)", maker, "EDID (WmiMonitorID)"),
                InventoryField.Of("year", "Année de fabrication", m.Long("YearOfManufacture")?.ToString(CultureInfo.InvariantCulture), "EDID (WmiMonitorID)"),
                InventoryField.Of("resolution", "Définition active", mode is null ? null : $"{mode.Width} × {mode.Height}", "EnumDisplaySettings", Reliability.Medium,
                    "Associée dans l'ordre d'énumération ; à recouper avec plusieurs écrans."),
                InventoryField.Of("refresh", "Fréquence active", mode is null ? null : $"{mode.RefreshHz} Hz", "EnumDisplaySettings", Reliability.Medium),
                InventoryField.Of("adapter", "Branché sur", mode?.Adapter, "EnumDisplayDevices"),
            ]);
        }
    }

    private static IEnumerable<HardwareComponent> Audio()
    {
        foreach (var a in Wmi.Rows(Wmi.Cimv2, "SELECT Name, Manufacturer, Status FROM Win32_SoundDevice"))
        {
            yield return new HardwareComponent(ComponentCategory.Audio, a.Str("Name") ?? "Audio",
            [
                InventoryField.Of("name", "Périphérique", a.Str("Name"), "WMI Win32_SoundDevice"),
                InventoryField.Of("manufacturer", "Fabricant", a.Str("Manufacturer"), "WMI Win32_SoundDevice"),
                InventoryField.Of("status", "État", a.Str("Status") == "OK" ? "Fonctionnel" : a.Str("Status"), "WMI Win32_SoundDevice"),
            ]);
        }
    }

    private static IEnumerable<HardwareComponent> Peripherals()
    {
        var rows = Wmi.Rows(Wmi.Cimv2, "SELECT Name, PNPClass, Manufacturer, Status, Present FROM Win32_PnPEntity WHERE PNPClass = 'Keyboard' OR PNPClass = 'Mouse' OR PNPClass = 'Camera' OR PNPClass = 'Image' OR PNPClass = 'XboxComposite' OR PNPClass = 'Biometric'");
        foreach (var group in rows.Where(r => r.Bool("Present") != false).GroupBy(r => r.Str("PNPClass")))
        {
            var label = group.Key switch
            {
                "Keyboard" => "Claviers",
                "Mouse" => "Souris et pointeurs",
                "Camera" or "Image" => "Caméras",
                "XboxComposite" => "Manettes",
                "Biometric" => "Biométrie",
                _ => group.Key ?? "Autres",
            };
            var names = group.Select(r => r.Str("Name")).Where(n => n is not null).Distinct().ToList();
            yield return new HardwareComponent(ComponentCategory.Input, label,
            [
                InventoryField.Of("count", "Nombre", names.Count.ToString(CultureInfo.InvariantCulture), "WMI Win32_PnPEntity"),
                InventoryField.Of("names", "Périphériques", string.Join(" ; ", names), "WMI Win32_PnPEntity",
                    note: "Windows expose souvent des noms génériques (« Périphérique clavier HID ») plutôt que le modèle commercial."),
            ]);
        }

        var usb = Wmi.Rows(Wmi.Cimv2, "SELECT Name FROM Win32_USBController");
        yield return new HardwareComponent(ComponentCategory.Usb, "Contrôleurs USB",
        [
            InventoryField.Of("controllers", "Contrôleurs", usb.Count > 0 ? string.Join(" ; ", usb.Select(u => u.Str("Name")).Distinct()) : null, "WMI Win32_USBController"),
        ]);
    }

    private static IEnumerable<HardwareComponent> OperatingSystem()
    {
        var os = Wmi.Rows(Wmi.Cimv2, "SELECT Caption, Version, BuildNumber, OSArchitecture, LastBootUpTime, InstallDate FROM Win32_OperatingSystem").FirstOrDefault();
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var display = key?.GetValue("DisplayVersion") as string;
        var ubr = key?.GetValue("UBR") is int u ? u.ToString(CultureInfo.InvariantCulture) : null;
        var boot = os?.Date("LastBootUpTime");
        TimeSpan? uptime = boot is null ? null : DateTimeOffset.Now - boot.Value;
        yield return new HardwareComponent(ComponentCategory.OperatingSystem, os?.Str("Caption") ?? "Windows",
        [
            InventoryField.Of("edition", "Édition", os?.Str("Caption"), "WMI Win32_OperatingSystem"),
            InventoryField.Of("version", "Version", display, "Registre CurrentVersion"),
            InventoryField.Of("build", "Build", os?.Str("BuildNumber") is { } b ? ubr is null ? b : $"{b}.{ubr}" : null, "WMI + registre"),
            InventoryField.Of("arch", "Architecture", os?.Str("OSArchitecture"), "WMI Win32_OperatingSystem"),
            InventoryField.Of("installed", "Installé le", os?.Date("InstallDate")?.ToString("d", CultureInfo.GetCultureInfo("fr-FR")), "WMI Win32_OperatingSystem"),
            InventoryField.Of("boot", "Dernier démarrage", boot?.ToString("g", CultureInfo.GetCultureInfo("fr-FR")), "WMI Win32_OperatingSystem"),
            InventoryField.Of("uptime", "Temps depuis le démarrage", uptime is null ? null : $"{(int)uptime.Value.TotalDays} j {uptime.Value.Hours} h {uptime.Value.Minutes} min", "WMI Win32_OperatingSystem",
                note: "Le démarrage rapide de Windows ne remet pas ce compteur à zéro lors d'un arrêt."),
        ]);
    }

    private static IEnumerable<HardwareComponent> PowerAndCooling()
    {
        var battery = Wmi.Rows(Wmi.Cimv2, "SELECT Name FROM Win32_Battery").FirstOrDefault();
        var ups = Wmi.Rows(Wmi.Cimv2, "SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%UPS%' OR Name LIKE '%Uninterruptible%'").FirstOrDefault();
        yield return new HardwareComponent(ComponentCategory.Power, "Alimentation",
        [
            InventoryField.Missing("psu", "Alimentation (PSU)", "—", Coverage.NotSupported,
                "Aucune télémétrie : les alimentations classiques n'exposent ni puissance, ni rendement, ni santé. Seules certaines alimentations numériques (Corsair iCUE, etc.) le font via leur logiciel."),
            InventoryField.Of("battery", "Batterie", battery?.Str("Name") ?? "Aucune (PC fixe)", "WMI Win32_Battery"),
            ups is null
                ? InventoryField.Missing("ups", "Onduleur", "WMI Win32_PnPEntity", Coverage.NotAvailable, "Aucun onduleur USB détecté.")
                : InventoryField.Of("ups", "Onduleur", ups.Str("Name"), "WMI Win32_PnPEntity"),
        ]);
        yield return new HardwareComponent(ComponentCategory.Cooling, "Refroidissement",
        [
            InventoryField.Missing("fans", "Ventilateurs carte mère", "Service Vigie (Super I/O)", Coverage.NotAvailable,
                "Lecture via le contrôleur Super I/O : nécessite le service Vigie et le pilote PawnIO."),
            InventoryField.Missing("pump", "Pompe AIO / contrôleurs ARGB", "—", Coverage.NotSupported,
                "Les contrôleurs propriétaires (iCUE, NZXT CAM, Lian Li L-Connect...) ne publient pas d'interface ouverte fiable ; utilisez le logiciel du fabricant."),
        ]);
    }

    private static string? YesNo(bool? b) => b switch
    {
        true => "Oui",
        false => "Non",
        null => null,
    };
}
