# Plaiful SDK for Unity

Connects a Unity game to its Plaiful product: the product's settings for every environment, its records from the
product's own gateway, and their art from the product's CDN. **Window › Plaiful** signs you in, writes the settings and
checks the setup.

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
   there (it's the same sign-in as `plaiful login`, and lasts 12 hours).
2. Pick your game and press **Write config**. This creates `Assets/Plaiful/Resources/PlaifulConfig.asset` with the
   game's dev settings.
3. For staging and prod, download **Client configuration** in the CMS (**DevOps › Deployment › your product › Docs**)
   and press **Import client configuration file...** once. After that, **Write config** refreshes them.
4. Press **Validate setup**. Each line says what's fine and what's missing, in plain words.

Every value in the config is public: it ships in builds. That includes the dev analytics ingest key, which is
write-only and made to ship.

### 2. Load records and an image

```csharp
using PlaifulSdk;
using UnityEngine;

public class Crew : MonoBehaviour
{
    async void Start()
    {
        var started = await Plaiful.StartAsync();          // reads PlaifulConfig, picks the build's environment
        if (!started.Ok) { Debug.LogWarning(started.Error.Message); return; }

        Plaiful.TokenProvider = mySignIn;                   // the player's Firebase ID token (see "Sign-in" below)

        var crew = await Plaiful.Content.ListAsync("crew-portraits");
        if (!crew.Ok) { ShowOffline(crew.Error); return; }

        var portrait = await Plaiful.Assets.LoadTextureAsync(crew.Value[0]);
        if (portrait.Ok) GetComponent<Renderer>().material.mainTexture = portrait.Value;
    }
}
```

The **Quickstart** sample (**Package Manager › Plaiful SDK › Samples › Import**) does exactly this, with an anonymous
player standing in for sign-in.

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

### Sign-in

The SDK needs the player's Firebase ID token from **your product's own** Firebase project, through `ITokenProvider`
(`Uid`, `GetTokenAsync(forceRefresh)`). Version 0.1 has no sign-in of its own: a game with the Firebase Unity SDK, or
its own accounts, implements `ITokenProvider`. `StaticTokenProvider` holds a token you already have.

## What's in 0.1 (U0), and what's next

| | |
|---|---|
| **In 0.1** | `Plaiful.Core` (results and errors, the config model and the client-config parser, retries, paging, the asset URL rule, the disk cache), `Plaiful.Unity` (HTTP over `UnityWebRequest`, the main-thread dispatcher, `PlaifulConfig`), `Plaiful.Content` (records, textures), **Window › Plaiful** with Validate setup, the Quickstart sample's first half |
| **U1** | `Plaiful.Auth` (Google and anonymous sign-in over Firebase's REST API, the Firebase Unity SDK provider), the player profile, analytics |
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
