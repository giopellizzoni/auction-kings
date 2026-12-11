using AuctionKings.Application;
using AuctionKings.BackgroundWorkers;
using AuctionKings.Infrastructure;
using AuctionKings.Infrastructure.Realtime;
using Microsoft.Extensions.Hosting;

DotNetEnv.Env.TraversePath().Load(".env.local");

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddWorkerOptions(builder.Configuration);

// The worker hosts no SignalR: it hands real-time notifications to the API through a Redis Stream.
builder.Services.AddRealtimeStreamPublisher();

builder.Services.AddBackgroundWorkers();

var host = builder.Build();
await host.RunAsync();
