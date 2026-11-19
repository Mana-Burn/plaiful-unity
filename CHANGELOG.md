# Changelog

All notable changes to this package are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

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
