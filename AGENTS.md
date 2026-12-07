# AGENTS.md

.NET 10 modular monolith serving air-quality data (OpenAQ + Nominatim geocoding). The Angular frontend lives in the sibling repo `../modular-monolith-frontend`.

## Setup & commands
Tooling is managed by [mise](https://mise.jdx.dev) (`mise.toml`); run `mise install` first.

- `mise run build` – restore + build `AirQuality.sln`
- `mise run test` – `dotnet test` (xunit tests in `AirQuality.OpenAQ.Tests`, EF Core InMemory, no network)
- `mise run run` – start local Postgres (`db` task, docker/podman) and run the API on http://localhost:5000
- `mise run up` / `down` – docker compose stack (needs secret files in `../secrets/`)

Don't run two `dotnet` builds concurrently; they lock the same `bin/` files.

## Layout
- `AirQuality.Api` – host: `Program.cs`, FastEndpoints in `Endpoints/` (one file group per endpoint: request, response, validation, handler)
- `AirQuality.OpenAQ` / `AirQuality.Geocoding` – feature modules (services, EF Core `DbContext`, repositories), each registered via an `Add<Module>ModuleServices` extension
- `*.Contracts` – public DTOs/commands/events a module exposes. Modules must only reference each other through `*.Contracts`, never module internals
- `AirQuality.Shared` – cross-cutting code (e.g. `DbInitializerHostedService`)

## Conventions
- Stack: FastEndpoints (+ Swagger), EF Core with Npgsql, Serilog. Each module has its own database/DbContext.
- Nullable reference types are on; the build currently has many CS86xx warnings – don't add new ones.
- Config comes from Docker-style secrets read with `AddKeyPerFile("/run/secrets")`; keys are `connection_strings_open_aq`, `connection_strings_geocoding`, `openaq_api_key`, `nominatim_user_agent`, `nominatim_referer`. Locally, mise env vars and an optional git-ignored `.env` supply them. Never commit secrets.
- The frontend generates its API client from this API's Swagger. If you change endpoint request/response shapes, tell the user the frontend `swagger.json` needs refreshing (`mise run openapi` there).
