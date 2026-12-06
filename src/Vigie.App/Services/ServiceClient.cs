using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.App.Services;

/// <summary>Talks to Vigie.Service when it is installed and running. Everything works without it, with less data.</summary>
public sealed class ServiceClient : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private Task? _loop;

    public MonitorSnapshot? Latest { get; private set; }

    public ServiceStatus? Status { get; private set; }

    public bool Connected => _pipe?.IsConnected == true;

    public void Start() => _loop ??= Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (!Connected)
                {
                    await ConnectAsync().ConfigureAwait(false);
                    Status = await AskAsync<ServiceStatus>(ServiceProtocol.Info).ConfigureAwait(false);
                }

                var sensors = await AskAsync<ServiceSensors>(ServiceProtocol.Sensors).ConfigureAwait(false);
                if (sensors is not null)
                {
                    Latest = sensors.ToSnapshot();
                }

                await Task.Delay(1000, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                Reset();
                try
                {
                    // Not installed or stopped: try again now and then, cheaply.
                    await Task.Delay(10_000, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ConnectAsync()
    {
        Reset();
        var pipe = new NamedPipeClientStream(".", ServiceProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(1500, _stop.Token).ConfigureAwait(false);
        _pipe = pipe;
        _reader = new StreamReader(pipe, ElevatedProtocol.Encoding);
        _writer = new StreamWriter(pipe, ElevatedProtocol.Encoding) { AutoFlush = true };
    }

    public async Task<T?> AskAsync<T>(string command)
    {
        await _gate.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            if (_writer is null || _reader is null)
            {
                return default;
            }

            await _writer.WriteLineAsync(command).ConfigureAwait(false);
            var line = await _reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) ?? throw new IOException("Service déconnecté.");
            return JsonSerializer.Deserialize<T>(line, ServiceProtocol.Json);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Reset()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _pipe?.Dispose();
        _reader = null;
        _writer = null;
        _pipe = null;
        Latest = null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        Reset();
        _gate.Dispose();
    }
}
