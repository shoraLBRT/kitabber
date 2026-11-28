// Applies database migrations of every module and switches feature flags (ADR-0125):
// `dotnet run --project backend/src/Migrator [migrate|status|rollback <schema>|flags [set <name> on|off]]`.
return await Platform.Migrator.MigratorApp.RunAsync(args, Console.Out, Console.Error);
