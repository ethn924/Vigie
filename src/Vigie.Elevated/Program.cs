using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Elevated;

/// <summary>
/// Started by Vigie with a UAC prompt for one transaction. Accepts only whitelisted operations that genuinely need
/// administrator rights, journals everything in a folder only administrators can write, and exits.
/// </summary>
internal static partial class Program
{
    private const int ExitOk = 0;
    private const int ExitNotCommitted = 2;
    private const int ExitBadRequest = 3;
    private const int ExitPipe = 4;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || args[0] != ElevatedProtocol.RequestSwitch)
        {
            Console.Error.WriteLine("Vigie.Elevated est lancé par Vigie ; il ne s'utilise pas seul.");
            return ExitBadRequest;
        }

        ElevatedRequest request;
        try
        {
            request = ElevatedProtocol.Decode(args[1]);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Requête refusée : " + ex.Message);
            return ExitBadRequest;
        }

        using var pipe = new NamedPipeClientStream(".", request.PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(15_000).ConfigureAwait(false);
            // The pipe must belong to the Vigie process that launched us, not to a look-alike.
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var serverPid) || serverPid != request.ParentProcessId)
            {
                return ExitPipe;
            }
        }
        catch (Exception)
        {
            return ExitPipe;
        }

        await using var writer = new StreamWriter(pipe, ElevatedProtocol.Encoding) { AutoFlush = true };
        // One whole line per message, never two writers at once: the app reads one JSON object per line.
        var gate = new object();
        void Send(ElevatedMessage m)
        {
            var line = ElevatedProtocol.Line(m);
            lock (gate)
            {
                writer.WriteLine(line);
            }
        }

        try
        {
            var journal = new JsonlJournal(MachineJournalPath());
            var catalog = Catalog.Create();
            var runner = new TransactionRunner(catalog, journal);
            var real = new RealSystemContext();
            ISystemContext context = request.Simulate ? new SimulatedSystemContext(real) : real;

            if (request.Action == ElevatedAction.Undo)
            {
                // Never trust a backup sent by the caller: look the committed item up in our own journal.
                var committed = journal.ReadAll().LastOrDefault(e =>
                    e.Phase == JournalPhase.Committed && e.TransactionId == request.UndoTransactionId && e.OperationId == request.UndoOperationId);
                var undo = committed is null
                    ? StepResult.Fail("Entrée introuvable dans le journal machine.")
                    : await runner.UndoAsync(committed, context, CancellationToken.None).ConfigureAwait(false);
                Send(new ElevatedMessage(ElevatedMessage.UndoKind, Undo: undo));
                return undo.Success ? ExitOk : ExitNotCommitted;
            }

            var plan = request.Plan ?? throw new InvalidOperationException("Plan absent.");
            foreach (var item in plan.Items)
            {
                var op = catalog.Create(item.OperationId, real) ?? throw new InvalidOperationException($"Opération hors liste blanche : {item.OperationId}");
                if (!op.RequiresElevation(item))
                {
                    // User-level settings must be changed in the user's own session, never from an administrator account.
                    throw new InvalidOperationException($"{item.OperationId} ne nécessite pas de droits administrateur : refusé ici.");
                }
            }

            var progress = new SyncProgress<TransactionProgress>(p => Send(new ElevatedMessage(ElevatedMessage.ProgressKind, Progress: p)));
            var result = await runner.RunAsync(plan, context, progress, CancellationToken.None).ConfigureAwait(false);
            Send(new ElevatedMessage(ElevatedMessage.ResultKind, Result: result));
            return result.Status is TransactionStatus.Committed or TransactionStatus.NothingToDo ? ExitOk : ExitNotCommitted;
        }
        catch (Exception ex)
        {
            Send(new ElevatedMessage(ElevatedMessage.ErrorKind, Error: ex.Message));
            return ExitBadRequest;
        }
    }

    /// <summary>%ProgramData%\Vigie, writable by administrators and SYSTEM only, readable by users (for the history view).</summary>
    private static string MachineJournalPath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vigie");
        var info = Directory.CreateDirectory(dir);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        info.SetAccessControl(security);
        return Path.Combine(dir, "journal-machine.jsonl");
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    /// <summary>Reports on the calling thread, in order (Progress&lt;T&gt; would post to the thread pool and reorder lines).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
