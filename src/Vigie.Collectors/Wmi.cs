using System.Globalization;
using System.Management;

namespace Vigie.Collectors;

/// <summary>Small, defensive WMI/CIM helper: every failure becomes an empty result plus an error message, never an exception.</summary>
public static class Wmi
{
    public const string Cimv2 = @"root\cimv2";
    public const string Storage = @"root\Microsoft\Windows\Storage";
    public const string RootWmi = @"root\wmi";
    public const string StandardCimv2 = @"root\StandardCimv2";

    public sealed record QueryResult(IReadOnlyList<ManagementBaseObject> Rows, string? Error);

    public static QueryResult Query(string scope, string wql, TimeSpan? timeout = null)
    {
        try
        {
            var options = new System.Management.EnumerationOptions { Timeout = timeout ?? TimeSpan.FromSeconds(15), ReturnImmediately = false };
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options);
            var rows = new List<ManagementBaseObject>();
            foreach (var o in searcher.Get())
            {
                rows.Add(o);
            }

            return new QueryResult(rows, null);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            return new QueryResult([], "Accès refusé (droits administrateur requis).");
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new QueryResult([], ex.Message.Trim());
        }
    }

    public static IReadOnlyList<ManagementBaseObject> Rows(string scope, string wql) => Query(scope, wql).Rows;

    public static object? Raw(this ManagementBaseObject o, string property)
    {
        try
        {
            return o[property];
        }
        catch (ManagementException)
        {
            return null;
        }
    }

    public static string? Str(this ManagementBaseObject o, string property)
    {
        var v = o.Raw(property);
        return v switch
        {
            null => null,
            string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
            string[] a => a.Length == 0 ? null : string.Join(", ", a),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString(),
        };
    }

    public static long? Long(this ManagementBaseObject o, string property)
    {
        var v = o.Raw(property);
        if (v is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt64(v, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    public static bool? Bool(this ManagementBaseObject o, string property) => o.Raw(property) is bool b ? b : null;

    public static DateTimeOffset? Date(this ManagementBaseObject o, string property)
    {
        var s = o.Str(property);
        if (s is null)
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(s));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public static string DecodeUInt16String(object? raw) =>
        raw is ushort[] chars ? new string([.. chars.TakeWhile(c => c != 0).Select(c => (char)c)]).Trim() : string.Empty;
}

public static class Units
{
    public static string Bytes(double bytes)
    {
        string[] u = ["o", "Ko", "Mo", "Go", "To", "Po"];
        var i = 0;
        while (Math.Abs(bytes) >= 1024 && i < u.Length - 1)
        {
            bytes /= 1024;
            i++;
        }

        return bytes.ToString(i == 0 ? "0" : bytes >= 100 ? "0" : "0.#", CultureInfo.GetCultureInfo("fr-FR")) + " " + u[i];
    }

    public static string Number(double value, string format = "0.#") => value.ToString(format, CultureInfo.GetCultureInfo("fr-FR"));
}
