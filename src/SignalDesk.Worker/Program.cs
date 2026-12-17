using SignalDesk.Worker;

// Echo's background jobs live here: news collection (Day 3), avatar renders (Day 6),
// video composition (Day 7) and publishing (Days 9–10). Day 1 only proves the host runs.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<HeartbeatService>();

builder.Build().Run();
