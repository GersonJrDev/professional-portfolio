# Service Requests API

**Status:** Runnable local demo.

An original REST API for tracking internal service requests. The example below uses fictional data.

## Features

- Create, list, read, update, and delete requests.
- Move requests from Open to In Progress to Resolved. Repeating the current status is idempotent. An invalid transition returns HTTP 409.
- Validate required fields and length limits. Missing requests return HTTP 404.
- Store records in SQLite and generate an OpenAPI document.

## Architecture

ASP.NET Core Minimal API endpoints handle HTTP and validation. An injected request store owns schema initialization and parameterized SQL through Microsoft.Data.Sqlite. A database transaction keeps the status update and the missing-record check consistent.

## Run locally

Install a serviced .NET 10 SDK. Run from the repository directory.

```powershell
dotnet restore
dotnet build --no-restore
dotnet run --no-build -- --urls http://127.0.0.1:5080
```

The application creates an empty SQLite database at `requests.db`. Use `--DatabasePath <path>` to choose a different file. The OpenAPI document is at `http://127.0.0.1:5080/openapi/v1.json`.

Create a synthetic request from a second PowerShell session.

```powershell
Invoke-RestMethod http://127.0.0.1:5080/requests -Method Post -ContentType 'application/json' -Body '{"title":"Replace desk lamp","description":"Fictional facilities request"}'
```

## Integration tests

After building the default Debug configuration, run the HTTP integration script in PowerShell. It starts the API on loopback with a temporary SQLite database, checks OpenAPI and the request lifecycle, restarts the API to verify persistence, and cleans up its temporary database. Specify `-Port` if port 5088 is in use.

```powershell
& ./tests/Integration.ps1
```

## Limitations

This local demo has no authentication, authorization, or pagination. Keep it bound to loopback and use synthetic data.
