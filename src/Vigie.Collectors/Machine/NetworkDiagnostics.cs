using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Vigie.Collectors.Machine;

public sealed record PingStats(string Target, string Label, int Sent, int Received, double? MinMs, double? AvgMs, double? MaxMs, double? JitterMs)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
}

public sealed record DnsTiming(string Server, string Label, bool Configured, double? MedianMs, int Failures, int Attempts);

/// <summary>User-initiated network measurements. Only ICMP echo and plain DNS queries for public names are sent.</summary>
public static class NetworkDiagnostics
{
    public static IPAddress? Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

    public static IReadOnlyList<IPAddress> ConfiguredDns() =>
        [.. NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Distinct()];

    public static async Task<PingStats> PingAsync(string target, string label, int count = 20, int intervalMs = 200, CancellationToken ct = default)
    {
        using var ping = new Ping();
        var times = new List<double>();
        for (var i = 0; i < count && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var r = await ping.SendPingAsync(target, TimeSpan.FromSeconds(2), cancellationToken: ct).ConfigureAwait(false);
                if (r.Status == IPStatus.Success)
                {
                    times.Add(r.RoundtripTime);
                }
            }
            catch (PingException)
            {
                // Counted as lost.
            }

            await Task.Delay(intervalMs, ct).ConfigureAwait(false);
        }

        double? jitter = times.Count > 1 ? times.Zip(times.Skip(1), (a, b) => Math.Abs(b - a)).Average() : null;
        return new PingStats(target, label, count, times.Count, times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Average() : null,
            times.Count > 0 ? times.Max() : null, jitter);
    }

    /// <summary>Times plain UDP DNS queries for a few common names against a resolver (median of attempts).</summary>
    public static async Task<DnsTiming> TimeDnsAsync(IPAddress server, string label, bool configured, CancellationToken ct = default)
    {
        string[] names = ["www.microsoft.com", "www.wikipedia.org", "store.steampowered.com", "www.youtube.com", "github.com"];
        var times = new List<double>();
        var failures = 0;
        using var udp = new UdpClient(server.AddressFamily);
        udp.Connect(server, 53);
        foreach (var name in names)
        {
            var query = BuildQuery(name, (ushort)Random.Shared.Next(1, ushort.MaxValue));
            var sw = Stopwatch.StartNew();
            try
            {
                await udp.SendAsync(query, ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (reply.Buffer.Length >= 12 && reply.Buffer[0] == query[0] && reply.Buffer[1] == query[1])
                {
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                else
                {
                    failures++;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                failures++;
            }
        }

        times.Sort();
        return new DnsTiming(server.ToString(), label, configured, times.Count > 0 ? times[times.Count / 2] : null, failures, names.Length);
    }

    internal static byte[] BuildQuery(string name, ushort id)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }

        bytes.AddRange([0x00, 0x00, 0x01, 0x00, 0x01]);
        return [.. bytes];
    }
}
