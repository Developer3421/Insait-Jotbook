# Insait Jotbook

Personal space for folders and notebooks. Create nested folders, then keep
notebooks with text, code, drawings and PDF pages inside.

## Screenshots

![Insait Jotbook, home page with folders and notebooks](Screenshot%202026-11-27%20000513.png)

![Insait Jotbook, notebook page](Screenshot%202026-11-27%20003249.png)

## Features

- Nested folders and notebooks with search
- Lined, grid and blank notebook styles
- Pages with text, code, drawings and PDFs
- Ukrainian and English interface
- User accounts with a storage quota (shown in the sidebar)

## Tech stack

- .NET 11, ASP.NET Core Razor Pages
- LiteDB (embedded NoSQL database, single file, no separate server)

## Requirements

- [.NET 11 SDK](https://dotnet.microsoft.com/download)

## Create your account env file

Accounts are **not** stored in the repository. The app reads every
`*.env` file in `Smallnotebooks/accounts/` when it starts and reloads them
automatically (about once per second) when they change. One file = one user;
the file name selects the storage quota: `creator.env` and `mom.env` → 20 GB,
`demo.env` → 2 GB, any other name → 2 GB.

Create `Smallnotebooks/accounts/creator.env` with these keys:

```dotenv
ID=creator
USERNAME=creator
DISPLAY_NAME=Creator
PASSWORD=change-me
```

`PASSWORD` is hashed by the app at startup; you can also supply a legacy
`PASSWORD_SHA256=<64 hex chars>` instead (used once, then upgraded). A file
with an empty `USERNAME` is treated as an empty template and is skipped.

PowerShell:

```powershell
New-Item -ItemType Directory -Force -Path "Smallnotebooks/accounts"
@"
ID=creator
USERNAME=creator
DISPLAY_NAME=Creator
PASSWORD=change-me
"@ | Set-Content -Encoding utf8 "Smallnotebooks/accounts/creator.env"
```

Linux / macOS:

```bash
mkdir -p Smallnotebooks/accounts
cat > Smallnotebooks/accounts/creator.env <<'EOF'
ID=creator
USERNAME=creator
DISPLAY_NAME=Creator
PASSWORD=change-me
EOF
```

Never commit these files. `.gitignore` excludes `accounts/`, `*.env`,
`App_Data/` (database, uploaded files and data-protection keys) and build
output, so local secrets and user data stay on your machine/server.

## Data directory

- Development: defaults to `Smallnotebooks/App_Data` (created automatically,
  ignored by git).
- Production: set `Storage:DataDir` in
  `Smallnotebooks/appsettings.Production.json` to a writable directory
  **outside** the application code directory, for example:

```json
{
  "Storage": {
    "DataDir": "/var/lib/smallnotebooks"
  }
}
```

The app refuses to start in Production if this setting is missing or points
inside the app folder. Behind a reverse proxy, set the proxy addresses in
`ForwardedHeaders` (`KnownProxies` / `KnownNetworks`).

## Build and run locally

```bash
dotnet restore Smallnotebooks/Smallnotebooks.csproj
dotnet build Smallnotebooks/Smallnotebooks.csproj -c Release
dotnet run --project Smallnotebooks/Smallnotebooks.csproj
```

Then open **https://localhost:7093** (HTTP redirects to HTTPS; cookies are
issued with `Secure`, so use the HTTPS URL).

## Publish for a server

```bash
dotnet publish Smallnotebooks/Smallnotebooks.csproj -c Release -o publish
```

Copy the `publish` folder to the server, create `publish/accounts/*.env`
there (step above) and configure `appsettings.Production.json`. Run the app
with `dotnet Smallnotebooks.dll` from the published folder, or behind a
systemd service / reverse proxy.
