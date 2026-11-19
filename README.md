# Plaiful SDK for Unity

Connects a Unity game to its Plaiful product: the product's settings for every environment, the player's sign-in
(play first as an anonymous player, link Google or Apple later), their profile and creations, analytics, the
product's records from its own gateway, and their art from its CDN. **Window › Plaiful** signs you in, writes the
settings and checks the setup.

Unity 2021.3 (from 2021.3.45f2), 2022.3 LTS and Unity 6. Apache-2.0.

## Install

In Unity, **Window › Package Manager › + › Add package from git URL**, and paste:

```
https://github.com/Mana-Burn/plaiful-unity.git
```

Pin a version by adding a tag, for example `https://github.com/Mana-Burn/plaiful-unity.git#v0.1.0`. Or add it to
`Packages/manifest.json`:

```json
"com.plaiful.sdk": "https://github.com/Mana-Burn/plaiful-unity.git"
```

The repo is private for now: Git on your machine needs access to it.

## Quickstart

### 1. Write the config

1. Open **Window › Plaiful** and press **Sign in to Plaiful**. Your browser opens the Plaiful CMS: approve the editor
   there (it's the same sign-in as `plaiful login`, and lasts 12 hours). If you've run `plaiful login`, the window
   uses that sign-in and doesn't ask again.
2. Pick your game and press **Write config**. This creates `Assets/Plaiful/Resources/PlaifulConfig.asset` with the
   game's dev settings.
3. For staging and prod, download **Client configuration** in the CMS (**DevOps › Deployment › your product › Docs**)
   and press **Import client configuration file...** once. After that, **Write config** refreshes them.
4. Press **Validate setup**. Each line says what's fine and what's missing, in plain words.

Every value in the config is public: it ships in builds. That includes the analytics ingest keys, which are
write-only and made to ship, and the Google Desktop OAuth client (Google treats an installed app's client secret as
not confidential). A player build carries only the environment it's built for: the build empties the others and
restores the asset afterwards.

### 2. Start, and the player is signed in

```csharp
var started = await Plaiful.StartAsync();   // config, environment, and the player: the one saved on this device, or a new anonymous one
var profile = await Plaiful.Player.LoadOrCreateAsync();
if (!profile.Ok && profile.Error.IsNotApproved) { ShowAccessScreen(); return; }

var saver = Plaiful.Player.CreateSaver(profile.Value);
saver.Change(ProfileFields.WithClientState(mySave));                      // debounced, one save at a time
Plaiful.Analytics.Track("level_started", new Dictionary<string, object> { ["level"] = 3 });

// Later, from a button: the same uid, so the profile and progress stay.
var linked = await Plaiful.Auth.LinkGoogleAsync();
```

### 3. Load records and an image

```csharp
using PlaifulSdk;
using UnityEngine;

public class Crew : MonoBehaviour
{
    async void Start()
    {
        var started = await Plaiful.StartAsync();          // reads PlaifulConfig, picks the build's environment
        if (!started.Ok) { Debug.LogWarning(started.Error.Message); return; }

        var crew = await Plaiful.Content.ListAsync("crew-portraits");
        if (!crew.Ok) { ShowOffline(crew.Error); return; }

        var portrait = await Plaiful.Assets.LoadTextureAsync(crew.Value[0]);
        if (portrait.Ok) GetComponent<Renderer>().material.mainTexture = portrait.Value;
    }
}
```

The **Quickstart** sample (**Package Manager › Plaiful SDK › Samples › Import**) does both: `QuickstartContent`
lists records and shows an image; `QuickstartPlayer` saves and reloads a profile, sends events and has a **Link
Google account** button.

### How calls behave

- Every call returns a `PlaifulResult<T>` with `Ok`, `Value`, `Error` and `Status`. Network, configuration and sign-in
  failures are reported there, never thrown; check `Ok` and keep the game on its local path.
- `Error.Code` is one of `PlaifulErrorCode`: `network`, `timeout`, `not_configured`, `unauthorized` (401),
  `forbidden` (403; `Error.IsNotApproved` for `not_approved`, show the access screen), `not_found`, `conflict` (409),
  `throttled` (429), `server` (5xx), `invalid_response`, `bad_request`, `cancelled`.
- A programming error throws from the awaited call: a null argument, an agent name that isn't bare, or using a module
  before `Plaiful.StartAsync()`.
- Reads retry what may pass on its own (no response, 408, 429, 5xx) with backoff that honours `Retry-After`. Writes are
  never retried automatically. A `401` refreshes the player's token once and retries once.
- Calls complete on Unity's main thread, so code that awaits on the main thread continues there.

### Records

`Plaiful.Content.ListAsync(agent)` reads every record of a SmartBuilder agent from the product's own gateway
(`GET {apiBaseUrl}/game/{agent}`), page by page. Use the bare agent name (`npc-portraits`, never `ironheads-npc-portraits`).
Records come back as `JObject`, or as your own class with `ListAsync<T>`. `GetAsync(agent, uuid)` reads one.

### Assets

`Plaiful.Assets.LoadTextureAsync(record)` builds the file's address from the record's uuid on your CDN,
`{assetCdnUrl}/{uuid}/{uuid}.{png|jpg|webp}`, trying each extension in turn. It never uses the record's `img_url`
(a private address). Variants: `new TextureOptions { Variant = "depth" }`. Downloads are kept in a disk cache: a file
is revalidated with its ETag, and a URL versioned by the record's content hash (`image_hash`) is read from disk
directly.

### Environments

The build talks to the environment chosen in **Window › Plaiful** (stored in the config), unless a scripting define
overrides it: `PLAIFUL_ENV_DEV`, `PLAIFUL_ENV_STAGING` or `PLAIFUL_ENV_PROD` (for CI). Choosing prod, playing against
prod and building for prod each ask first.

### Sign-in: play first, account later

The player is a Firebase account in **your product's own** Firebase project, and their uid is their id everywhere.

- **At start**, `Plaiful.StartAsync` restores the player saved on this device (a refresh token in `PlayerPrefs`) or,
  when there is none, signs a new anonymous player in. No screen. An offline launch keeps the saved player; it never
  makes a new account. `PlaifulStartOptions.SignIn = RestoreOnly` or `None` changes that; `Plaiful.Auth.LastError`
  says why a start-up sign-in failed.
- **Later**, `Plaiful.Auth.LinkGoogleAsync()` links a Google account to the same uid, so progress survives; call it
  from a button. If that Google account already has a player in your game, the result is `conflict` with
  `ServerCode == FirebaseAuthErrors.CredentialInUse`: offer `SignInWithGoogleAsync()` (that player replaces this
  one). `LinkAppleAsync()` takes the ID token and raw nonce from your Sign in with Apple plugin through
  `Plaiful.Auth.AppleCredentialSource`; `LinkAsync(IdpCredential)` takes any provider's token you already have.
- **Events**: `Plaiful.Auth.SignedIn` and `UserChanged` (null on sign-out), on the main thread. Signing an anonymous
  player out loses them for good.

Which provider runs:

| Where | Provider | Google |
|---|---|---|
| Editor, Windows, macOS, Linux | `FirebaseRestAuth` (Firebase Auth's REST API) | `GoogleDesktopSignIn`: the browser, PKCE and a loopback redirect, through the Desktop OAuth client in **Window › Plaiful › Player sign-in** |
| WebGL | `FirebaseJsAuth` (`PlaifulFirebase.jslib`, the Firebase JS SDK from gstatic) | A popup (it opens on the next click if the browser blocks it). The game's host must be in Firebase's Authorized domains |
| iOS, Android | `FirebaseRestAuth` | Set `Plaiful.Auth.GoogleCredentialSource` to your Google Sign-In plugin's ID token |
| With the Firebase Unity SDK | `FirebaseSdkAuth`, when the `PLAIFUL_FIREBASE_SDK` scripting define is set | `GoogleCredentialSource`, as on mobile |

What each game's Firebase project needs: **Anonymous** and **Google** turned on (Authentication › Sign-in method);
for desktop Google, a **Desktop app** OAuth client in the same Google Cloud project; for Apple, Apple turned on.
**Validate setup** checks the first.

A game with its own accounts passes its `ITokenProvider` (`Uid`, `GetTokenAsync(forceRefresh)`) as
`PlaifulStartOptions.TokenProvider` or `Plaiful.TokenProvider`; the SDK's sign-in then stays off.

### Player profile and creations

`Plaiful.Player.LoadOrCreateAsync()` reads `GET {apiBaseUrl}/game/player-profile` and creates the profile with one
`POST` only for `404 profile_not_found`. `SaveAsync(expectedVersion, fields)` is a `PATCH`; a `409` is `conflict`
(another save won: reload, don't overwrite) and saves are never retried by themselves. `CreateSaver(profile)` debounces
changes, sends one save at a time on the latest version, reloads the server copy on a conflict and then waits for
`ReloadAsync()`, and keeps a throttled draft for the next change. Put the game's save data in `ClientState` (untrusted:
never currency or rewards). `403 not_approved` is `Error.IsNotApproved`: the product's access list doesn't admit this
player (products are born `allowlist`, which admits verified Google emails or listed uids, so **anonymous players get
it until the access mode is opened**). Show an access screen; don't retry or make a new player.

`Plaiful.Player.Creations("designs")` lists, gets, creates, replaces (with `expected_version`) and deletes the
player's private creations in a collection the product has enabled.

### Analytics

`Plaiful.Analytics.Track("quest_started", props)` returns at once (false when the event was dropped). Pass a
`Dictionary<string, object>` or a `JObject` (an anonymous object works in the editor; IL2CPP may strip its getters).
Events go to the build environment's `analyticsIngestUrl` with its ingest key as `Authorization: Bearer`, the player's
uid as `user_id`, in gzipped batches of at most 500 events and 1 MB, from a queue on disk. They're sent every 30
seconds or at 20 events, on focus loss and on quit, and kept through outages; `429`/`Retry-After` and `5xx` back off
(up to a minute, remembered across launches). Without an ingest URL and key analytics is off and every call is a no-op;
`Plaiful.Analytics.StatusChanged` reports drops, acknowledgements, retries and pauses.

## What's in 0.2 (U1), and what's next

| | |
|---|---|
| **In 0.1** | `Plaiful.Core` (results and errors, the config model and the client-config parser, retries, paging, the asset URL rule, the disk cache), `Plaiful.Unity` (HTTP over `UnityWebRequest`, the main-thread dispatcher, `PlaifulConfig`), `Plaiful.Content` (records, textures), **Window › Plaiful** with Validate setup, the Quickstart sample's first half |
| **In 0.2** | `Plaiful.Auth` (play first, link Google or Apple; REST, WebGL and Firebase Unity SDK providers), `Plaiful.Player` (profile, saver, creations), `Plaiful.Analytics`, the CLI's sign-in in the window, one environment per build, Validate setup's sample read, the Quickstart's second half |
| **U2** | The live socket and OVID (quests, encounters, interstitials) |
| **U3** | THESPIS characters and the wallet |
| **U4** | WebGL socket, the conformance suite in CI on all three Unity versions, `plaiful init` for Unity repos |

## Develop

The package is at the repo root. `Tests~/` is ignored by Unity:

```
dotnet test "Tests~/Core.Tests"     # Plaiful.Core, built as .NET Standard 2.1 with C# 9 (Unity 2021.3's limits)
```

Unity tests: add the package to a project by path (`"com.plaiful.sdk": "file:<path to this repo>"`), add
`"testables": ["com.plaiful.sdk"]` to its `manifest.json`, and run the EditMode tests in the Test Runner.

Keep to C# 9: no file-scoped namespaces, no records, no `init` accessors, no `Awaitable`.
