# Changelog

All notable changes to this package are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.11.0-beta.4] - 2026-12-31

### Added
- Reward-only onboarding steps: `OnboardingStep.RewardOnly` (`reward_only`) and `IsRewardOnly`. A reward-only step
  only pays: rewards a tutorial the game runs in its own code (not as onboarding steps) has the server pay once, through
  the game's `onboarding.reward` action with the step's id. It's never run as onboarding.

### Changed
- `Onboarding.Merge` leaves reward-only steps out, so the game's runner never schedules one (a root with no conditions
  would otherwise fire at once and count as onboarding progress). A built-in step or server row marked reward-only isn't
  in the manifest, a row marked reward-only never changes the built-in step of its id, and the cohort's override or
  switch-off of one is ignored. The server leaves them out of `GET /game/onboarding` already; this is the defence if
  one arrives (an older server, a kept copy). The OnboardingBuiltIn sample's runner skips them too.
- `OnboardingBuiltInManifest.Validate` names a built-in step marked `reward_only` (it's a server step, not one the build
  runs; the server refuses it).

## [0.11.0-beta.3] - 2026-12-29

### Changed
- The player-state helpers read a refusal's fields at the top of the error body, as the server now answers them
  (`{error, message, kind, need, have}` for `402 insufficient`; `current_version`, `errors`, `failed`, `until`,
  `finish_after`, `claim_id`), and still read the old `{error, message, extra: {…}}` shape. `PlaifulError.Details` is
  unchanged: it was and is the whole error body, so with the flat answers `Details["kind"]` is the kind.

### Added
- `409 already_claimed {claim_id}`: `PlayerStateErrorKind.AlreadyClaimed`, `PlayerStateErrors.IsAlreadyClaimed` and
  `PlayerStateErrors.ClaimId`. The claim was paid before by another request: treat it as done. An action's request id
  is forgotten, and a kept attempt finish or progression commit that gets it is done (logged as info, not a warning).
- `ActionResult.Rewards`: what the server picked and paid (`rewards: [{xp, currencies, items}]`, a dungeon pickup or an
  onboarding reward), a list of `RewardSummary`; empty when it picked nothing.
- `PlayerStateErrors.FinishAfter` (`409 too_fast`), `ProgressionEventResult.ClaimId` and `.AlreadyClaimed`.

## [0.11.0-beta.2] - 2026-12-28

### Fixed
- `Progression.Track(id, key)` returned null for a per-key track. The server answers it as
  `{per_key: true, keys: {<key>: {xp, level, …}}}`; the key's entry is now read from `keys` (found by Mana Burn on
  `innate_skill`).
## [0.11.0-beta.1] - 2026-12-27

A pre-release: player state, declared actions, server-issued attempts and progression for every game (PLAI-484,
PLAI-485, PLAI-486). Still client contract 0.1. The server side (`/game/player-state`, `/game/actions/*`,
`/game/attempts/*` and `/game/progression*` on each game's gateway, provisioning v26, the `player_state` declaration
part and MIDAS's `action-pricing` and `progression-curves`) is being built in PlaifulCMS and isn't deployed; this
release is built against its contract with fake transports. Until a game's gateway has the routes, a load fails
(`404`), client saves and kept finishes and commits wait on the device, and actions and attempt starts fail.

### Added

- **`Plaiful.PlayerState`**, also **`Plaiful.Player.State`** (`Plaiful.Player` assembly; the logic in `Plaiful.Core`'s
  `PlayerStateStore`). The player's state in the sections the game declares.
  - **`LoadAsync(ct)`** → `PlayerStateLoad` (`Source` `Network` or `Cache`, `IsCurrent`, `Error`, `ETag`,
    `ServerTime`, `PartVersion`, `Sections`): `GET /game/player-state`, kept on the device per player and product on
    the disk cache, revalidated with `If-None-Match` (a `304` serves the kept copy), every `next` page followed (a
    collection split across pages joined), the kept copy served offline. `TryLoadCached()` reads it with no network.
  - **`Get<T>(section)`**, `TryGet<T>`, **`Records<T>(section)`** (`PlayerStateRecord<T>`: `Id`, `Version`, `Value`),
    **`VersionOf(section)`**, `ModeOf`, `Section(section)`, `Sections`, `ServerNow`. Sections read into the game's own
    classes with Json.NET (text that looks like a date stays text; `PlayerStateClientOptions.Json` for converters).
  - **`Changed`** (`PlayerStateChange`: `Sections`, `Reason` `Load`, `Refresh`, `Local`, `Save`, `Action`, `Attempt`,
    `Progression`, `Conflict`, `Cleared`), on the main thread.
  - **`CreateSaver<T>(section, debounce)`** → `SectionSaver<T>` for `client` sections (a `server` section throws):
    `Set`, `Update`, `FlushAsync`, `Status` (`Saved`, `Pending`, `Saving`, `Offline`, `Throttled`, `Conflict`,
    `Rejected`, `AuthError`). The value shows at once; one `PUT /game/player-state/{section}` at a time with
    `expected_version`. Offline, the change is kept on disk (across restarts) and sent later with backoff, on focus and
    with the next change. `409 stale_version` reads the server's copy: already this value means saved (a lost answer);
    otherwise the server's copy replaces the device's, **`Conflict`** (`SectionConflict<T>`: `Yours`, `Server`,
    `ServerVersion`) is raised, and saving waits for `Resolve(merged)` or `ReloadAsync()`. Never overwrites blindly.
  - **`RefreshAsync(section)`**, **`PutRecordAsync` / `DeleteRecordAsync`** for client collections.
- **`Plaiful.Actions`** (`Plaiful.Actions` assembly; `ActionRunner` in `Plaiful.Core`). **`RunAsync(actionId, inputs,
  requestId = null, ct)`** → `ActionResult` (`RequestId`, `Replayed`, `Price`, `Changed`, `Balances`, `Offers`,
  `Minted`, `Raw`): `POST /game/actions/{action_id}` `{inputs, request_id}`. The request id is kept on disk until the
  server answers and reused by a run of the same action and inputs (24 hours), so a retry replays instead of charging
  twice; `Pending`, `Forget`. Never runs offline; nothing applies before the answer. The answer's sections, records,
  `changed` versions (a section changed without its value is read again), progression and balances are applied to
  the player state and the wallet.
- **`Plaiful.Attempts`** (`Plaiful.Actions` assembly; `AttemptRunner` and `AttemptOutbox` in `Plaiful.Core`).
  **`StartAsync(kind, targetId, ct)`** → `Attempt` (`Id`, `FinishAfter` and `ExpiresAt` on the device's clock from the
  answer's `server_time`, `MinDuration`, `Reward` when revealed at start, `Reused`); **`FinishAsync(attempt, success,
  ct)`** (a win before `FinishAfter` is refused locally with `too_fast`) and **`FinishWhenAllowedAsync`** (waits on the
  main thread's timer) → `AttemptResult` (`Paid`, `Rewards`, `Balances`, `CooldownUntil`, `Replayed`, `Queued`). The
  finish is written to the **attempt outbox** (a file per environment and product in
  `{persistentDataPath}/Plaiful/Attempts`) before it's sent; with no answer it's `Queued` and sent when due, after
  sign-in, on focus and after backoff (`QueuedFinishSent`); `attempt_expired` and `unknown_attempt` drop it
  (`QueuedFinishDropped`).
- **`Plaiful.Progression`** (`Plaiful.Progression` assembly; `ProgressionStore`, `ProgressionRunner` and
  `ProgressionOutbox` in `Plaiful.Core`). **`LoadAsync(ct)`** → `ProgressionSnapshot` (`GET /game/progression`; the
  device's copy with its error offline); **`Track(id)`**, `Track(id, key)`, `Tracks` (`ProgressionTrack`: `Xp`,
  `Level`, `Cap`, `NextLevelXp`, `Points`); **`Curve(id)`** (`ProgressionCurve`: `Table` or formula, `XpForLevel`,
  `LevelForXp`, for display); **`CommitAsync(events, ct)`** → `ProgressionCommitResult` (`Results` per event,
  `Balances`, `Queued`) and **`QueueCommit(events)`**, through the **progression outbox** (each commit keeps its
  request id; claims make a late send safe); **`LeveledUp`** (`ProgressionLevelUp`: `TrackId`, `From`, `To`) from any
  answer that moves a level.
- **`PlayerStateErrors`**: `KindOf(error)` → `PlayerStateErrorKind` (`Insufficient`, `PreconditionFailed`, `OnCooldown`,
  `TooFast`, `RateLimited`, `BackstopReached`, `StaleVersion`, `Invalid`, `TooLarge`, `NotDeclared`, `WalletRequired`,
  `NotProvisioned`, `Unavailable`…), `Shortfall` (`kind`, `need`, `have`), `FailedChecks`, `CooldownUntil`,
  `CurrentVersion`, `Problems`.
- `IKeptJsonStore` (`MemoryKeptJsonStore`, `FileKeptJsonStore`) for the drafts, request ids and outboxes;
  `PlayerStateJson`; `ServerClock`.
- `PlaifulStartOptions.PlayerState`, `.Actions`, `.Attempts` and `.Progression`. The new modules clear on a player
  change and send what's kept after sign-in and at start.
- The **Player state, actions, attempts and progression** sample.
- The package's version is 0.11.0-beta.1 (`package.json`, `ContractVersion.SdkVersion`).

### Changed

- `Plaiful.Wallet.BalancesChanged` is also raised with the balances an action, attempt finish or commit answers with.
- `PlayerClient` has a constructor taking the `PlayerStateClient` (the old one makes its own, with nothing kept on the
  device).

## [0.10.0-beta.1] - 2026-12-27

A pre-release: activity reports (PLAI-482) and one device at a time (PLAI-483), for every game. Still client contract
0.1. The server side (`/game/activity` and `/game/session/*` on each game's gateway, provisioning v24) is built in
PlaifulCMS and not rolled out yet; until a game's gateway has the routes, reports wait on the device
(`activity_not_provisioned` pauses sending for 10 minutes) and a claim fails (`404`).

### Added

- **`Plaiful.Activity`** (`Plaiful.Activity` assembly; the logic in `Plaiful.Core`). What the player did, for the
  Chronicle and OVID's archetype classifier.
  - **`ReportAsync(type, details = null, occurredAt = null, ct)`** and **`ReportManyAsync(reports, ct)`** →
    `PlaifulResult<ActivityReceipt>` (`Sent`, `Activities`: each report's row id, stored type and category, `UnknownTypes`,
    `Queued`, `DeferredBy`). Each report is checked with the server's rules first (type: letters, digits, spaces, `-`
    or `_`, starting with a letter, 64 at most, sent upper case with `_`; details a JSON object of 4 KiB and 8 levels at
    most); a refused one fails with `invalid_activity` and `ActivityErrors.Problems` (index, field, message) and nothing
    is kept (a batch is all or nothing). Otherwise it's kept on disk, stamped with the time when none is given, and sent
    now with any kept before it, 25 a request and under 64 KiB. Offline, a timeout, `429` or `5xx`: the result is `Ok`
    with `Queued` and the reports go later (backoff 5 s doubling to 5 minutes). Never throws for the network.
  - **`Queue(type, details, occurredAt)`**: fire and forget; the report goes with the next batch (after `FlushDelay`,
    5 s).
  - **The outbox** (`ActivityOutbox`, a file per environment and product in `{persistentDataPath}/Plaiful/Activity`):
    kept per player and only sent for that player; sent after sign-in, on focus loss and regain, after a failure's
    backoff and with the next report; bounded (`MaxOutboxItems`, 1000), dropping the oldest with a warning
    (`QueuedReportDropped`, `outbox_full`). A report the server refuses is dropped (logged) and the rest are sent; a
    `413` halves the batch; `404 activity_not_provisioned` keeps everything and pauses 10 minutes.
  - **`RecentAsync(since = null, limit = null, ct)`** → `ActivityPage` (`Activities` newest first: `ActivityId`,
    `ActivityType`, `Category`, `OccurredAt`, `Details`, `Source`, `Product`; `More`), `GET /game/activity`.
  - In development builds and the editor, a type the game's activity map doesn't name (stored as `OTHER`) is logged
    once.
- **`Plaiful.Session`** (`Plaiful.Session` assembly; the logic in `Plaiful.Core`'s `SessionKeeper`). One device at a
  time.
  - **`ClaimAsync(takeover = false, ct)`** → `PlaifulResult<SessionLease>` (`SessionId`, `HeartbeatInterval`,
    `StaleAfter`, `ServerTime`, `TookOver`), with a random per-install device id made once and kept in `PlayerPrefs`
    (never the hardware id; sent only to the claim). `SessionErrors.IsAlreadyActive` with `LastSeenSeconds` (offer
    "Play here", which claims with takeover), `IsTakeoverRateLimited` with `RetryAfterSeconds` (never waited for).
  - **The heartbeat** runs by itself at the server's interval and follows a new one from each answer. **`OnSuperseded`**:
    another device took over (stop writing, leave the game). `session_not_found` claims the lease back without a
    takeover; when that's refused, **`OnLost`** with the reason. No answer or a `5xx` keeps the lease and tries at the
    next interval. A loop's late answer about a replaced lease is ignored. `OnClaimed` reports every claim.
  - **`ReleaseAsync(ct)`**: also run on quit, on `Plaiful.Shutdown` and before `Plaiful.Auth.SignOutAsync`
    (`ReleaseOnQuit`, default true). A new player drops the old player's lease on the device.
  - **`StatusAsync(ct)`** → `SessionStatus` (`Active`, `LastSeenSeconds`, `DeviceIdPrefix`, `ClientVersion`,
    `IsThisDevice`), `GET /game/session`.
  - `State` (`None`, `Active`, `Superseded`, `Lost`), `IsActive`, `Lease`, `LastClaim`, `HeartbeatInterval`.
- `PlaifulStartOptions.Activity` and `PlaifulStartOptions.Session` (`AutoClaim`, default false: claim at start and after
  each sign-in).
- `PlaifulAuth.BeforeSignOut`, awaited by `SignOutAsync` while the token still works.
- The package's version is 0.10.0-beta.1 (`package.json`, `ContractVersion.SdkVersion`).

## [0.9.0-beta.1] - 2026-12-27

A pre-release: onboarding (the FTUE manager for every game, PLAI-480). Still client contract 0.1. The server side
(`GET /game/onboarding` on each game's gateway, the CMS's Onboarding page, `plaiful onboarding`) is being built in
PlaifulCMS and isn't deployed yet; until a game's gateway has the route it answers `404`, which the SDK reads as
"built-in steps only", so a game can ship this now.

### Added

- **`Plaiful.Onboarding`** (`Plaiful.Onboarding` assembly; the logic in `Plaiful.Core`, so `dotnet test` covers it).
  The SDK fetches, keeps, merges and tracks; deciding when a step fires and showing it stays the game's.
  - **`LoadAsync(build = Application.version, ct)`** → `PlaifulResult<OnboardingConfig>` (`Version`, `Steps` (the
    server's rows, unmerged, each with its `Origin`), `Cohort`, `Source`: `Network`, `Cache` or `BuiltInOnly`;
    `IsCurrent`, `ETag`, `Error`). One read at launch, `GET {apiBaseUrl}/game/onboarding?build=` with the player's
    token, before the first step: the player's cohort comes with it. The reply is kept on the device per player and
    build (as its text, so nothing in it changes) and revalidated with `If-None-Match` (`"v{version}-{cohort_id}"`); a
    `304` serves it. Offline, refused or unreadable: the kept copy, else built-in only. A `404` (the game has no
    onboarding yet) is built-in only in the `control` cohort and drops the kept copy. Only a cancellation fails.
    `TryGetCached(build, out config)` reads the kept copy with no network. `OnboardingClientOptions` (`TimeoutSeconds`
    10, `Retry` once, `Cache`; a copy without an ETag is never used without asking).
  - **`Merge(builtIn, config = Current, options)`** → `OnboardingManifest` (`Steps` depth first, `Roots`, `Detached`,
    `Get`, `ChildrenOf`, `OriginOf`: built-in, changed or added, `IsActive`, `Warnings`). Built-in steps, then the
    server's rows, then the cohort's `step_overrides` and `disabled_steps`, so nothing applies twice. A row changes only
    the fields it has; empty text and empty lists never clear, only `clear` does (`"children"`, `"actions"`,
    `"trigger.conditions"`, a field name, `"trigger.<field>"`), before the row's own fields. An `override` row whose
    built-in step this build lacks is skipped. A row's `parent_step_id` (or `clear: ["parent_step_id"]`) moves a step;
    a row's `children` orders and adopts, and never drops a built-in child it doesn't list (a new build's new step
    isn't lost to an older row). Kinds the build doesn't know (`OnboardingMergeOptions`, or
    `OnboardingMergeOptions.FromVocabulary(declaration.onboarding.json)`) are kept and logged. The built-in steps are
    copied, never changed. `OnboardingMerger.ApplyPartial` for one step.
  - **The step model**: `OnboardingStep` (`StepId`, `DisplayName`, `Intent`, `ParentStepId`, `SortOrder`,
    `SerialChildren`, `IndependentRoot`, `IsRequired`, `Enabled`, `Trigger`, `Actions`, `Children`, `AnalyticsEvent`,
    `AnalyticsStepNumber`, `Origin`, `Clear`, and every other field in `Extra`), `OnboardingTrigger`,
    `OnboardingCondition`, `OnboardingAction` (`Type` and the type's own `Fields`: `GetString`, `GetNumber`,
    `GetBool`, `Set`), `OnboardingCohort`.
  - **The standard events**: `TrackTriggered(step)`, `TrackCompleted(step, durationMs)`, `TrackSkipped(step, reason)`
    (or by step id, intent and number) and `TrackOnboardingCompleted(sessionCount, durationMs)` send
    `onboarding_step_triggered`, `onboarding_step_completed`, `onboarding_step_skipped` and `onboarding_completed` with
    `step_id`, `intent`, `step_number`, `cohort_id` and `config_version`, and the user properties
    `onboarding_cohort_id` and `onboarding_cohort_name`, through `Plaiful.Analytics`.
  - **Progress in the profile**: `Progress.Load(profile, local = null)` reads `client_state.ftue` (`steps`,
    `event_counts`, `complete`, `session_count`, `reset_at`; the game's own fields kept) and joins a device copy; a
    support reset wins (a copy older than the server's `reset_at` is dropped). `Progress.SaveAsync(profile, progress)`
    touches only `ftue` (the rest of `client_state` is carried over), sends `expected_version`, refuses before sending
    past 64 KiB (`onboarding_progress_too_large`), and on a `409` reloads, merges and saves once more.
    `OnboardingProgress.MarkTriggered`, `MarkCompleted`, `CountEvent`, `IsCompleted`; `Progress.WithProgress` for a
    game that saves its own `client_state`.
  - **Built-in steps for the CMS**: `OnboardingBuiltInManifest.Export(build, steps)`, `Validate()` and `ToFileText()`
    write `{ "schema": "plaiful-onboarding-builtin/1", "build", "steps" }`, the file
    `plaiful onboarding builtin publish` reads (`resources/onboarding/<product>/builtin.json`).
- **The Onboarding built-in steps sample**: exports a build's steps (Tools > Plaiful > Export built-in onboarding
  steps) and, at launch, loads, merges, tracks a step and saves progress.
- `PlaifulStartOptions.Onboarding`.
- The package's version is 0.9.0-beta.1 (`package.json`, `ContractVersion.SdkVersion`).

## [0.8.0-beta.1] - 2026-12-13

A pre-release (staging): Mana Burn pins it for lore item types. Still client contract 0.1.

### Added

- **A lore snippet's physical form** (PLAI-446): `LoreEntry.ItemType` (`itemType`), the object the player finds
  (letter, tablet…), from the game's declared `settings.lore.itemTypes`, else its `defaultItemType`; null when neither
  is set. Every lore read carries it (eligible, codex, world codex, an NPC's lore). Older servers send none: it's null.
- The package's version is 0.8.0-beta.1 (`package.json`, `ContractVersion.SdkVersion`).

## [0.7.0] - 2026-12-04

PLAI-245 / PLAI-351: what Mana Burn needs to move onto the SDK, built as features every game gets. Still client contract
0.1. The server side (ETags and `304` on `/game/{agent}` and `/game/ovid/map`, errors that keep their HTTP status on
the resets) is built in PlaifulCMS and not deployed yet; against today's servers the SDK keeps a copy by age instead
(below), and everything else works as described.

### Added

#### Records kept on the device

- **A persistent records cache.** `Plaiful.Content.ListAsync(agent, ContentQuery query = null, ct)` keeps each list
  (per gateway, agent and query; every page joined) on the same disk cache as the assets, with its `ETag`, data
  version and download time. The next read sends `If-None-Match` on its first page only: a `304` serves the kept copy
  with no download. Without an `ETag` (a product whose tables aren't versioned, or a server before this release) the
  copy is used for 18 hours (`ContentCacheOptions.MaxAgeWithoutETag`) and then downloaded again; a first page with the
  kept `X-Data-Version` ends a multi-page list early. Offline, or when the server refuses (`401`, `403`, `5xx`), the
  kept copy is served. A kept file that can't be read is dropped and downloaded again, never thrown. A failure means
  there was no copy to serve.
- **`PlaifulResult<T>.Cache`** (`CacheInfo`: `Source` network, revalidated or cache; `IsStale`; `FetchedAtUtc`;
  `ETag`; `Version`; `RefreshError`) and `FromCache`, on every result read through the cache.
- **`ContentQuery`**: `Params` (passed through, sorted, URL-encoded; names are letters, digits, `_`, `.` and `-`;
  `limit` and `last_key` stay the SDK's), `CacheOnly` (no network; no copy is `not_found` with server code
  `not_cached`) and `Refresh` (download unconditionally). `ContentQuery.Where(name, value)`, `.With(name, value)`.
- **`TryGetCached(agent, out items, query = null)`**: the kept list read from disk now, with no network, so a game
  can boot from it. `TryGetCached(agent, uuid, out record)` for one record.
- **`ListAsync<T>(agent, ContentQuery query, JsonSerializer serializer = null, ct)`**, typed lists with a query and the
  game's own serializer.
- **`GetAsync(agent, uuid)` is kept by uuid** and revalidated the same way. A `404` drops the kept copy; offline, the
  kept record is served, or else the record from the agent's kept full list.
- **Page size.** `ContentReaderOptions.PageSize` defaults to 1000 (was 500), from 1 to `MaxPageSize` (1000). Paging
  always continues with `last_key` until a page has none (the gateway's scan stops at 1 MB, so a 1000-record page can
  hold fewer).
- In WebGL builds `If-None-Match` is off unless the game sets `ContentCacheOptions.SendIfNoneMatch = true` (a header
  the gateway's CORS rules don't allow would fail the browser's preflight); copies are refreshed by age there.

#### OVID

- **The map is kept too.** `Plaiful.Ovid.GetMapAsync(locationType, limit)` keeps the reply per location type and
  product, revalidates it with its (weak) `ETag` and serves it offline; `GetMapAsync(locationType, limit,
  CacheReadMode)` for cache-only or a fresh download; `TryGetCachedMap(locationType, out map)` at boot.
  `OvidClientOptions.MapCache`. `MapPlace` types `Shops`, `NeedsCuration`, `DungeonType` and `RuinType`, and
  `TryGetPosition(out x, out y)`; every other field stays in `Extra`.
- **Resets.** `ResetSeriesAsync(seriesId)` (`POST /v1/reset-series`), `ResetProgressAsync()` (`/v1/reset-progress`)
  and `ResetDeliveryAsync()` (`/v1/reset-delivery`), each with the product and the player's uid, never retried.
- **The quest pool.** `GetQuestPoolAsync(NarrativeRequest)`: the quests this player can take now, to preview, as a
  `/v1/narrative` request with `request_type: "QUEST"` (`GET /ovid/quests` is a staff route a game's token can't use).
- **`SendAsync(method, path, JObject body = null)`** for an OVID route the SDK has no call for: the player's token (a
  bare `403` refreshes it once), `product` and `player_id` set in a body, `?product=` on a `GET` or `DELETE`, retries
  for a `GET` only, the result on the main thread. The path must be relative and stay on its route
  (`OvidRequests.CheckPath`: no scheme, host, `..`, encoded slash, backslash or fragment); anything else throws.
- **`OvidQuest.Raw`**: every quest the SDK hands out (`/v1/narrative`, NPC offers, pushes, the pool) carries the JSON
  exactly as the server sent it, so a game can keep its own parse. `RejectedQuest.Raw` too.
- **Typed where it was cheap:** `OvidQuest.Destination`, `ObjectiveTarget` and `Summary` (read from `Extra`, which
  keeps them); `ArchetypeRef.MonsterType` and `CreatureType`; `DialogueNode.Type`.

### Changed

- **The server's quest shapes are tolerated** (`OvidQuestConverter`, `ArchetypeRefConverter`, wherever a quest is
  read): an archetype reference sent as a bare uuid string is `{ archetype_uuid }` (it was dropped); one quest in a
  list that isn't an object costs only itself; the id falls back from `questId` to `quest_id`, `PK` and now `SK`
  (never a `CHAIN#` sort key); a legacy `quest_context` (`main_quest`, `side_quest`, `bounty`, `exploration`,
  `daily_quest`) reads as `standard` (`QuestContexts.Normalize`; the original is in `Raw`).
- **A broken quest is rejected loudly, and says exactly why.** `RejectedQuest.Code` (`QuestRejections`:
  `not_an_object`, `no_quest_id`, `wrong_product`, `unreadable_node`, `no_entry`, `entry_missing`, `untyped_node`,
  `graph_only`, `nothing_to_play`, `atom_not_playable`) and a reason that names the node, the field or the value (a
  dangling entry lists the graph's nodes). A graph node that isn't an object used to be dropped quietly; the quest is
  now rejected with `unreadable_node`. `NarrativeValidator.Check(quest, options, out code)` and
  `Validate(List<OvidQuest>, options, rejected)`.
- `ApiClient.SendAsync`: a `304` to a request that carries `If-None-Match` is a success (status 304).
- `ContentReader` takes the disk cache (`new ContentReader(api, apiBaseUrl, options, cache)`); `OvidRestClient` too.
  `ListAsync(agent, CancellationToken)` keeps working.
- The package's version is 0.7.0 (`package.json`, `ContractVersion.SdkVersion`).

### Conformance

Five new fixtures: `content-cache-etag` (keep, `If-None-Match` on the first page only, `304`, offline, a changed list,
cache-only), `content-cache-no-etag` (the 18-hour fallback, a record by uuid served offline), `ovid-map-cache` (the weak
ETag, `304`, offline, the synchronous read), `ovid-resets-and-send` (the three resets with the server's replies, the
pool as a QUEST request, `SendAsync`, a `403 product_mismatch`), and `ovid-quest-tolerance` (an id from `PK`, a legacy
context, a bare-string giver, and four quests rejected by code). Steps may say `"offline": true` (the network is down)
and `clock.advance` moves the device's clock.

## [0.6.0] - 2026-11-30

PLAI-246: the platform gaps the SDK found. Still client contract 0.1.

Most of it needs the platform release with PLAI-246: live in dev and staging since 2026-11-30 (provisioning version
18, on every product once it's caught up); prod gets it later. Where a game's environment doesn't have it, the SDK
works as 0.5 did: Apple and Play Games sign-in fail, replies come in one piece, and there's no server version to
compare. A game's mobile sign-in settings are set with `plaiful sign-in` (CLI 0.24.0 or later) or in the CMS.

### Added

#### Sign-in

- **Apple and Play Games sign-in through Plaiful, for every game.** `Plaiful.Auth.SignInWithAppleAsync(identityToken,
  rawNonce)` and `SignInWithPlayGamesAsync(serverAuthCode)` (or the no-argument forms, with `AppleCredentialSource` /
  the new `PlayGamesAuthCodeSource`) send the plugin's token to the product's gateway (`POST /game/auth/apple`,
  `/game/auth/play-games`) with the signed-in player's token, then sign in with the Firebase custom token it answers.
  A play-first player keeps their uid; an identity that already has a player signs in as them
  (`Plaiful.Auth.LastPlatformSignIn.PreviousUid`). A game without its mobile sign-in settings fails as
  `NotConfigured` with the setting's name in `ServerCode`. The REST and Firebase Unity SDK providers do it; WebGL's
  doesn't. Core: `PlatformSignInClient`, `PlatformSignIn.RunAsync`, `ICustomTokenAuth`,
  `FirebaseAuthApi.SignInWithCustomTokenAsync`. Conformance fixture `platform-sign-in`.
- **The game's mobile apps in the config.** `firebase.apps.android` / `.ios` in the client config (registered in the
  game's Firebase project at product setup) read into `FirebaseWebConfig.android` / `.ios` (`FirebaseAppConfig`:
  `appId`, `bundleId`, `apiKey`). On iOS, Apple sign-in warns when the build's bundle id isn't the registered one.

#### The contract version

- **Read back from the server.** Every answer's `X-Plaiful-Contract` (and `X-Plaiful-Contract-Deprecated`) goes to a
  `ContractWatch` (`ContractVersion.Shared` unless `ApiClientOptions.Contract` gives another), as do a character's
  `complete` frame (`contract`) and the analytics ingest's answer. It warns once in the console when the server's
  major is ahead of the SDK's, and once when the SDK's version is deprecated; calls never fail for it.
  `ContractVersion.Check(server, deprecated)` compares two versions. Conformance fixture `contract-version`.

#### THESPIS

- **Replies word by word.** A line asks for streaming (`stream: true`; `ThespisSayOptions.Stream`, on by default).
  Before the PRISM release that honours it, replies still come in one piece.
- **Turn ids.** Each line sends a `turnId` (`ThespisSayOptions.TurnId`, else a new one; `ThespisTurn.TurnId`). The
  server tags every frame of the reply with it and the `personaId`; a frame tagged with another line's id is ignored.
- **The server's line cap.** An `error` frame with `code: "throttled"` (the server's hourly cap per player) fails the
  line as `PlaifulErrorCode.Throttled` (`ThespisErrors.ServerLineCap`; `retryAfterS` in `Error.Details`). The server
  only logs the cap for now.

#### The live socket

- **Two more refusals named.** `LiveAuthErrors.ProductRequired` and `PlayerMismatch`, for when the server's socket
  check enforces (it only logs for now). The SDK already sends the product, the uid and a fresh token.

### Changed

- **Every wallet claim names its completion.** `WalletRequests.Claim` (so `ClaimAsync` and `QueueClaim`) makes an
  `instance_id` when the game passes none, and the outbox keeps it across launches: a retry never pays a repeatable
  quest twice, even in a later cooldown window (once the product wallet's PLAI-246 release is out). The
  `wallet-claim` fixture's first claim now sends one.
- The package's version is 0.6.0 (`package.json`, `ContractVersion.SdkVersion`).

## [0.5.0] - Unreleased

Phase U4 (PLAI-244): hardening, conformance and docs. Still client contract 0.1.

### Added

- **The config from the CLI.** `plaiful init` (and `plaiful env`, `plaiful clone`) in a Unity repo writes
  `Assets/Plaiful/plaiful-config.json` (format `plaiful-client-config/1`): dev from Plaiful, with the dev analytics
  ingest key for the product's editors; staging and prod from their CDN copies once their CDN is known. The editor
  imports it into `PlaifulConfig` whenever Unity imports the file (`ConfigFileImport`), so a linked repo gets its config
  without the window. An environment the file lacks is refreshed from its CDN when the asset knows it; a file for
  another product isn't imported unless **Window › Plaiful** replaces it (the window asks). Core:
  `ClientConfigParser.ParseConfigFile`, `ClientConfigFile`. Needs the CLI release that has it.
- **The prod guard in batch mode.** A prod build or play session in batch mode (CI) now fails unless the run has
  `PLAIFUL_ALLOW_PROD=1` or `-plaifulAllowProd`; 0.4 let it through with a log line. The editor still asks.
- **The conformance suite** (`Tests~/Conformance/v0.1`, run by `dotnet test`): 13 engine-neutral fixtures (config,
  the asset URL rule, records and their errors, the profile and `not_approved`, an OVID quest from a recorded
  `/v1/narrative`, OVID's token refresh, the live socket's push and refusal, a THESPIS turn, an analytics batch, the
  wallet), checked against a mock server: every request and frame the client sends, and what it ends up with.
- **CI** (`.github/workflows/ci.yml`): the dotnet tests and the netstandard2.1 build on every push; EditMode tests on
  Unity 2021.3.45f2, 2022.3.62f2 and 6000.3.9f1 through GameCI, skipped (not failed) until the repo has a Unity licence
  in its secrets.

### Fixed

- WebGL on Unity 2021.3: both `.jslib` files call back into C# with the one-argument `makeDynCall('viii')`, which
  2021.3's Emscripten understands (the two-argument form needs Unity 2022.2). Checked in a Unity 6 WebGL build.
- iOS and consoles: `WebGLWebSocketTransport`'s `__Internal` imports exist only in WebGL players, so a static link no
  longer needs the `PlaifulWS_*` symbols.
- A build's environment is read from the target's own Player Settings defines (`PLAIFUL_ENV_*`), for the prod guard and
  for stripping the other environments, not from the editor's active target.
- `UnityHttp`: an `http://` URL that Unity 2022.1+ refuses ("Insecure connection not allowed") is a `network` failure,
  not an exception.
- `ContractVersion.SdkVersion` is the package's version again (it said 0.2.0); a test keeps them equal.

## [0.4.0] - Unreleased

Phase U3 (PLAI-243): characters and economy. Still client contract 0.1.

### Added

- **`Plaiful.Thespis`** (`ThespisClient`, over Core's `ThespisChat`): a game's THESPIS characters over the live
  socket it shares with OVID's pushes. `SayAsync(personaId, text, options)` returns a `ThespisTurn` at once: its
  `Chunk`, `TextReset`, `StatusChanged` and `DeltaReceived` events (on the main thread) show the reply as it comes, and
  awaiting it gives a `PlaifulResult<ThespisReply>`: the whole text (`complete.fullResponse`, which corrects what the
  pieces built), the `ThespisDelta` (conditions, telemetry, urgency, status, alert), the character's `ThespisState`
  (mood, tension, cornered, the last appraisal), a guided task's `ThespisTaskJudgment`, and the cost estimate.
  `NarrateAsync` sends a world event (narration, no player line). `ThespisSayOptions`: `SituationId`, `Event`,
  `LiveState` (readings, concerns, a `ThespisTask` with `MarkCovered`), `SituationOverride` (32 KB at most),
  `FreshContext`, `Timeout`, `Extra`; never `personaOverride`. `ResetMemoryAsync(personaIds)` is
  `POST {apiBaseUrl}/game/thespis/reset-threads` (1 to 50 ids, de-duplicated).
- One line in flight per connection (replies aren't tagged with their character): the others wait their turn, and a
  line also waits while the socket reconnects. `ThespisTurn.Cancel()` (or the call's `CancellationToken`) gives a line
  up; one already sent keeps its slot until its late reply arrives (or `DrainTimeout`, 30 s), so it can't be taken for
  the next line's. A reply that doesn't come within `TurnTimeout` (90 s) fails with `timeout`; a socket that drops
  mid-reply fails that line with `network` / `disconnected` (the next one goes after the reconnect). `auth_error`
  maps to the line: `auth_required` waits for the socket's fresh-token handshake and sends the line once more,
  `engine_not_allowed` is `forbidden`, `persona_override_not_allowed` and `situation_override_too_large` are
  `bad_request`. A line the server would refuse (ids, an empty line, a task with no steps, an oversized override)
  fails locally with `bad_request` / `invalid_request`. `ThespisClientOptions`: `MaxMessageChars` (2000),
  `MaxLinesPerSession` (the server has no cap yet; `throttled` / `line_cap`), `ConnectIfNeeded` (connects
  `Plaiful.Live` on the first line).
- **Local generation**: `ThespisSayOptions.LocalRelease` sends `generation: "local"`; the server's `localGenerate`
  request goes to the game's `LocalGenerator` (`LocalGenerateRequest`: the Ollama `/api/chat` body, best-of, the
  preference, the board's readings; `Stream(text)` shows text as it's written), and its `LocalGenerateReply` goes back
  as `localGenerateResult`. When the machine can't write it (`LocalGenerateReply.Fail("no_model")`), the server's
  `localDeclined` sends the line again for the server to write (`LocalFallbackToServer`, on by default). A local line
  the player gave up on is answered `failed: cancelled`, so it isn't stored as the character's words.
- **`Plaiful.Wallet`** (`WalletClient`, over Core's `WalletRestClient`): the product wallet on the product's own
  gateway (provision v15). Wallet "platform": `GetAsync` (`WalletBalances`: kinds and balances), `GetHistoryAsync`
  (`WalletEntry`, newest first, limit 1 to 200), `ClaimAsync(questId, instanceId, bonus)` (`WalletClaim`: `Granted`,
  `AlreadyClaimed`, `NextAfter` for a repeatable quest, `Balances`), `SpendAsync(kind, amount, reason, key, itemId)`
  (`WalletSpend`; a new idempotency key per purchase unless one is passed, `AlreadyRecorded` for a repeat). Wallet
  "game": `ReportAsync(entries)` (`WalletReportEntry`, each with its own key; `WalletReport`: recorded, duplicates).
  `BalancesChanged` after each call that returns balances. Claims, spends and reports are retried on `429`/`5xx`
  (the server records each once). Every body is checked with the server's rules first (`WalletRequests`).
- Wallet errors: `402` is the new `PlaifulErrorCode.Insufficient` (`WalletErrors.IsInsufficient`); the `409` a route
  answers until the MIDAS declaration picks its option is `WalletErrors.IsWrongWalletOption` (`wallet_not_platform` /
  `wallet_not_game`); `not_live`, `not_priced`, `no_economy_tables`, `no_quest`, `wallet_unconfigured` and the `400`
  codes are `WalletErrors` constants; `400 bad_entries` lists its problems (`WalletErrors.Problems`).
- **Wallet outbox** (`WalletOutbox`, `FileWalletOutboxStore` in `{persistentDataPath}/Plaiful/Wallet`, one file per
  environment and product): `QueueClaim` and `QueueReport` keep a claim or a report for a game played offline and send
  it when they can (after sign-in, when the player changes, when one is queued, on focus; `FlushAsync` by hand), oldest
  first, consecutive reports together (100 entries a request), only for the player they belong to. A failure that isn't
  about the item (offline, `5xx`, signed out, `403`, the wallet option not set yet) keeps everything; one about the item
  (`400`, `no_quest`, `not_live`, `not_priced`) drops it (`QueuedItemDropped`). Spends aren't queued.
- Core: `PlaifulError.Details` (the server's error body), `PlaifulErrorCode.Insufficient`; the chat frame types
  (`status`, `chunk`, `complete`, `stream_reset`, `state_delta`, `localGenerate`, `localDeclined`) and
  `LiveActions.LocalGenerateResult`; `LiveSession.IsReauthenticating`.
- `PlaifulStartOptions.Thespis` and `.Wallet`; `Plaiful.Thespis` and `Plaiful.Wallet`.
- The Quickstart sample, part 4 (`QuickstartCharacters`): talk to one character (the reply streamed in, its mood and
  world changes shown), reset its memory, read the balance and claim a quest.

### Changed

- `LiveSession`: a message refused after the handshake (`auth_error`) no longer drops the socket, even
  `auth_required` after the one token refresh: it's that message's failure (THESPIS reports it on the line), and the
  socket keeps carrying pushes. 0.3 closed the socket and stopped (`Refused`).
- `LiveAuthFailure.ToError` names the chat refusals (`engine_not_allowed`, `persona_override_not_allowed`,
  `situation_override_too_large`).

### Ported from `@plaiful/client`, and extended

- From `PrismSocket.sendMessage`: one turn at a time, held until the socket is authenticated, `chunk` text (or
  `content`) joined, `complete`'s text preferred, `error` ending the turn, a 90 s turn timeout, deltas from
  `delta` / `stateDelta` / `worldVariablesToSet`. Added: cancellation with a drain (the kit moved on and could take a
  late reply for the next line), `stream_reset`, `auth_error` handling, local generation, typed state and judgment.
- From `resetThespisThreads`: the same id rule (1 to 64 letters, digits, `_`, `-`; 1 to 50, de-duplicated).

## [0.3.0] - Unreleased

Phase U2 (PLAI-242): live and story. Still client contract 0.1.

### Added

- **`Plaiful.Live`** (`LiveClient`, over Core's `LiveSession`): the live socket (PRISM's WebSocket), one connection
  per session to `{prismWsUrl}?playerId={uid}&clientType=game`. `authenticate` with the config's product, the uid and
  the player's real Firebase ID token; one token refresh and a second handshake on `invalid_token` /
  `auth_token_required` (and on a later `auth_error: auth_required`); a stop on `not_approved` and
  `access_not_configured` (state `Refused`, `AuthFailed`, `LastAuthFailure`, no retry). `ping` every 300 s, a 30 s
  pong deadline, a 20 s handshake deadline; reconnect with backoff (1 s doubling to 30 s, jittered), then authenticate
  again and re-send the last `reportState`; a ping when the app regains focus. `ReportState`, `Resync`, `AckPush`,
  `NackPush` (with `questId`), `ForgetPush`, `Send`, `CheckAlive`; it reconnects when the player changes and
  disconnects on sign-out. Every event on the main thread: `StateChanged`, `Connected`, `Disconnected`,
  `AuthFailed`, `EncounterPushed`, `PushRejected`, `QuestUpdated`, `WorldEvent`, `ArchetypeUpdated`, `Error`,
  `MessageReceived`. `PlaifulStartOptions.Live` (`ConnectOnStart`, `AutoAck`, timing, transport).
- Pushes: `ackPush` is sent on receipt, before `EncounterPushed` is raised (`AutoAck`, default on); each encounter is
  raised once per session; an unreadable push (no encounter, not an object, no id) is answered with `nackPush`.
- Transports (`ILiveTransport`): `ClientWebSocketTransport` (System.Net.WebSockets, in Core: the editor, desktop,
  mobile; it answers the server's close handshake) and `WebGLWebSocketTransport` with `PlaifulWebSocket.jslib` (the
  browser's WebSocket); `LiveTransports.Default()` picks one.
- Core: `LiveMessages` (every frame a client sends), `LiveMessageRouter` (frames to C# events; a handler that throws
  doesn't stop the others), the typed frames (`LiveAuthSuccess`, `LiveAuthFailure`, `EncounterPush`, ...),
  `LiveActions`, `LiveMessageTypes`, `LiveAuthErrors`, `GameStates`, `GameStateReport`, `ReconnectBackoff`.
- **`Plaiful.Ovid`** (`OvidClient`, over Core's `OvidRestClient`): `GetPlayerAsync` (`/ovid/player/{uid}`),
  `GetMapAsync` (`/game/ovid/map`), `GetPublicAsync` (`/ovid/public/{category}`, no sign-in), `GetNarrativeAsync`
  (`/v1/narrative`), `GetNpcOffersAsync`, `StartQuestAsync`, `ReportStageAsync`, `ResolveQuestAsync`,
  `ResolveInterstitialAsync`, `ResolveEncounterAsync`, `DiscoverLoreAsync`, `GetEligibleLoreAsync`, `GetCodexAsync`,
  `GetWorldCodexAsync`, `VoteAsync`, `ReportWorldStateAsync` (`/v1/state-report`). Every body names the config's
  product and the uid; a bare `403` refreshes the token once and retries once; reads are retried on `503` and the
  like, writes never. `PlaifulStartOptions.Ovid` (timeout, retries, `Validation`, `Telemetry`).
- Core OVID models: `OvidQuest` (the graph: `Entry`, `Nodes`, `QuestNode` with `Type`, `Goto`, `Exits`, `Dialogue`,
  `GiftItem`, `StageType`; `Stages`; `RewardAmounts`; `Trigger`; every other field in `Extra`), `DialogueTree`,
  `NarrativeResponse`, `NpcOffers`, `Codex`, `WorldCodex`, `EligibleLore`, `OvidMap`, `OvidEvent`, `WorldClock`, ...,
  read tolerantly (`OvidJson`: a field of an odd shape is skipped, not the quest). `OvidRequests` builds and checks
  every body (nothing is sent for an unknown `request_type`, a stage word that isn't one, a rating outside 1 to 5...).
  `QuestStages.ForAtom` (the server's atom-to-stage mapping), `NarrativeRequestTypes`, `QuestResults`, `LoreContexts`.
- `NarrativeValidator`: drops a quest with no server id, another product's, one with nothing to play (no graph and no
  stages, or an `entry` that isn't in the graph), and, with `PlayableAtoms`, one using an atom the game doesn't play.
  `NarrativeContextBuilder` builds a request from the game's own systems. `INarrativeTelemetry`.
- The Quickstart sample, part 3 (`QuickstartLive`): connect, play one quest's graph with stage reports, and show,
  acknowledge and close a pushed interstitial.

### Lifted from Mana Burn's client, and corrected

- The player is the Firebase uid from the token provider, never the email; `product` is the config's on every OVID
  body and socket frame, not a constant; `authenticate` sends a fresh ID token (Mana Burn's read a stale copy from
  `PlayerPrefs`).
- `auth_failed` and `auth_error` are handled (Mana Burn's router ignored them, so it sat in "authenticating" or
  reconnected into the same refusal); the server's `error` frames are read from `error` (Mana Burn's read `message`).
- `nackPush` carries `questId` (Mana Burn's didn't, so the server only logged it); the reconnect re-authenticates and
  re-sends the last state report; the router raises events instead of calling the game's managers; the socket answers
  the server's close handshake.
- OVID calls send the player's token and the uid; the validator's Mana Burn-only rules (the year/season/week future
  check, the flag-prefix allowlist) are gone: the world clock decides eligibility, and `proposed_state` is advisory.

## [0.2.0] - Unreleased

Phase U1 (PLAI-241): players. Still client contract 0.1.

### Added

- **Play first, account later.** `Plaiful.StartAsync` signs the player in by default: the player saved on this device
  (a refresh token in `PlayerPrefs`), or a new anonymous player, with no screen. An offline launch keeps the saved
  player; it never makes a new account. `PlaifulStartOptions.SignIn` (`Anonymous`, `RestoreOnly`, `None`),
  `SessionStore`, `AuthProvider`.
- `Plaiful.Auth` (`PlaifulAuth`): `LinkGoogleAsync`, `LinkAppleAsync`, `LinkAsync(IdpCredential)` keep the uid;
  `SignInWithGoogleAsync`, `SignInWithCredentialAsync`, `SignOutAsync`, `RestoreAsync`; `SignedIn` and `UserChanged`
  on the main thread; `GoogleCredentialSource` and `AppleCredentialSource` for platform plugins; `LastError`.
- Providers (`IPlaifulAuth`): `FirebaseRestAuth` (Firebase Auth REST: `accounts:signUp`, `securetoken` refresh five
  minutes before expiry, one refresh at a time, `accounts:signInWithIdp` with the player's `idToken` to link,
  `accounts:lookup`); `FirebaseJsAuth` and `PlaifulFirebase.jslib` for WebGL (the Firebase JS SDK, popups);
  `FirebaseSdkAuth` for the Firebase Unity SDK (`Plaiful.Auth.FirebaseSdk`, compiled only with the
  `PLAIFUL_FIREBASE_SDK` define); `PlaifulAuthFactory` picks one. `GoogleDesktopSignIn`: Google's installed-app
  OAuth with PKCE and a loopback redirect, for the editor and desktop builds, using `PlaifulConfig.GoogleSignIn`.
- Core: `PlaifulUser`, `IdpCredential` (Google, Apple, any provider), `IdTokenClaims`, `TokenTiming`,
  `ISessionStore`, `FirebaseAuthApi`, `FirebaseAuthErrors`, `GoogleOAuth`, `PlaifulTokenException`.
- `Plaiful.Player` (`PlayerClient`): `LoadAsync`, `CreateAsync`, `LoadOrCreateAsync` (POST only for
  `404 profile_not_found`), `SaveAsync` with `expected_version` (`409` is `conflict`; never retried); `CreateSaver`
  (`ProfileSaver`: debounced, one save at a time, reloads on conflict, keeps a throttled draft); `Creations(collection)`
  (list, get, create, replace, delete). Replies are checked against the player, product, Firebase project and
  schema. `403 not_approved` is `PlaifulError.IsNotApproved`.
- `Plaiful.Analytics` (`AnalyticsClient` over Core's `AnalyticsQueue`): `Track(name, props)` without waiting; a queue
  on disk (`{persistentDataPath}/Plaiful/Analytics`, one file per environment, product and URL); batches of at most
  500 events and 1 MB, gzipped where the platform can; flush every 30 s, at 20 events, on focus loss and on quit;
  `Retry-After` and capped jittered backoff on `429`/`5xx`, kept across launches; `413` halves a batch; a refused
  key pauses and keeps the queue; the ingest key from the build's environment; the player's uid as `user_id`.
- `ApiClient`: a per-call retry policy, and a token provider's `PlaifulTokenException` becomes the call's error.
- **Window › Plaiful**: reuses the `plaiful` CLI's sign-in (`~/.plaiful/credentials`, `PLAIFUL_TOKEN`) when the window
  has none; signing out there never logs the CLI out. A Player sign-in section (the Google Desktop client, each
  environment's analytics state).
- The build step: a player build carries only the environment it's built for (the other environments' URLs and keys
  are emptied before the build and restored after it, or on the next editor load if a build fails).
- Validate setup reads as a player: an anonymous sign-in to the game's Firebase project (one per editor, reused), one
  record of the product's first agent, and the profile route, saying plainly when anonymous sign-in is off or the
  access mode refuses anonymous players.
- The Quickstart sample, part 2 (`QuickstartPlayer`): an anonymous player, a profile saved and reloaded, events, and a
  Link Google account button. Part 1 now uses the SDK's sign-in (`AnonymousTokenProvider` is gone).

## [0.1.0] - Unreleased

The first version (phase U0, PLAI-240). Implements client contract 0.1.

### Added

- `Plaiful.Core`: `PlaifulResult<T>` and `PlaifulError`, `ContractVersion`, the per-environment config model and a
  parser for every published form of a product's client configuration, the retry policy, `ApiClient` (one token
  refresh on `401`), `ContentReader` (`/game/{agent}` paging), the asset URL rule, and an ETag disk cache.
- `Plaiful.Unity`: `UnityHttp`, `MainThreadDispatcher` (edit mode and play mode), the `PlaifulConfig` asset.
- `Plaiful.Content`: `Plaiful.Content` (records) and `Plaiful.Assets` (textures through the disk cache).
- `Plaiful`: the `Plaiful` entry point.
- **Window › Plaiful**: sign-in by device approval, the product list, writing the config for every environment,
  the build environment with a prod guard, and Validate setup.
- The Quickstart sample, part 1: list records and show an image.
