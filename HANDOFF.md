# MementoMori Headless CLI Reroller — Handoff & Verification Summary

- **Branch**: `ao/bd2db3e4`
- **Target**: EU World `5012` (13-step guest flow, no tutorial skip, `>= 2500ms` global cap on `AUTH_BASE` requests shared across workers, `0ms` default with no floor for game-API requests, `auth/addSnsAccount` `SnsType.OrtegaId` linking)
- **Build Status**: Clean (`dotnet build MementoMori.Api/MementoMori.Api.csproj --no-restore` -> `0 Error(s)` on .NET 10 SDK `10.0.405`)
- **Live Verification Status**:
  - **1-attempt World 5012 pass (`0ms` game-API delay + `2500ms` global `AUTH_BASE` cap, `LimitedLoginBonus` skipped, tickets-only)**: `Exit Code 0`, all steps + `auth/addSnsAccount` `OrtegaId` linking (`DataLinkageMap[OrtegaId]=True, IsDataLinkage=True, Verified=True`) in `41.67s` (`111` HTTP requests, `avg 379ms/req`, `4` `AUTH_BASE` requests), with structured BEFORE/AFTER Platinum Gacha diamond and gacha ticket snapshot lines verified (`Free=520 -> 520`, `GachaTicket(2) x23 -> x0`).
  - **2-worker concurrent pass (`--concurrency 2 --max-attempts 2 --test-link`)**: `Exit Code 0`, `2/2` attempts succeeded in `51.89s` (`avg 48.70s/attempt`, `8` global `AUTH_BASE` requests, both `Verified=True`).

---

## 1. Files Added / Modified

### Added Ortega DTOs (`MementoMori.Ortega/Share/Data/ApiInterface/`)
- `Auth/AddSnsAccountRequest.cs` & `Auth/AddSnsAccountResponse.cs` (`[OrtegaAuth("auth/addSnsAccount", true, false)]`)
- `Quest/MapBuildingRequest.cs` & `Quest/MapBuildingResponse.cs` (`[OrtegaApi("quest/mapBuilding", true, false)]`)
- `Tutorial/ClearTutorialRequest.cs` & `Tutorial/ClearTutorialResponse.cs` (`[OrtegaApi("tutorial/clearTutorial", true, false)]`)
- `Tutorial/OpenContentRequest.cs` & `Tutorial/OpenContentResponse.cs` (`[OrtegaApi("tutorial/openContent", true, false)]`)
- `Tutorial/SkipTutorialRequest.cs` & `Tutorial/SkipTutorialResponse.cs` (`[OrtegaApi("tutorial/skipTutorial", true, false)]`)

### Modified / Added in `MementoMori.Api/`
- `Infrastructure/MeMoriHttpClientHandler.cs`: Added `SharedRequestThrottle` for global `AUTH_BASE` (`AuthBaseUri`) `>= 2500ms` throttling shared across concurrent workers, while keeping per-handler `MinRequestDelayMs` + `RequestDelayJitterMs` (`0ms` default, no floor) for game-API requests and `RequestCount` tracking inside `_semaphoreSlim`.
- `Infrastructure/NetworkManager.cs`: Added `ConfigureRequestDelay(int minDelayMs, int jitterMs = 0, SharedRequestThrottle? authBaseThrottle = null)`, disabled `Game:AutoRequestDelay` fallback when explicitly configured, and added `HttpStatusException` (capturing `StatusCode`, `RequestUri`, and `RetryAfter` on non-success HTTP responses).
- `Program.cs`: Early `--reroll` CLI dispatch after `MasterDataService.SyncMasterDataAsync()` (forces `enUS` text resources, skips Kestrel/Quartz/`AutoLoginService`/`RewardTracker`, exits cleanly with status code).
- `Reroll/RerollModels.cs`: Rule, attempt result (including `HttpStatusCode`, `RetryAfter`, and `IsRateLimited`), live rate summary, `GachaTicketBalance`, `PullResourceSnapshot`, and JSONL output models.
- `Reroll/RerollOptions.cs`: CLI parser (`--world`, `--delay-ms` defaulting to `0` with no floor, `--jitter-ms`, `--target`, `--near-miss`, `--max-attempts`, `--concurrency`, `--max-consecutive-403` defaulting to `5`, `--max-consecutive-errors` defaulting to `10`, `--test-link`, `--output`, `--help`) + dynamic character name resolution against `CharacterTable` & English `TextResourceTable`.
- `Reroll/RerollSession.cs`: Full 13-step guest flow (stages `1-1`..`2-1`, `battle/auto` + `battle/nextQuest`, `tutorial/openContent`, `tutorial/clearTutorial` with `FooterGacha` post-`GiveGachaTicket` pacing & `UncaughtException` single retry, Town 1 & Town 2 `quest/mapBuilding`, Illya Lv2 + gear equip + Iris Lv11 + Illya memory story + Rosalie Lv11, Tutorial 10x Gacha `case=19`, Missions, `user/getMypage`, Presents, Monthly Login Bonus — `LimitedLoginBonus` intentionally skipped, BEFORE/AFTER resource snapshots, Platinum Gacha `case=20 -> case=1` tickets-only with `allowDiamonds: false` + `gacha/getLotteryItemList`, duplicate counting across roster/draws/shards, and `auth/createAccessToken` + `auth/addSnsAccount`), plus `HttpStatusException` capture in `RunAsync`.
- `Reroll/RerollCircuitBreaker.cs`: Thread-safe shared circuit breaker coordinating 403/429 cooldowns, single-worker half-open probes, general-error backoff, and hard-trip cancellation.
- `Reroll/RerollRunner.cs`: Multi-worker runner (`--concurrency N` with isolated DI scope, transient `NetworkManager`, unique `OrtegaUuid`, and shared global `>= 2500ms` `AUTH_BASE` throttle across workers and comeback verification), staggered worker start, `RerollCircuitBreaker` integration (exit code `2` on trip), shared stop-on-target-hit cancellation, thread-safe JSONL output append, and summary printer.

---

## 2. Live World 5012 Verification Measurements

- **App / Master Version**: `AppVersion=5.4.2`, `MasterVersion=1797485402037`
- **Wall-Clock Duration (1 reroll @ 0ms game-API default + 2500ms global `AUTH_BASE` cap)**: **`41.67s` (`00:41.67`)**, `111` HTTP requests (`avg 379ms/req`), `4` `AUTH_BASE` requests
- **Wall-Clock Duration (2 concurrent workers, 2 attempts)**: **`51.89s` (`00:51.89`)**, `avg 48.70s/attempt`, `115` HTTP requests each, `8` global `AUTH_BASE` requests (`2/2` succeeded & `Verified=True`)
- **All 13 Steps Status**: Passed cleanly (`1-1` through `2-1`, Town 1 & Town 2 `quest/mapBuilding`, Illya memory story `storyId=7`, Tutorial 10x `case=19`, Missions, `user/getMypage`, Presents, Monthly Login Bonus (`LimitedLoginBonus` intentionally skipped), Platinum Gacha `case=20 -> case=1`, `auth/createAccessToken` + `auth/addSnsAccount`)
  - *Note*: `RerollMissionGroups` queries only `Main` + `Beginner` at `Pre-2-1` and only `Main` afterward (`Post-2-1`, `Post-Platinum-Pull`), eliminating ~12 extra HTTP requests per attempt and `MissionNotOpenMission` log noise while keeping all 23 Platinum tickets and 520 Free Diamonds.
- **Exact Diamonds & Gacha Tickets BEFORE Platinum Gacha** (after claiming Missions, Presents, and Monthly Login Bonus; `LimitedLoginBonus` skipped):
  - **Diamonds**: `Free = 520`, `Paid = 0`, `Total = 520` (`20` Illya memory story + `400` Main Missions + `100` Beginner Missions)
  - **Gacha Tickets (`Total = 23`)**:
    - `GachaTicket(2)` — **Ticket of The Cursed** (Platinum Gacha): **`23`** (`3` from Main Missions + `20` from Presents; `10` earlier tutorial tickets were consumed on Tutorial 10x `case=19`)
    - `GachaTicket(3)` (Element banners): **`0`**
    - `GachaTicket(8)` (*Prayer of Beginnings*): **`0`**
- **Exact Diamonds & Gacha Tickets AFTER Platinum Gacha** (`23` Platinum pulls using tickets only — `0` diamonds spent: `10x` on `case=20` with `10` tickets + `10x` on `case=1` with `10` tickets + `3x1` on `case=1` with `3` tickets):
  - **Diamonds**: `Free = 520`, `Paid = 0`, `Total = 520` (`0` Free Diamonds spent)
  - **Gacha Tickets (`Total = 0`)**:
    - `GachaTicket(2)` — **Ticket of The Cursed**: **`0`** (`23` spent)
- **Total Pulls Observed**: `23` Platinum Gacha pulls + `10` Tutorial Gacha pulls (`33` total). Live trial pulled `Merlyn x1` (`Targets: Florence=0, Merlyn=1`), `Amour x1`, `Fenrir x1`, `Natasha x1`.
- **Live Platinum Gacha Drop Rates** (`gacha/getLotteryItemList` on *Prayer of The Cursed*):
  - Pool: `38` total entries, `22` SR characters, `4.46%` total SR rate (`0.0446`; rarity breakdown: `N = 0.5177`, `R = 0.4377`, `SR = 0.0426` + L/D SRs).
  - **Florence (`id=8`)**: `0.00213` (`0.213%`) normal; `0.04776` (`4.776%`) on the initial 10x SR-guaranteed slot (`case=20, btn=48`).
  - **Merlyn (`id=26`)**: `0.00213` (`0.213%`) normal; `0.04776` (`4.776%`) on the initial 10x SR-guaranteed slot (`case=20, btn=48`).
- **Account Linking (`auth/addSnsAccount`, `SnsType.OrtegaId`)**: Succeeded on first call after `auth/createAccessToken` (`DataLinkageMap[OrtegaId]=True`, `IsDataLinkage=True`, `Verified=True`; sample test output: `UserId=298149210571`, `PlayerId=881979531012`).

---

## 3. Local Commands to Run & Resume

### Pull branch & build (.NET 10 SDK required)
```bash
git fetch origin ao/bd2db3e4
git checkout ao/bd2db3e4
dotnet build MementoMori.Api/MementoMori.Api.csproj
```

### Single-attempt verification (with BEFORE/AFTER resource snapshot logging + `--test-link`)
```bash
dotnet run --project MementoMori.Api --no-build -- \
  --reroll --world 5012 --max-attempts 1 --test-link
```

### Launch rate-limit-safe concurrent hunt locally (recommended pacing)
```bash
dotnet run --project MementoMori.Api --no-build -- \
  --reroll --world 5012 --concurrency 2 --delay-ms 400 \
  --target "Florence:3,Merlyn:1" \
  --near-miss "Florence:1,Merlyn:1|Florence:2" \
  --output reroll-hits.jsonl
```

### Rate-Limit (HTTP 403/429) Backoff & Shared Circuit Breaker
- **Recommended pacing**: Use `--concurrency 2 --delay-ms 400` (with the global `>= 2500ms` `AUTH_BASE` cap) to reduce WAF/rate-limit pressure on `prd1-eu1-api.mememori-boi.com`.
- **403/429 wave backoff schedule**: Concurrent non-probe 403/429 failures during an already-active pause are deduplicated into a single wave (extending only if a larger `Retry-After` is returned). Each wave pauses all workers for `120s` -> `300s` -> `600s` -> `900s` cap (`+0..15s` jitter), or `Retry-After` up to `1800s`.
- **Half-open single probe**: When a cooldown expires while `waves > 0`, only one worker is admitted through a `TaskCompletionSource` probe gate while sibling workers wait. A probe success resets counters and closes the breaker (waking waiters with a small stagger); another 403/429 escalates to the next wave cooldown.
- **General error backoff**: Non-cancelled non-403/429 failures apply a short shared backoff (`5s` -> `15s` -> `60s`) before hard-tripping.
- **Abort flags & exit code**:
  - `--max-consecutive-403 <int>` (default `5`, `>= 0`; `0` disables abort)
  - `--max-consecutive-errors <int>` (default `10`, `>= 0`; `0` disables abort)
  - When either threshold trips, the runner cancels active workers, prints `Circuit Breaker Tripped: <reason>` in the summary, and exits with code `2`.

### Notes for Optional Follow-up
- `LimitedLoginBonus` claiming is intentionally skipped in `ClaimLoginBonusesAsync` so event-only `Ticket of The Cinders` (`GachaTicket(15)`) for banner `case=51001` are not claimed during Platinum Gacha rerolls (`BEFORE` -> `AFTER` tickets stay `GachaTicket(2) 'Ticket of The Cursed' x23 -> x0`, `Total=23 -> 0`).
- Platinum Gacha is tickets-only (`allowDiamonds: false` in `PullPlatinumGachaAsync`), leaving all `520` Free Diamonds unspent (`BEFORE: Free=520`, `AFTER: Free=520`, `23` Platinum + `10` Tutorial = `33` total pulls). If you ever want to claim/spend `GachaTicket(15)` on `case=51001` or spend Free Diamonds on Platinum pulls, inspect `case=51001` via `gacha/getLotteryItemList` or toggle `allowDiamonds: true`.
