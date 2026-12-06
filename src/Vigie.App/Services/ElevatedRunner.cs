using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;

namespace Vigie.App.Services;

/// <summary>Starts Vigie.Elevated with a UAC prompt for one transaction and relays its progress and result.</summary>
public sealed partial class ElevatedRunner : IElevatedRunner
{
    private const int UacCancelled = 1223;

    public static string? HelperPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Vigie.Elevated.exe"),
#if DEBUG
            // Development layout: sibling project output.
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Vigie.Elevated", "bin", "Debug", "net10.0-windows", "Vigie.Elevated.exe")),
#endif
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public bool Available => HelperPath() is not null;

    public Task<TransactionResult> RunAsync(TransactionPlan plan, IProgress<TransactionProgress>? progress, CancellationToken ct) =>
        RunAsync(plan, simulate: false, progress, ct);

    public async Task<TransactionResult> RunAsync(TransactionPlan plan, bool simulate, IProgress<TransactionProgress>? progress, CancellationToken ct)
    {
        var message = await ExchangeAsync(ElevatedAction.Run, plan, simulate, null, null, progress, ct).ConfigureAwait(false);
        return message.Result ?? throw new InvalidOperationException(message.Error ?? "Réponse vide de l'assistant administrateur.");
    }

    public async Task<StepResult> UndoAsync(Guid transactionId, string operationId, CancellationToken ct)
    {
        var message = await ExchangeAsync(ElevatedAction.Undo, null, false, transactionId, operationId, null, ct).ConfigureAwait(false);
        return message.Undo ?? StepResult.Fail(message.Error ?? "Réponse vide de l'assistant administrateur.");
    }

    private static async Task<ElevatedMessage> ExchangeAsync(ElevatedAction action, TransactionPlan? plan, bool simulate, Guid? undoTx, string? undoOp,
        IProgress<TransactionProgress>? progress, CancellationToken ct)
    {
        var exe = HelperPath() ?? throw new FileNotFoundException("Vigie.Elevated.exe est introuvable : réinstallez Vigie.");
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pipeName = "Vigie.Elevated." + nonce;

        // Only this user and administrators may open the pipe.
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        await using var server = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);

        var request = new ElevatedRequest(ElevatedProtocol.Version, action, nonce, pipeName, Environment.ProcessId, simulate, plan, undoTx, undoOp);
        var start = new ProcessStartInfo(exe, $"{ElevatedProtocol.RequestSwitch} {ElevatedProtocol.Encode(request)}")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        Process helper;
        try
        {
            helper = Process.Start(start) ?? throw new InvalidOperationException("L'assistant administrateur n'a pas démarré.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == UacCancelled)
        {
            throw new OperationCanceledException("Autorisation administrateur refusée.");
        }

        using (helper)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (!GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out var clientPid) || clientPid != helper.Id)
            {
                throw new InvalidOperationException("Connexion inattendue sur le canal de l'assistant : abandon.");
            }

            using var reader = new StreamReader(server, ElevatedProtocol.Encoding);
            while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                ElevatedMessage m;
                try
                {
                    m = ElevatedProtocol.Parse(line);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
                {
                    // A damaged line can only cost a progress message: keep reading until the result.
                    App.Log("Ligne illisible de l'assistant administrateur", ex);
                    continue;
                }

                switch (m.Kind)
                {
                    case ElevatedMessage.ProgressKind when m.Progress is not null:
                        progress?.Report(m.Progress);
                        break;
                    case ElevatedMessage.ResultKind or ElevatedMessage.UndoKind or ElevatedMessage.ErrorKind:
                        return m;
                }
            }

            await helper.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException($"L'assistant administrateur s'est arrêté sans résultat (code {helper.ExitCode}).");
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);
}
