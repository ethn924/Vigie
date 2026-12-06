using Vigie.Core.Operations;
using Vigie.Service;

// Read-only service: it exposes sensors and logs that need system rights, and never changes anything.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = ServiceProtocol.ServiceName);
builder.Services.AddSingleton<HardwareSensors>();
builder.Services.AddSingleton<DiskHealthReader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HardwareSensors>());
builder.Services.AddHostedService<PipeServer>();

var host = builder.Build();
host.Run();
