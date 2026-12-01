# ProdKeeper

ProdKeeper is a Windows desktop control panel for maintaining deployed applications. It is a native .NET 10 MAUI app built with C#, XAML, and WinUI.

## Getting started

Install the .NET 10 SDK and the .NET MAUI workload for Windows. Open `ProdKeeper.csproj` at the repository root in Visual Studio, select **Windows Machine**, and press **F5**.

To build from a Windows terminal at the repository root:

```powershell
dotnet workload restore ProdKeeper.csproj
dotnet build ProdKeeper.csproj
```

Install Git for repository operations and `sqlcmd` for SQL Server operations. Build, test, publish, and deploy commands also require the tools configured for the individual project.

## Features

- Projects, basic task editing, sprint start and close, and activity reports
- Local Git operations, GitHub Actions, pull requests, and GitHub releases
- Manual HTTP health checks, build and test commands, folder backups, and publishing
- Direct, rolling, and canary deployments with approval and optional CI checks
- SQL Server connection tests, backups, restores, and updates
- Per-environment feature flags and encrypted vault storage

Blue-green deployment, automatic rollout and rollback, backup scheduling, the full task board, DORA charts, and tray notifications remain pending.

## Import existing data

If you have an encrypted `.pkbak` from an earlier version, enter the backup's master password on the first screen and select **Import encrypted backup**. ProdKeeper creates a separate encrypted profile and retains fields for features still being ported.

## License

[MIT](LICENSE)
