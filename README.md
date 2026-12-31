# Plaiful SDK for Unity

Connects a Unity game to its Plaiful product: the product's settings for every environment, the player's sign-in
(play first as an anonymous player, link Google or Apple later), their profile and creations, analytics, the
product's records from its own gateway, their art from its CDN, OVID's quests, encounters and lore, the live
socket that pushes interstitial encounters, THESPIS characters players talk to, the game's wallet, its
onboarding, and the player's state with the game's declared actions, attempts and progression. **Window ›
Plaiful** signs you in, writes the settings and checks the setup.

Unity 2021.3 (from 2021.3.45f2), 2022.3 LTS and Unity 6. Apache-2.0.

Version 0.7.0. It implements client contract 0.1. What's in each version, what's live on the platform and what's
proven so far is at the end ([What's in each version](#whats-in-each-version-and-whats-next),
[What's live](#whats-live-on-the-platform), [What's proven](#whats-proven-and-what-isnt)).

## Install

The repo is public. Each version is a Git tag: `v0.5.0`, `v0.6.0` and `v0.7.0` so far. Install by Git URL, pinned to
a tag.

In Unity, open **Window › Package Manager › + › Add package from git URL**, and paste:

```
https://github.com/Mana-Burn/plaiful-unity.git#v0.7.0
```

Or add it to `Packages/manifest.json`:

```json
"com.plaiful.sdk": "https://github.com/Mana-Burn/plaiful-unity.git#v0.7.0"
```

Keep the tag. Without it, Unity gets the newest `main`, which can change under you.

**OpenUPM is coming.** OpenUPM is a public registry for Unity packages. The listing is submitted
([openupm/openupm#7361](https://github.com/openupm/openupm/pull/7361)) and isn't live yet. Until it is, use the Git URL
above. Once it's listed, either of these will work:

- With the OpenUPM CLI (`npm install -g openupm-cli`), in the Unity project's folder: `openupm add com.plaiful.sdk`.
- By hand, in `Packages/manifest.json` (once listed):

  ```json
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.plaiful"] }
  ],
  "dependencies": {
    "com.plaiful.sdk": "0.7.0"
  }
  ```

## Your first hour

From an empty Unity project to a signed-in player, your game's records and an analytics event. You need Unity
(2021.3.45f2 or later, 2022.3 or 6), Node.js 18 or later for the CLI, and a Plaiful account that can manage the
product. The game's Firebase project needs **Anonymous** sign-in on ([Sign-in](#sign-in-play-first-account-later)).

1. **Make a Unity project** inside the game's repo: at the repo's root, or in a folder at its top level. That's where
   `plaiful init` looks for it.
2. **Add the package**, pinned to a tag ([Install](#install)):
   `https://github.com/Mana-Burn/plaiful-unity.git#v0.7.0`.
3. **Install the CLI and sign in.** The CLI is `plaiful`, Plaiful's command line. In a terminal:

   ```
   npm install -g @plaiful/cli
   plaiful login
   ```

   `plaiful login` opens the Plaiful CMS in your browser. Approve it there. The sign-in lasts 12 hours.
4. **Write the config.** In the game's repo, run `plaiful init <your product>`. It writes `.plaiful.json` and, in the
   Unity project, `Assets/Plaiful/plaiful-config.json`. Switch back to Unity: the SDK imports that file into
   `Assets/Plaiful/Resources/PlaifulConfig.asset`.
5. **Check the setup.** Open **Window › Plaiful** and press **Validate setup** (a button in that window, not a menu of
   its own). The window uses your `plaiful login`, so it doesn't ask again. Each line says what's fine and what's
   missing. It signs an anonymous player in, reads one record, tries the profile route, and lists your product's
   agents.
6. **Import the Quickstart sample.** In **Window › Package Manager**, select **Plaiful SDK**, open **Samples**, and
   press **Import** next to **Quickstart**.
7. **Run it.** In a new scene, make two empty GameObjects. Add `QuickstartContent` to one and `QuickstartPlayer` to the
   other. Set `QuickstartContent`'s **Agent** to one of your agents (Validate setup listed them), and press Play.
   - The player is signed in: an anonymous player, with no screen. The same player comes back on the next Play.
   - Your records: `QuickstartContent` lists the agent's records and shows the first one with an image.
   - An analytics event: `QuickstartPlayer` sends `quickstart_started`, and `quickstart_clicked` on each **Click
     (saves)**. Its **Analytics** line shows what the event queue last did: a batch acknowledged, a retry, a drop.
   - The profile: **Click (saves)** saves a counter, and **Reload from server** reads it back.
8. **When something's wrong**, look here, in this order:
   - **Validate setup.** A failed line names the missing setting or the server's answer.
   - **The Console.** The SDK logs a warning, with the reason, when sign-in, the live socket, a save or the device
     cache goes wrong, and for every quest it rejects.
   - **The result.** Every call returns a `PlaifulResult<T>`. Its `Error.Code`, `Error.ServerCode` and
     `Error.Message` say what failed. `Plaiful.Auth.LastError` says why the start-up sign-in failed.
   - **Common causes.** "No player signed in": the config has no Firebase web API key, or Anonymous sign-in is off in Firebase.
     `403 not_approved`: the product's access list doesn't let anonymous players in yet; open its access mode in the
     CMS. `not_found` on a list: use the agent's bare name (`npc-portraits`, not `mygame-npc-portraits`).
   - **The docs.** `plaiful docs read unity-client` is Plaiful's guide to a Unity game. Then [Support](#support).

The other two Quickstart parts need more of your product: `QuickstartLive` needs OVID, and `QuickstartCharacters`
needs THESPIS characters and a wallet.

## Quickstart

### 1. Write the config

[Your first hour](#your-first-hour) writes it with the CLI: `plaiful login`, then `plaiful init <your product>` in the
game's repo. `plaiful init` writes `Assets/Plaiful/plaiful-config.json`: dev from Plaiful (with the dev analytics ingest
key, for the product's editors), and staging and prod from their CDN copies once their CDN is known. The SDK imports
it into `Assets/Plaiful/Resources/PlaifulConfig.asset` whenever Unity sees it change. Commit the asset. The JSON stays
out of git (`plaiful init` adds it to `Assets/Plaiful/.gitignore`). `plaiful env` rewrites it.

Or from the editor:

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

### 4. Play a quest, and take an interstitial

```csharp
Plaiful.Live.EncounterPushed += push => journal.Add(push.Encounter);   // acknowledged (ackPush) already
await Plaiful.Live.ConnectAsync();

var now = await Plaiful.Ovid.GetNarrativeAsync(new NarrativeRequest { TemporalContext = new TemporalContext(1, 1, 1) });
var quest = now.Value.Quests[0];                                         // a graph: quest.EntryNode, node.Goto, ...
await Plaiful.Ovid.StartQuestAsync(quest.QuestId);
Plaiful.Live.ReportState(GameStates.Traveling, quest.QuestId);           // OVID checks for pushes on each report
await Plaiful.Ovid.ReportStageAsync(new StageReport(quest.QuestId, QuestStages.Arrival));
await Plaiful.Ovid.ResolveQuestAsync(quest.QuestId, QuestResults.Success);

// Later, when the pushed encounter has been played:
await Plaiful.Ovid.ResolveInterstitialAsync(push, QuestResults.Success);  // what closes it
```

### 5. Talk to a character, and pay a quest

```csharp
var turn = Plaiful.Thespis.SayAsync("vale", "Can you get the scrubber running?", new ThespisSayOptions { SituationId = "hard-landing" });
turn.Chunk += piece => subtitle.text += piece;                           // the reply as it comes
var reply = await turn;
if (reply.Ok) ApplyThroughYourRules(reply.Value.Delta);                  // what the character changed, if anything

var paid = await Plaiful.Wallet.ClaimAsync(quest.QuestId);               // wallet "platform": pays the quest once
if (paid.Ok) ShowReward(paid.Value.Granted, paid.Value.Balances);
```

The **Quickstart** sample (**Package Manager › Plaiful SDK › Samples › Import**) does all of it: `QuickstartContent`
lists records and shows an image; `QuickstartPlayer` saves and reloads a profile, sends events and has a **Link
Google account** button; `QuickstartLive` connects the live socket, plays one quest's graph node by node and shows a
pushed interstitial with buttons that close it; `QuickstartCharacters` talks to one character, resets its memory,
reads the balance and claims a quest.

### How calls behave

- Every call returns a `PlaifulResult<T>` with `Ok`, `Value`, `Error` and `Status`. Network, configuration and sign-in
  failures are reported there, never thrown; check `Ok` and keep the game on its local path.
- `Error.Code` is one of `PlaifulErrorCode`: `network`, `timeout`, `not_configured`, `unauthorized` (401),
  `forbidden` (403; `Error.IsNotApproved` for `not_approved`, show the access screen), `not_found`, `conflict` (409),
  `insufficient` (402, the wallet), `throttled` (429), `server` (5xx), `invalid_response`, `bad_request`, `cancelled`.
  `Error.ServerCode` is the server's own code and `Error.Details` its error body.
- A programming error throws from the awaited call: a null argument, an agent name that isn't bare, or using a module
  before `Plaiful.StartAsync()`.
- Reads retry what may pass on its own (no response, 408, 429, 5xx) with backoff that honours `Retry-After`. Writes are
  never retried automatically, except the ones the server records once (wallet claims, spends and reports, a THESPIS
  memory reset). A `401` refreshes the player's token once and retries once.
- Calls complete on Unity's main thread, so code that awaits on the main thread continues there.
- **Offline first for what the game reads at boot.** Records and the OVID map are kept on the device. When the server
  can't be reached, or refuses (`401`, `403`, `5xx`), the kept copy is served: the result is `Ok`, `FromCache` is
  true, and `Cache.IsStale` and `Cache.RefreshError` say why it wasn't refreshed. A failure means there was no copy.
- **The contract version.** Every call sends `X-Plaiful-Contract` (the version this SDK implements, `ContractVersion.Current`)
  and reads the server's from the answer. The SDK warns once in the console when the server's major is ahead of its
  own, and once when the server lists its version as deprecated (`X-Plaiful-Contract-Deprecated`): update the SDK then.
  Calls never fail for it. `ContractVersion.Shared.Last` is the latest answer; `ContractVersion.Check` compares two.

### Records

`Plaiful.Content.ListAsync(agent)` reads every record of a SmartBuilder agent from the product's own gateway
(`GET {apiBaseUrl}/game/{agent}`), page by page. Use the bare agent name (`npc-portraits`, never `ironheads-npc-portraits`).
Records come back as `JObject`, or as your own class with `ListAsync<T>` (pass your own `JsonSerializer` for your
attributes and converters). `GetAsync(agent, uuid)` reads one.

```csharp
// At boot: start from the copy on the device (no network), then refresh it.
if (Plaiful.Content.TryGetCached("monsters", out var kept)) world.Load(kept);
var monsters = await Plaiful.Content.ListAsync("monsters");                 // a 304 when nothing changed
if (monsters.Ok && !monsters.FromCache) world.Load(monsters.Value);

var ruins = await Plaiful.Content.ListAsync<Ruin>("places", ContentQuery.Where("location_type", "RUIN"), mySerializer);
```

- **Kept on the device.** Every list (per agent and query, every page joined) and every record read by uuid is kept on
  the same disk cache as the assets, with its `ETag`, data version and download time. The next read sends
  `If-None-Match` on its first page: a `304` serves the kept copy with no download. A gateway that sends no `ETag` (a
  product whose tables aren't versioned yet) can't be asked, so its copy is used for 18 hours
  (`ContentReaderOptions.Cache.MaxAgeWithoutETag`) and then downloaded again. A kept file that can't be read is dropped
  and downloaded again.
- **What came back.** `result.Cache` says where: `Network`, `Revalidated` (the server said it's current) or `Cache`
  (served without the server's word), with `IsStale`, `FetchedAtUtc`, `ETag`, `Version` and `RefreshError`.
- **`ContentQuery`**: `Params` are passed to the route (sorted and URL-encoded; names are letters, digits, `_`, `.`
  and `-`; `limit` and `last_key` are the SDK's). `CacheOnly` reads only the kept copy (no copy: `not_found`, server
  code `not_cached`); `Refresh` downloads again unconditionally.
- **`TryGetCached(agent, out items, query)`** and **`TryGetCached(agent, uuid, out record)`** read the kept copy
  synchronously, with no network. `GetAsync` offline serves the kept record, or the record from the agent's kept list.
- **Pages** are 1000 records (`ContentReaderOptions.PageSize`, 1 to 1000). A page can hold fewer (the gateway stops a
  scan at 1 MB), so paging always continues until a page has no `last_key`.
- **WebGL:** `If-None-Match` is off unless you set `ContentCacheOptions.SendIfNoneMatch = true` (a header the
  gateway's CORS rules don't allow fails the browser's preflight). Copies are then refreshed by age.

### Assets

`Plaiful.Assets.LoadTextureAsync(record)` builds the file's address from the record's uuid on your CDN,
`{assetCdnUrl}/{uuid}/{uuid}.{png|jpg|webp}`, trying each extension in turn. It never uses the record's `img_url`
(a private address). Variants: `new TextureOptions { Variant = "depth" }`. Downloads are kept in a disk cache: a file
is revalidated with its ETag, and a URL versioned by the record's content hash (`image_hash`) is read from disk
directly.

### Environments

The build talks to the environment chosen in **Window › Plaiful** (stored in the config), unless a scripting define
overrides it: `PLAIFUL_ENV_DEV`, `PLAIFUL_ENV_STAGING` or `PLAIFUL_ENV_PROD` (for CI). Set it in the build target's
Player Settings: a define passed only as `BuildPlayerOptions.extraScriptingDefines` isn't visible to the editor, so the
build would keep the asset's environment.

Prod is guarded. In the editor, choosing prod, playing against prod and building for prod each ask first. In batch
mode (CI) nobody can answer, so a prod build or play session fails unless the run has `PLAIFUL_ALLOW_PROD=1` or the
`-plaifulAllowProd` argument.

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
- **Apple and Play Games through Plaiful** (phones, any game): `SignInWithAppleAsync(identityToken, rawNonce)` and
  `SignInWithPlayGamesAsync(serverAuthCode)` take your plugin's token (or set `AppleCredentialSource` /
  `PlayGamesAuthCodeSource` and call them with no arguments). Plaiful turns it into a sign-in to your Firebase project.
  The first time, a play-first player keeps their uid; an Apple or Play Games account that already has a player signs
  in as that player (`Plaiful.Auth.LastPlatformSignIn.PreviousUid` is the one left behind). Your team sets the game's
  mobile sign-in once, in the CMS (Provider keys › Mobile sign-in) or with `plaiful sign-in set` (the Firebase
  service account, the bundle ids, the Play Games OAuth client). Plaiful then registers the Android and iOS apps in
  your Firebase project; `plaiful env` brings their ids into the config. Until then the call fails as `not_configured` and its `ServerCode` names what's missing. The REST and
  Firebase Unity SDK providers do it; WebGL doesn't.
- **Events**: `Plaiful.Auth.SignedIn` and `UserChanged` (null on sign-out), on the main thread. Signing an anonymous
  player out loses them for good.

Which provider runs:

| Where | Provider | Google |
|---|---|---|
| Editor, Windows, macOS, Linux | `FirebaseRestAuth` (Firebase Auth's REST API) | `GoogleDesktopSignIn`: the browser, PKCE and a loopback redirect, through the Desktop OAuth client in **Window › Plaiful › Player sign-in** |
| WebGL | `FirebaseJsAuth` (`PlaifulFirebase.jslib`, the Firebase JS SDK from gstatic) | A popup (it opens on the next click if the browser blocks it). The game's host must be in Firebase's Authorized domains |
| iOS, Android | `FirebaseRestAuth` | Set `Plaiful.Auth.GoogleCredentialSource` to your Google Sign-In plugin's ID token. Apple and Play Games: `SignInWithAppleAsync`, `SignInWithPlayGamesAsync` |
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

### OVID: quests, encounters and lore

`Plaiful.Ovid` talks to OVID's REST API (`ovidApiUrl`) with the player's Firebase ID token. Every body names the
config's `productId` and the player's **uid** as `player_id` (never an email); the gateway refuses another
(`403 product_mismatch` / `player_mismatch`). A bare `403` (a rejected token) refreshes the token once and retries
once.

- **Session start:** `GetPlayerAsync()` (`/ovid/player/{uid}`; `Profile` is null for a player OVID hasn't seen),
  `GetMapAsync("SETTLEMENT", 500)` (`/game/ovid/map`; the limit counts every row, so set it above your place count),
  `GetPublicAsync("missions")` (no sign-in).
- **The map is kept on the device** per location type, like records: revalidated with its `ETag`, served offline or
  when the server refuses (`result.Cache` says so). `TryGetCachedMap("SETTLEMENT", out var map)` reads it at boot with
  no network; `GetMapAsync(type, limit, CacheReadMode.Refresh)` downloads again. `MapPlace` has `SourceUuid`, `Name`,
  `Position` (`TryGetPosition(out x, out y)`), `Shops`, `NeedsCuration`, `DungeonType`, `RuinType`, and every other
  field in `Extra`.
- **What's on offer:** `GetNarrativeAsync(request)` (`/v1/narrative`: entering a settlement, after each resolution)
  and `GetNpcOffersAsync(request)` (`/v1/npc-offers`). `NarrativeContextBuilder` builds the request from your game's
  clock, quest log, tags and level. These reads are retried on `503` and the like (they're safe to repeat).
- **Checks before you see a quest:** each must have the server's id, be your product's, and have something to play (a
  graph whose `entry` exists and whose nodes are all readable and typed, or `stages`). Set
  `PlaifulStartOptions.Ovid.Validation.PlayableAtoms` to your declaration's `atoms.allowed` and a quest using any other
  atom is dropped too. A quest is never lost quietly: dropped quests are in `response.Rejected` with the exact reason
  (the node, the field, the value), a `Code` (`QuestRejections`: `entry_missing`, `unreadable_node`, `no_quest_id`…)
  and the quest's `Raw` JSON, and they're logged.
- **What the server has sent, read anyway:** an archetype reference as a bare uuid string is `{ archetype_uuid }`; one
  quest in a list that isn't an object costs only itself; the id comes from `questId`, `quest_id`, `PK` or `SK`; a
  legacy `quest_context` (`main_quest`, `side_quest`, `bounty`, `exploration`, `daily_quest`) reads as `standard`.
- **Your own parse:** every quest the SDK hands you (narrative, NPC offers, pushes, the pool) has `quest.Raw`, the JSON
  exactly as the server sent it. Fields the SDK doesn't type are in `quest.Extra` (`summary`, `quest_intro`,
  `questgiver_full`, `journal`, `dialogue_trees`, `archetype_references`, `villains`…); `Destination`,
  `ObjectiveTarget` and `Summary` read the common ones.
- **Playing the graph:** `quest.EntryNode`, `quest.GetNode(id)`; each `QuestNode` has its atom (`Type`), `Goto`,
  `Exits` (branch), `Dialogue` (`DialogueTree`), `GiftItem`, `Optional`, and every atom's own fields in `Raw`.
  `node.StageType` is the stage word to report (`ask`, `explore`, `encounter`, `return`; none for `branch`).
  `quest.RewardAmounts()` is the quest's price per reward kind: grant it in your game.
- **Progress (never retried by themselves):** `StartQuestAsync`, `ReportStageAsync(new StageReport(id, stage, index,
  objectiveSatisfied))` (only the five stage words are accepted), `ResolveQuestAsync(id, success|fail|abandoned)` for
  every quest that ends, `ResolveEncounterAsync`, `DiscoverLoreAsync` (catalog ids), `VoteAsync` (1 to 5),
  `ReportWorldStateAsync` (`/v1/state-report`).
- **Lore:** `GetCodexAsync()`, `GetWorldCodexAsync()`, `GetEligibleLoreAsync(region, limit, npc)`.
- **A pool to preview:** `GetQuestPoolAsync(request)` is the quests this player can take now (a `/v1/narrative` request
  with `request_type: "QUEST"`; set `Settlement` for one place and `ForceRefresh` to include quests already delivered
  this window). Nothing is accepted until `StartQuestAsync`.
- **Resets (debug, "new game"):** `ResetSeriesAsync(seriesId)`, `ResetProgressAsync()` (clear your own quest log too:
  the narrative request sends it), then `ResetDeliveryAsync()` so the next narrative delivers again. Never retried.
- **A route the SDK has no call for:** `SendAsync("POST", "/v1/my-route", body)` sends it with the player's token,
  `product` and `player_id` in the body (`?product=` on a `GET` or `DELETE`), retries for a `GET` only, and the result
  on the main thread. The path is relative and stays on OVID (no scheme, host, `..` or encoded slash): anything else
  throws.

A value the server would refuse (an unknown `request_type`, a stage word that isn't one, a rating of 7) fails locally
with `bad_request` and server code `invalid_request`: nothing is sent.

### Live socket and interstitials

`Plaiful.Live` is one connection per session to `{prismWsUrl}?playerId={uid}&clientType=game`. Call
`ConnectAsync()` after sign-in (or set `PlaifulStartOptions.Live.ConnectOnStart`).

- **Handshake:** `authenticate` with the product, the uid and the player's real ID token. `invalid_token` or
  `auth_token_required` refreshes the token once and authenticates again; `not_approved` (show the access screen) and
  `access_not_configured` (a setup error) stop it: the state is `Refused`, `AuthFailed` says why, and it isn't
  retried. The server is adding a check of the token and the product on every game's socket (it only logs today).
  Once it enforces, `product_required` and `player_mismatch` (`LiveAuthErrors`) stop it too. The SDK already sends
  what that check needs.
- **Keeping it up:** a `ping` every 300 s; no `pong` within 30 s, or the socket closing, reconnects with backoff (1 s
  doubling to 30 s), authenticates again and re-sends the last `reportState`. Regaining focus pings at once.
- **State:** `ReportState(GameStates.Traveling, activeQuestIds)` on every game-state change. OVID checks for pushes
  on each report, and only when the active quests aren't empty; the phases are in `ovid-client.md` §3.7.
- **Pushes:** `EncounterPushed` gets an `EncounterPush` whose `Encounter` is a quest graph. The SDK sends `ackPush`
  (with `questId`) before raising it, raises each encounter once per session, and answers an unreadable push with
  `nackPush`. Call `NackPush(push, reason)` for one you can't play. Close a played one with
  `Plaiful.Ovid.ResolveInterstitialAsync(push, result)`: until then it comes again on the next connection.
- **Events** (on the main thread): `StateChanged`, `Connected`, `Disconnected`, `AuthFailed`, `EncounterPushed`,
  `PushRejected`, `QuestUpdated`, `WorldEvent`, `ArchetypeUpdated` (the server doesn't send the last three today),
  `Error`, and `MessageReceived` for every frame. `Send(JObject)` sends any frame with the product and player added.
- **WebGL** uses the browser's WebSocket through `PlaifulWebSocket.jslib`; everywhere else `ClientWebSocketTransport`
  (System.Net.WebSockets). In a browser the shared socket and OVID only answer listed origins (the ports in
  `game-client-integration.md` §3).

### THESPIS: characters players talk to

`Plaiful.Thespis` sends a player's line to one of your THESPIS characters over the live socket (the same connection
as OVID's pushes; the first line connects it). It needs THESPIS turned on for your product, the characters authored
(**THESPIS › Tuning Studio**, or `plaiful seed personas`), and a **verified** sign-in: the socket's handshake must
verify the player's token, so an anonymous player can chat only where the access mode lets them in and the product's
game Firebase project is recorded.

- **A line:** `SayAsync(personaId, text, options)` returns a `ThespisTurn` at once. Subscribe to `Chunk` (append),
  `TextReset` (clear) and `StatusChanged` (`thinking`, `generating`...), then await it. The reply's `Text` is the
  whole reply; `Delta` is what the character changed (apply it through your own rules: your game stays the authority);
  `State` is its mood and tension; `TaskJudgment` covers a guided task's steps (`task.MarkCovered(judgment)`, and send
  the task again every turn). `NarrateAsync(personaId, worldEvent)` lets the character react to something that
  happened.
- **Word by word:** the reply streams in as the character writes it (`ThespisSayOptions.Stream`, on by default; off
  gets it in one piece). `TextReset` means the character stopped to check something: clear and keep appending.
- **One line at a time:** lines wait their turn. Each line has an id (`turn.TurnId`, or `ThespisSayOptions.TurnId`);
  the server tags every frame of the reply with it, and a frame for another line is ignored. `turn.Cancel()` gives
  one up; one already sent still runs on the server (and stays in the character's memory), and the next line waits for
  its late reply (up to 30 s). No reply within 90 s is `timeout`; a dropped socket fails the line in flight
  (`disconnected`: it may have reached the character).
- **Refusals:** `auth_required` (an unverified socket) gets one fresh-token handshake and one more try, then fails with
  `unauthorized`; `not_approved` fails every line (`forbidden`; show the access screen). The socket stays up for
  pushes after a refused line.
- **Costs:** every line runs a model call (often two). Cap a line's length (`ThespisClientOptions.MaxMessageChars`,
  2000 by default) and the lines a session may send (`MaxLinesPerSession`). The server also caps a player's lines per
  hour; once that cap is switched on, a line over it fails with `throttled` (`ThespisErrors.ServerLineCap`; its
  `Error.Details["retryAfterS"]` says when to try again).
- **New game:** `ResetMemoryAsync("vale", "orin")` makes characters forget the player (`404 thespis_not_provisioned`
  when THESPIS isn't on for the product).
- **On the player's machine:** with `ThespisSayOptions.LocalRelease` (a release registered for players) and a
  `ThespisClientOptions.LocalGenerator`, the server sends the exact model request and your runtime (llama-server,
  Ollama) writes the line; when it can't, return `LocalGenerateReply.Fail("no_model")` and the server writes it.

### Wallet: balances, quest claims, spends

`Plaiful.Wallet` is your product's wallet, per your MIDAS declaration's `wallet` (`plaiful midas show`). Until the
declaration picks an option, every route answers `409` (`WalletErrors.IsWrongWalletOption`).

- **`wallet: "platform"`** (Plaiful keeps balances): `GetAsync()` for the kinds and balances (show these, never your own
  copy), `GetHistoryAsync()`, `ClaimAsync(questId, bonus: completedBonusSteps)` after the quest's resolution (the
  server prices it exactly as its `rewards` says and pays it once; a second claim is `AlreadyClaimed`; every claim names
  its completion with an `instance_id`, made for you unless you pass your own, so a retry never pays a repeatable quest
  twice). This is the reward claim for every game; Mana Burn's `/game/reward/claim` isn't in the SDK.
  `SpendAsync("scrap", 30, "shop")` (a new idempotency key per purchase; keep a `WalletSpendRequest` to retry it with
  the same key; `WalletErrors.IsInsufficient` when short: nothing was spent).
- **`wallet: "game"`** (your game keeps balances): `ReportAsync(entries)` with each earn or spend
  (`new WalletReportEntry("scrap", 40, "grant.quest")`; each gets its own key, so a batch sent twice records nothing
  twice).
- **Offline:** `QueueClaim(questId)` and `QueueReport(entries)` keep the call on disk and send it when they can (after
  sign-in, on focus, or `FlushAsync()`); `QueuedClaimPaid` says when a kept claim was paid. They're kept per player and
  only sent for that player. Spends aren't queued: a purchase needs the server's answer. A repeatable quest is paid at
  its own pace (up to `max_per_cycle` per cooldown window), counted when the claim arrives; a kept claim keeps its
  `instance_id`, so it's paid once even if it's sent in a later window.

### Onboarding: the studio's steps on top of your build's

`Plaiful.Onboarding` lets your studio change the game's onboarding (its FTUE) from the CMS without a new build. Your
build still decides what kinds of step exist and runs them; the SDK fetches the studio's changes and the player's
cohort, keeps the last good copy, merges them onto your steps, sends the standard funnel events and keeps progress in
the player's profile. (Pre-release, 0.9.0-beta.1; until your game's gateway has the route, it answers `404` and you
run your built-in steps.)

```csharp
var config = await Plaiful.Onboarding.LoadAsync();                // at launch, before the first step; ?build= Application.version
var manifest = Plaiful.Onboarding.Merge(MyBuiltInSteps(), config.Value);  // built-in < server rows < cohort
var progress = Plaiful.Onboarding.Progress.Load(profile);         // client_state.ftue
// your runtime walks manifest.Roots / ChildrenOf(id), skipping !manifest.IsActive(id) and completed steps
Plaiful.Onboarding.TrackTriggered(step);
Plaiful.Onboarding.TrackCompleted(step, durationMs);
progress.MarkCompleted(step.StepId, DateTime.UtcNow);
var saved = await Plaiful.Onboarding.Progress.SaveAsync(profile, progress);  // debounce it; carry on with saved.Value
```

- **Your steps:** build a list of `OnboardingStep` from your own step definitions (ids stable across builds; children
  by id; action and condition kinds from your vocabulary). Fields the model doesn't name go in `Extra` and an action's
  own fields in `Fields`.
- **The read:** `GET /game/onboarding?build=` with the player's token returns the config version, the server's rows
  and the player's cohort. It's kept per player and build and revalidated (`304`). `config.Value.Source` says what you
  got: `Network`, `Cache` (the kept copy; `IsCurrent` when a `304` confirmed it) or `BuiltInOnly` (no server
  onboarding, or offline with nothing kept). It never fails for the network.
- **The merge:** a row changes only the fields it has; an empty list never clears (only `clear` does); a row that
  overrides a step your build doesn't have is skipped; the cohort applies last and can switch steps off. A reward-only
  step (`reward_only`: rewards a tutorial you run in your own code pays through your `onboarding.reward` action) is
  never in the manifest, so your runner never schedules it. Pass
  `OnboardingMergeOptions.FromVocabulary(...)` to have kinds your build doesn't know named in `manifest.Warnings`
  (they're kept: you decide). Your built-in list is never changed.
- **Events:** `onboarding_step_triggered`, `_completed` (`duration_ms`), `_skipped` (`reason`) and
  `onboarding_completed`, each with the step, its intent and number, the cohort and the config version. Send what
  your game has.
- **Progress:** only `client_state.ftue` is touched; the rest of `client_state` is carried over. A save that lost to
  another is merged and saved again; a support reset (from the admin app) wins over the device's copy. Past 64 KiB a
  save is refused before it's sent. Saving your own `client_state` through a `ProfileSaver` too? Build it with
  `Plaiful.Onboarding.Progress.WithProgress(state, progress)`.
- **Built-in steps in the CMS:** export them with `OnboardingBuiltInManifest.Export(Application.version, steps)` to
  `resources/onboarding/<product>/builtin.json` and run `plaiful onboarding builtin publish`. The **Onboarding
  built-in steps** sample has a menu item that does it, and a launch script.

### Activity: what the player did

`Plaiful.Activity` reports what the player does, for the Chronicle and OVID's archetype classifier. Each report is a
type (your game's own word), optional details and the time it happened. Your game's activity declaration maps each type
to a category; a type it doesn't name is kept as `OTHER` and skipped by the classifier (logged once in development
builds). (Pre-release, 0.10.0-beta.1; until your game's gateway has the route, reports wait on the device.)

```csharp
await Plaiful.Activity.ReportAsync("PUZZLE_SOLVED", new Dictionary<string, object> { ["puzzle_id"] = "p-12", ["seconds"] = 41 });
Plaiful.Activity.Queue("ROOM_ENTERED");                     // fire and forget: goes with the next batch, a few seconds later
var recent = await Plaiful.Activity.RecentAsync(limit: 20); // newest first, OVID's rows too; poll with since: newest OccurredAt
```

- **Checked first:** a type is letters, digits, spaces, `-` or `_`, starting with a letter (sent upper case, `_` for
  spaces and hyphens); details are a `Dictionary<string, object>` or `JObject` of 4 KiB and 8 levels at most. A report
  that breaks them fails (`ActivityErrors.IsInvalid`, `ActivityErrors.Problems` by index) and isn't kept;
  `ReportManyAsync` is all or nothing.
- **Kept on the device:** every report is written to disk with its time, then sent, 25 a request. Offline or the server
  busy, the result is still `Ok` (`Queued`, `DeferredBy`) and the reports go later: after a backoff, on focus, after
  sign-in, or with the next report. The outbox holds 1000 reports (`MaxOutboxItems`); past that the oldest is dropped,
  with a warning and `QueuedReportDropped`.

### Session: one device at a time

`Plaiful.Session` keeps a player to one device. Claim after sign-in, before entering the game; the SDK heartbeats the
lease at the server's interval. (Pre-release, 0.10.0-beta.1; until your game's gateway has the routes, a claim fails
with `404`.)

```csharp
var claim = await Plaiful.Session.ClaimAsync();
if (!claim.Ok && SessionErrors.IsAlreadyActive(claim.Error))
    ShowPlayingElsewhere(SessionErrors.LastSeenSeconds(claim.Error));   // "Play here" → ClaimAsync(takeover: true)
else if (!claim.Ok && SessionErrors.IsTakeoverRateLimited(claim.Error))
    ShowTryLater(SessionErrors.RetryAfterSeconds(claim.Error));
Plaiful.Session.OnSuperseded += error => LeaveGame("You're playing on another device.");
Plaiful.Session.OnLost += error => BackToTitle();
```

- **`OnSuperseded`:** another device took over. Stop writing, save what's local, show a message and leave the game.
- **`OnLost`:** the server had no lease and the SDK couldn't claim it back (another device has it, or takeovers are
  rate limited). A heartbeat that gets no answer never ends the game: the lease is kept and tried at the next interval.
- **Release:** on quit, on `Plaiful.Shutdown` and before `Plaiful.Auth.SignOutAsync`, so the next device doesn't wait.
  Call `ReleaseAsync()` yourself before your own sign-out if your game signs players in itself.
- **The device id** is random, made once per install and kept in `PlayerPrefs` (never a synced save, never the hardware
  id); it's sent only to the claim. `StatusAsync()` says whether this install holds the lease.
- `PlaifulStartOptions.Session = new SessionClientOptions { AutoClaim = true }` claims at start and after each
  sign-in; `OnClaimed` and `LastClaim` carry the result.

### Player state: declared sections, saved with versions

`Plaiful.PlayerState` (also `Plaiful.Player.State`) is the player's state in the sections your game declares in
`declaration.player-state.json` (`plaiful player-state check | publish`). A `client` section (map, journal, loadouts)
is written by the game, checked against its schema; a `server` section (inventory, spellbook, anything of value)
changes only through actions, attempts and commits. (Pre-release, 0.11.0-beta.1; until your game's gateway has the
routes, a load fails with `404` and nothing is kept.)

```csharp
var load = await Plaiful.PlayerState.LoadAsync();              // at launch: the bundle, revalidated with its ETag
if (load.Ok && load.Value.Source == PlayerStateSource.Cache) ShowOfflineBadge(); // the copy kept on the device
var map = Plaiful.PlayerState.Get<MapSave>("map");             // your own class (Json.NET attributes); dates stay text
var cards = Plaiful.PlayerState.Records<Card>("cards");        // a collection: id, version, value
var saver = Plaiful.PlayerState.CreateSaver<MapSave>("map");   // client sections only
saver.Set(map);                                                // shown now (Get returns it), saved after 600 ms
saver.Conflict += c => saver.Resolve(Merge(c.Yours, c.Server)); // another write won: you merge, it never overwrites
Plaiful.PlayerState.Changed += change => { if (change.Includes("inventory")) Redraw(); };
```

- **Kept on the device, per player:** the bundle is revalidated with `If-None-Match` (a `304` serves the kept copy),
  every page past 4 MB is followed, and offline the kept copy is served (`Source` `Cache`, `IsCurrent` false, `Error`
  says why). `TryLoadCached()` shows it before the network answers.
- **Saves:** one `PUT` at a time with `expected_version`. Offline (or the game not caught up), the change stays shown,
  is kept on disk across restarts and sent later. `409 stale_version` reads the server's copy: if it's already your
  value (a lost answer) the save is done; otherwise the device takes the server's copy, `Conflict` carries both, and the
  saver waits for `Resolve(merged)` or `ReloadAsync()`. `422 invalid` / `413 too_large` drop the value
  (`PlayerStateErrors.Problems`). Server sections have no saver (`CreateSaver` throws).
- **Moving a whole-save game:** a game that `PUT`s one big save today maps each part of it to a section and its save
  class to `Get<T>` / `CreateSaver<T>`; pass converters it needs (`Vector2`, say) in `PlayerStateClientOptions.Json`.

### Actions: priced and applied by the server, exactly once

`Plaiful.Actions.RunAsync(actionId, inputs)` runs one of your declared actions (`craft.start`, `skill.fuse`,
`shop.buy`). You send the action and its inputs, never a price; the server checks the player can, prices it from MIDAS
and applies every change at once. The answer (sections, records, progression, balances) is already applied to
`Plaiful.PlayerState` and `Plaiful.Wallet` when the call completes.

```csharp
var r = await Plaiful.Actions.RunAsync("craft.start", new Dictionary<string, object> { ["recipe"] = id });
if (!r.Ok) switch (PlayerStateErrors.KindOf(r.Error))
{
    case PlayerStateErrorKind.Insufficient: ShowNotEnough(PlayerStateErrors.Shortfall(r.Error)); break; // kind, need, have
    case PlayerStateErrorKind.PreconditionFailed: ShowCantYet(PlayerStateErrors.FailedChecks(r.Error)); break;
    case PlayerStateErrorKind.AlreadyClaimed: MarkDone(PlayerStateErrors.ClaimId(r.Error)); break; // paid before: done
    case PlayerStateErrorKind.RateLimited: ShowSlowDown(); break;
    case PlayerStateErrorKind.Unavailable: ShowTryAgain(); break; // offline: running it again is safe
}
else foreach (var reward in r.Value.Rewards) ShowLoot(reward); // what the server picked: xp, currencies, items
```

- **Exactly once:** every run carries a request id, kept on disk until the server answers. With no answer, running
  the same action with the same inputs again reuses it (for 24 hours), so the server replays its stored result
  (`Replayed`) instead of charging twice. Pass your own `requestId` for one intent you rebuild later.
- **Never offline:** an action needs the server's answer; nothing is applied before it arrives. The result also has
  `Price`, `Changed` versions, `Offers` (redeem one as the next action's `offer` input) and `Minted` record ids.
- **Rewards:** when the server picks what an action pays (a dungeon pickup, an onboarding reward), `Rewards` lists it
  (`rewards: [{xp, currencies, items}]`, each a `RewardSummary`: `Xp` by track, `Currencies` by kind, `Items` as sent),
  already in `Balances`, the sections and progression; empty when it picked nothing.
- **Refusals:** the `PlayerStateErrors` helpers read the fields the server puts at the top of the error body
  (`Shortfall`: `kind`, `need`, `have`; `FailedChecks`: `failed`; `CurrentVersion`; `Problems`: `errors`;
  `CooldownUntil`: `until`; `FinishAfter`: `finish_after`; `ClaimId`: `claim_id`). `r.Error.Details` is the whole body.
  `already_claimed` means another request was paid for this claim before: treat it as done.

### Attempts: rewards from play on the device

`Plaiful.Attempts` is how a minigame pays (harvesting, lockpicking, a chest): the server rolls the reward before the
minigame and pays it once after.

```csharp
var a = await Plaiful.Attempts.StartAsync("harvest", node.Id);    // checks the target, cooldown and requirements; rolls the reward
if (!a.Ok && PlayerStateErrors.IsOnCooldown(a.Error)) ShowResting(PlayerStateErrors.CooldownUntil(a.Error));
var won = await PlayMinigame(a.Value);                             // a.Value.MinDuration at least; a.Value.Reward when revealed at start
var paid = await Plaiful.Attempts.FinishWhenAllowedAsync(a.Value, won);
if (paid.Ok && !paid.Value.Queued) ShowLoot(paid.Value.Rewards);   // Queued: offline, paid later (QueuedFinishSent)
```

- `FinishAfter` and `ExpiresAt` are on the device's clock (converted with the answer's `server_time`). A win sent
  before `FinishAfter` is refused here (`too_fast`, nothing sent); `FinishWhenAllowedAsync` waits for it.
- **Kept until paid:** the finish is written to disk before it's sent (and before the wait), and sent later after no
  answer or a restart; the server pays an attempt once. `attempt_expired` and `unknown_attempt` drop it
  (`QueuedFinishDropped`).

### Progression: levels on the server's curve, paid once per claim

`Plaiful.Progression` holds the player's tracks (`player`, and any your game declares) with XP and levels on the curve
in MIDAS (tunable without a build), and commits what was played.

```csharp
Plaiful.Progression.LeveledUp += up => ShowLevelUp(up.TrackId, up.To);
var r = await Plaiful.Progression.CommitAsync(new[] { new ProgressionEvent("quest", new Dictionary<string, object> { ["quest_id"] = id }) });
Plaiful.Progression.QueueCommit(new ProgressionEvent("dungeon", new Dictionary<string, object> { ["run_id"] = run }));  // fire and forget
var player = Plaiful.Progression.Track("player");                  // Xp, Level, Cap, NextLevelXp, Points["attribute_points"]
var xpFor10 = Plaiful.Progression.Curve("player").XpForLevel(10);   // for display; the server computes levels
```

- Each event names its claim on the server, so a commit pays once; each event's result is in `Results`. A commit with
  no answer is kept on disk with its request id and sent later (`Queued`; `QueuedCommitSent`).
- `LeveledUp` comes from any answer that moves a level: a commit, an action, an attempt or a reload.

### Analytics

`Plaiful.Analytics.Track("quest_started", props)` returns at once (false when the event was dropped). Pass a
`Dictionary<string, object>` or a `JObject` (an anonymous object works in the editor; IL2CPP may strip its getters).
Events go to the build environment's `analyticsIngestUrl` with its ingest key as `Authorization: Bearer`, the player's
uid as `user_id`, in gzipped batches of at most 500 events and 1 MB, from a queue on disk. They're sent every 30
seconds or at 20 events, on focus loss and on quit, and kept through outages; `429`/`Retry-After` and `5xx` back off
(up to a minute, remembered across launches). Without an ingest URL and key analytics is off and every call is a no-op;
`Plaiful.Analytics.StatusChanged` reports drops, acknowledgements, retries and pauses.

## What's in each version, and what's next

| | |
|---|---|
| **In 0.1** | `Plaiful.Core` (results and errors, the config model and the client-config parser, retries, paging, the asset URL rule, the disk cache), `Plaiful.Unity` (HTTP over `UnityWebRequest`, the main-thread dispatcher, `PlaifulConfig`), `Plaiful.Content` (records, textures), **Window › Plaiful** with Validate setup, the Quickstart sample's first half |
| **In 0.2** | `Plaiful.Auth` (play first, link Google or Apple; REST, WebGL and Firebase Unity SDK providers), `Plaiful.Player` (profile, saver, creations), `Plaiful.Analytics`, the CLI's sign-in in the window, one environment per build, Validate setup's sample read, the Quickstart's second half |
| **In 0.3** | `Plaiful.Live` (the live socket: handshake, heartbeat, reconnect, the router as events, ack and nack, state reports; native and WebGL transports), `Plaiful.Ovid` (the session reads, `/v1/narrative` and npc-offers with the quest checks, quest start, stage and resolution, encounters, lore and the codex, votes, state reports), the Quickstart's third part |
| **In 0.4** | `Plaiful.Thespis` (lines to characters over the live socket: streamed replies, deltas, mood, guided tasks, cancellation, refusals, local generation; memory reset), `Plaiful.Wallet` (balances, history, quest claims, spends, reports; the offline outbox), the Quickstart's fourth part |
| **In 0.5** | `plaiful init` writing the config for a Unity repo and the editor importing it, the prod guard for CI, the conformance suite, CI (dotnet, and EditMode on 2021.3, 2022.3 and 6), the WebGL quickstart proven in a browser, fixes for 2021.3 WebGL and iOS builds |
| **In 0.6** | Apple and Play Games sign-in through Plaiful, the game's mobile apps in the config, the contract version read back, THESPIS streaming with turn ids and the server's line cap, a wallet claim that names its completion, two more socket refusals |
| **In 0.7** | Records and the OVID map kept on the device (ETag and `304`, an 18-hour fallback, served offline, read synchronously at boot), `ContentQuery`, 1000-record pages, the three OVID resets, the quest pool, `SendAsync` for any OVID route, `OvidQuest.Raw`, the server's quest shapes tolerated, every rejected quest named with a code |
| **In 0.9 (beta)** | `Plaiful.Onboarding`: the game's onboarding read at launch with the player's cohort (kept on the device, revalidated, built-in only when there's none), merged onto the build's own steps, the standard funnel events, progress in the profile's `client_state.ftue`, the built-in steps exported for the CMS, and its sample |
| **In 0.10 (beta)** | `Plaiful.Activity` (reports of what the player did, checked, kept on the device and sent in batches; the player's recent activity) and `Plaiful.Session` (one device at a time: claim, takeover, the heartbeat at the server's interval, superseded and lost, release on quit and sign-out) |
| **In 0.11 (beta)** | `Plaiful.PlayerState` (the declared sections at launch, kept on the device and revalidated, client-section savers with versions and conflicts, kept offline), `Plaiful.Actions` (declared actions priced and applied by the server, exactly once, applied to the state and wallet), `Plaiful.Attempts` (server-issued attempts for rewards from play on the device, finishes kept until paid) and `Plaiful.Progression` (tracks, curves, commits paid once per claim, queued offline, level-ups), and their sample |
| **U5** | Mana Burn on the SDK. Mana Burn's whole client runs on the SDK in dev (see [What's proven](#whats-proven-and-what-isnt)). Its prod waits for that move to finish |

## What's live on the platform

The server side of 0.6 and 0.7 is live in **dev and staging**, as of 2026-12-04. Prod gets it once Mana Burn, Plaiful's
own game, has finished moving onto the SDK. Live in dev and staging:

- **Apple and Play Games sign-in**, the routes behind `SignInWithAppleAsync` and `SignInWithPlayGamesAsync`. Each game
  still needs its mobile sign-in set once: in the CMS (Provider keys › Mobile sign-in), or with `plaiful sign-in`
  (CLI 0.24.0 or later). Until it's set, the call fails as `not_configured`.
- **The game's mobile apps in the config** (`firebase.apps.android` and `.ios`). `plaiful env` brings them in.
- **The contract version** on every answer (`X-Plaiful-Contract`).
- **THESPIS replies word by word**, each frame tagged with its line's `turnId`.
- **The THESPIS line cap.** The server counts each player's lines per hour. For now it only logs a line over the cap;
  once it refuses, the line fails as `throttled`.
- **The wallet's `instance_id`**: a claim that names its completion is paid once.
- **`ETag` and `304` on `/game/{agent}` and `/game/ovid/map`**: a kept copy of records or the map is revalidated
  instead of downloaded again.

In an environment without them, the SDK still works: Apple and Play Games sign-in fail, replies come in one piece, and
kept copies are refreshed by age (18 hours).

The CLI's current version, 0.29.0, is public on npm (`@plaiful/cli`).

## What's proven, and what isn't

Proven:

- **Mana Burn's whole client on the SDK**, in dev, in the Unity 6 editor on Windows: play-first anonymous sign-in and
  account linking (through the Firebase Unity SDK provider), the live socket, wallet reads, analytics, records and the
  OVID map kept on the device and revalidated, and OVID.
- THESPIS, live, on a test game's dev (ShatterDelve).
- The WebGL quickstart, in a browser, built with Unity 6.
- A standalone Windows 64-bit build (Unity 6, Mono) of v0.7.0, installed from the Git URL, against a test game's dev:
  it started, signed in an anonymous player (the same one again on the next launch), sent an analytics event that
  arrived, and kept a records list on the device that the next launch served without a network call.
- **Unity 2021.3.45f2, the oldest supported version** (2026-12-07): all 53 EditMode tests pass, and the same standalone
  Windows 64-bit (Mono) check passes, built and run twice against a test game's dev: start, anonymous sign-in, records
  from the server then from the device, analytics, the disk cache.
- **IL2CPP on Windows** (2021.3.45f2, 2026-12-07): the same check built with IL2CPP, at Minimal and at High managed
  stripping, passes both runs. Those five checks cover sign-in, records, analytics and the cache; the live socket,
  OVID, THESPIS and the wallet haven't run in an IL2CPP build yet.
- Play Games sign-in, live, on an Android device (Mana Burn's client, 2026-12-06).
- The 53 EditMode tests, in Unity 6, in a local project.
- The dotnet tests and the conformance suite, on every push (GitHub Actions).

Not proven yet:

- A macOS build; the live socket, OVID, THESPIS and the wallet in an IL2CPP build.
- iOS builds on a device, and Apple sign-in live.
- Unity 2022.3. Its EditMode tests run only by hand (below).
- A wallet spend, live. The conformance suite checks it against a recorded fixture.

For a coding agent in a Unity game repo, the `CLAUDE.md` to paste is in Plaiful's docs: `plaiful docs read
unity-client` ("A CLAUDE.md for your Unity repo").

## Support

Report a problem through Plaiful: use the **Report** button at the top of any page in the Plaiful CMS, or ask Delphi,
Plaiful's guide in the CMS. Say which SDK version you're on, your Unity version and the platform you built for.
[CONTRIBUTING.md](CONTRIBUTING.md) has the details.

This repo doesn't take outside contributions, and its issues are off.

## Develop

The package is at the repo root. `Tests~/` is ignored by Unity:

```
dotnet test "Tests~/Core.Tests"     # Plaiful.Core, built as .NET Standard 2.1 with C# 9 (Unity 2021.3's limits)
dotnet build "Tests~/Core.Build"    # the same, warnings as errors
```

The live socket's protocol (`LiveSession`), its router and backoff, OVID's request building, checks and REST client,
THESPIS's chat (`ThespisChat`: the turn queue, streaming, refusals, local generation), the wallet's requests and
outbox, onboarding's read, merge, events and progress, activity's checks and outbox, and the session lease's keeper are in `Plaiful.Core`, so `dotnet test` covers them; one test runs the native transport against a local
WebSocket server.

### The conformance suite

`Tests~/Conformance/v0.1/` holds the contract as data: one JSON file per scenario (config, the asset URL rule, records and their device cache,
the profile, OVID (its map cache, resets and quest shapes too), the live socket, THESPIS, analytics, the wallet, the contract version). Each names the steps a client takes, every request
or socket frame it must send, the server's answers (recorded from the server code, or from its golden tests with the
prose replaced, in `recorded/`), and what the client must end up with. `dotnet test` runs them against a mock server
(`Tests~/Core.Tests/Conformance`).

A request matches when it has every field the fixture lists (others are allowed); `"$any"` means present and
`"$absent"` means missing; `{name}` is a value from the fixture's `config` or `vars`. A step with `"offline": true` runs
with the network down (no request reaches the server), and `clock.advance` moves the device's clock (the cache's age). The files are engine-neutral: another
SDK runs them with its own driver. They live here until the platform publishes a contract spec.

### CI

`.github/workflows/ci.yml` runs the dotnet tests and build on every push and pull request. Its EditMode jobs (Unity
2021.3.45f2, 2022.3.62f2 and 6000.3.9f1, through GameCI) are skipped: they need a Unity licence in the repo's Actions
secrets (`UNITY_EMAIL`, `UNITY_PASSWORD`, and `UNITY_SERIAL` from a Pro seat, or `UNITY_LICENSE` from a `.ulf` file),
and the repo has none. A free Personal licence activated in Unity Hub 3 doesn't produce a `.ulf` file, so in practice
these jobs need a Pro seat. The Unity tests run locally instead (below).

### Unity tests

Run the EditMode tests before every release tag, in Unity 6 and in 2021.3.45f2 (the oldest supported version), and
don't tag until all of them pass. CI doesn't run them.

Add the package to a project by path (`"com.plaiful.sdk": "file:<path to this repo>"`), add
`"testables": ["com.plaiful.sdk"]` to its `manifest.json`, and run the EditMode tests in the Test Runner.

Keep to C# 9: no file-scoped namespaces, no records, no `init` accessors, no `Awaitable`.
