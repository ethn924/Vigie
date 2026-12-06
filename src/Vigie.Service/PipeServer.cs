using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Vigie.Collectors.Machine;
using Vigie.Core.Operations;

namespace Vigie.Service;

/// <summary>
/// Answers the app on \\.\pipe\Vigie.Service.v1. Fixed read-only commands only: anything else gets an error line.
/// Any signed-in user may read (the data is the same Task Manager or HWiNFO would show); nobody can make the service write.
/// </summary>
public sealed class PipeServer(HardwareSensors sensors, DiskHealthReader disks, ILogger<PipeServer> log) : BackgroundService
{
    private const int MaxClients = 4;
    private static readonly string Version =
        typeof(PipeServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    private readonly SemaphoreSlim _slots = new(MaxClients);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                await _slots.WaitAsync(stoppingToken).ConfigureAwait(false);
                pipe = NamedPipeServerStreamAcl.Create(ServiceProtocol.PipeName, PipeDirection.InOut, MaxClients, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, Security());
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                var client = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(client, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                _slots.Release();
                log.LogWarning(ex, "Canal du service en échec");
                await Task.Delay(1000, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return s;
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            using (pipe)
            using (var reader = new StreamReader(pipe, ElevatedProtocol.Encoding, false, 1024, leaveOpen: true))
            await using (var writer = new StreamWriter(pipe, ElevatedProtocol.Encoding, 4096, leaveOpen: true) { AutoFlush = true })
            {
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    // A command is a short word; a longer line is not a Vigie client.
                    var answer = line.Length > 32 ? Error("Commande refusée.") : Answer(line.Trim());
                    await writer.WriteLineAsync(answer).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Client gone.
        }
        finally
        {
            _slots.Release();
        }
    }

    internal string Answer(string command)
    {
        object reply = command switch
        {
            ServiceProtocol.Info => new ServiceStatus(Version, sensors.Active, sensors.Note, HardwareSensors.PawnIoPresent(), sensors.StartedAt),
            ServiceProtocol.Sensors => Sensors(),
            ServiceProtocol.Disks => disks.Read(),
            ServiceProtocol.Boots => Boots(),
            _ => new { error = "Commande inconnue." },
        };
        return JsonSerializer.Serialize(reply, reply.GetType(), ServiceProtocol.Json);
    }

    private ServiceSensors Sensors()
    {
        var (at, readings) = sensors.Latest();
        return new ServiceSensors(at == default ? DateTimeOffset.Now : at, readings, sensors.Active ? null : sensors.Note);
    }

    private static ServiceBoots Boots()
    {
        var errors = new List<string>();
        var list = EventDiagnostics.BootTimes(30, errors);
        return new ServiceBoots(DateTimeOffset.Now, [.. list.Select(b => new ServiceBoot(b.At, b.Seconds))], errors.Count == 0 ? null : string.Join(" ; ", errors));
    }

    private static string Error(string message) => JsonSerializer.Serialize(new { error = message }, ServiceProtocol.Json);
}
