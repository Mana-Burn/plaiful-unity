# Changelog

All notable changes to this package are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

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
