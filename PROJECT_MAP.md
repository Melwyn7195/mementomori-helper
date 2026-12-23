# Project Map

## Tech Stack & Entry Points
- **Backend / Core**: .NET 10 (`MementoMori.Api` with ASP.NET Core, SignalR, Quartz.NET, FreeSql/SQLite, TypeGen) & .NET 9 (`MementoMori`, `MementoMori.WebUI` Blazor Server + MudBlazor, `MementoMori.Maui` MAUI Blazor Hybrid).
- **Frontend (`web/`)**: React 19, TypeScript 5.9, Vite 7, Tailwind CSS v4, Radix UI, Zustand, Axios, SignalR, Dexie.
- **API Entry Point**: `MementoMori.Api/Program.cs` (REST API, SignalR hubs, Quartz jobs, CLI `--reroll` / `--export-rpc` modes).
- **Web Entry Point**: `web/src/main.tsx` -> `web/src/App.tsx` (modern React SPA served alongside or against `MementoMori.Api`).
- **Legacy / Desktop / CLI Entry Points**: `MementoMori.WebUI/Program.cs` (Blazor WebUI), `MementoMori.Maui/MauiProgram.cs` (MAUI app), `MementoMori.AssetDownloader/Program.cs` (asset sync worker).

## Top-Level Directories & Core Files

### `MementoMori.Api/` — Modern ASP.NET Core Backend & Automation Server
- `Program.cs`: Configures DI, SQLite/FreeSql, Quartz scheduler, SignalR, Swagger/OpenAPI, and CLI modes (`--reroll`, `--export-rpc`).
- `Controllers/`: REST endpoints for accounts, auth, battles, characters, equipment, gacha, guild, items, local raid, missions, PvP, shop, and autopilot.
- `Services/`: Business logic for account management, game API orchestration, asset caching, battle logs, master data, and real-time notifications.
- `Autopilot/`: Automated progression engine, team/tier evaluation (`tierlist.default.json`), and scheduled decision loops.
- `Jobs/`: Quartz.NET scheduled jobs for daily/hourly tasks, PvP, Legend League, local raids, guild raids, and shop/gacha automation.
- `Handlers/`: SignalR and MagicOnion handlers (including `LocalRaid/` room/notification handling).
- `Infrastructure/Database/`: SQLite database context, repositories, and persistence setup.
- `Reroll/`, `Freebies/`, `Import/`: Account reroll CLI runner, freebie/gift redemption, and account/config import utilities.
- `Models/`, `TypeGen/`, `Middleware/`, `Extensions/`, `Utils/`: DTOs, TypeGen spec (`OrtegaGenerationSpec.cs`) for TS generation, auth/error middleware, and helpers.

### `web/` — React + TypeScript Frontend SPA
- `src/pages/`: Page views for Dashboard, Accounts, Automation, Autopilot, Battle, BattleLog, Characters, Equipment, Friends, Gacha, Guild, Items, Missions, PhantomTemple, PVP, Settings, Shop, TeamTiers, TimeSpaceCave, Tower, WishingFountain.
- `src/components/`: Feature UI modules (`account/`, `autopilot/`, `battle-log/`, `character/`, `equipment/`, `items/`, `layout/`, `localRaid/`, `pvp/`, `settings/`, `shop/`, etc.) and `ui/` Radix primitives.
- `src/api/`: Axios/generated API clients and SignalR integration (`src/api/generated/` synced via `pnpm generate-types`).
- `src/store/`: Zustand state stores (`accountStore`, `authStore`, `localization-store`, `logStore`, `masterStore`, `userStore`).
- `src/hooks/` & `src/lib/`: Custom React hooks (battle replay, master data, translation, time manager) and utilities (IndexedDB via Dexie, cron, asset/atlas managers).
- `src/locales/`: Localization bundles (`enUS`, `jaJP`, `koKR`, `zhCN`, `zhTW`).

### `MementoMori/` — Shared Game Client & Automation Core Library
- `Funcs/`: Core game-action implementations (Auth, Battle, BountyQuest, Character, DungeonBattle, Equipment, Gacha, Guild, LocalRaid, Mission, Pvp, Shop, etc.).
- `Jobs/`: Legacy/shared Quartz jobs for automated daily/hourly tasks, PvP, guild defense/raids, and shop/gacha.
- `MagicOnion/` & `NetworkInterceptors/`: Real-time gRPC/MagicOnion receivers and HTTP/battle-log interceptor pipeline.
- `Option/` & `Utils/`: Configuration models (`AccountInfo`, `GameConfig`, `PlayerOption`) and battle simulation/power/formation calculators.
- `MementoNetworkManager.cs`, `AccountManager.cs`, `BattleLogManager.cs`, `TimeManager.cs`: Core session, HTTP, logging, and server-time synchronization managers.

### `MementoMori.Ortega/` — Game Protocol, Master Data & Shared Models
- `Network/` & `Share/MagicOnionShare/`: Game server API clients, MagicOnion interfaces, requests, and responses.
- `Share/Master/` & `Share/Data/`: Master table definitions (`*MB`, `*Table`), game DTOs, and calculators.
- `Share/Enums/` & `Common/`: Shared game enumerations, constants, and common utilities.

### `MementoMori.Common/` — Cross-Project Utilities
- `Localization/` & `CustConverters/`: Resource localization helpers and custom JSON converters.
- `AsyncSemaphore.cs`, `Services.cs`: Shared concurrency primitives and DI service registration helpers.

### `MementoMori.WebUI/`, `MementoMori.BlazorShared/`, `MementoMori.Maui/`, `MementoMori.Android/` — Legacy Blazor & Mobile Clients
- `MementoMori.BlazorShared/`: Shared Razor components, pages, ViewModels, and MudBlazor UI used by both WebUI and MAUI.
- `MementoMori.WebUI/`: Blazor Server web host (`Program.cs`, `Dockerfile`).
- `MementoMori.Maui/` & `MementoMori.Android/`: .NET MAUI cross-platform wrapper and Android foreground `ServerService` host.

### `MementoMori.AssetDownloader/` — Game Asset Downloader
- `Program.cs` & `AssetDownloader.cs`: Standalone .NET worker/Docker service for downloading and syncing game assets (including `AList/` integration).

### Supporting Directories & Root Files
- `docs/`: Game feature coverage tracking (`game-coverage.json`, `game-coverage.md`, `GAPS.md`).
- `examples/docker-compose/`: Sample Docker Compose deployment and user configuration (`appsettings.user.json`).
- `scripts/` & `tools/`: Locale maintenance (`locale-tools.mjs`), release notes (`release-notes.mjs`), and coverage analysis (`game_coverage.py`).
- `refs/`: Git submodules/references (`elecho.gocqhttpsdk`).
- `.github/`: Issue templates and CI/CD workflow (`workflows/publish-dev.yml`).
- Root configs & scripts: `MementoMori.sln`, `global.json` (.NET 10 SDK), `docker-compose.yml`, `build-release.sh`, `build_docker_*.sh`, `deploy.sh`, `updater.sh`/`.ps1`, `HANDOFF.md`, `CHANGELOG.md`, `readme.md`, `readme.en.md`.

## Tests
- No automated unit or integration test suite is present in the repository; `MementoMori.Api/MementoMori.Api.http` provides manual HTTP test requests.
