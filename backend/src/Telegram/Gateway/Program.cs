// The Telegram gateway (ADR-0236): receives the events of the bridge's bot and passes them to the core through the queue.
using var host = Platform.Telegram.Gateway.GatewayHost.CreateBuilder(args).Build();
await host.RunAsync();
