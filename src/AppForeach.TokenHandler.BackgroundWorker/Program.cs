using AppForeach.TokenHandler.BackgroundWorker;

var builder = Host.CreateApplicationBuilder(args);

if (!ExpiringTokensRefreshWorkerExtensions.IsEnabled(builder.Configuration))
{
    return;
}

builder.Services.AddExpiringTokensRefreshWorker(builder.Configuration);

var host = builder.Build();
host.Run();
