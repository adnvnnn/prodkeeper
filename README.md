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
- Manual HTTP health checks, build and test commands, and folder backups
- Publish writes a folder or ZIP. Use `"{output}"` as the output directory argument in cmd or PowerShell. For ZIPs, ProdKeeper archives the temporary output folder.
- Deploy can use an existing file or folder, publish first, or run independently. Use `"{output}"` in the dry run or deploy command for the selected file, folder or ZIP.
- Use placeholders as separate arguments. ProdKeeper inserts quoted values directly. Replace old `PUBLISH_DIR` and `PUBLISH_OUT` references with `{output}`. Custom environment variables no longer apply to Publish or Deploy.
- Publish also accepts `{name}` and `{stamp}`. Deploy accepts `{name}`, `{strategy}`, `{environment}`, `{url}`, `{branch}`, `{commit}` and `{version}` when available. Rolling commands can use `{batch}` and `{batches}`. Canary commands can use `{step}` and `{percent}`.
- Direct, rolling, and canary deployments with approval and optional CI checks
- SQL Server connection tests, backups, restores, and updates
- Per-environment feature flags and encrypted vault storage

Blue-green deployment, automatic rollout and rollback, backup scheduling, the full task board, and DORA charts remain pending.

## Import existing data

On first run, ProdKeeper checks the Windows roaming app data directory for the previous profile. Enter the previous master password and select **Unlock and import**. For a profile stored elsewhere, use **Find previous profile** and select its `security.json` alongside `vault.enc` and, when present, `data.enc`. ProdKeeper leaves the original files in place.

If you already created a profile in the new app, unlock it and choose **Settings → Import previous profile**. An encrypted copy of the active profile is saved before replacement.

If you have an encrypted `.pkbak` from an earlier version, enter the backup's master password on the first screen and select **Import encrypted backup**. ProdKeeper creates a separate encrypted profile and retains fields for features still being ported.

## License

[MIT](LICENSE)
