using AppForeach.TokenHandler.BackgroundWorker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddExpiringTokensRefreshWorker(builder.Configuration);

var host = builder.Build();
host.Run();
