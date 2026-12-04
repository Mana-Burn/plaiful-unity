# Plaiful SDK for Unity

Connects a Unity game to its Plaiful product: the product's settings for every environment, the player's sign-in
(play first as an anonymous player, link Google or Apple later), their profile and creations, analytics, the
product's records from its own gateway, their art from its CDN, OVID's quests, encounters and lore, the live
socket that pushes interstitial encounters, THESPIS characters players talk to, and the game's wallet. **Window ›
Plaiful** signs you in, writes the settings and checks the setup.

Unity 2021.3 (from 2021.3.45f2), 2022.3 LTS and Unity 6. Apache-2.0.

Version 0.7.0. It implements client contract 0.1. What's in each version, and what's proven so far, is at the end
([What's in each version](#whats-in-each-version-and-whats-next), [What's proven](#whats-proven-and-what-isnt)).

## Install

In Unity, **Window › Package Manager › + › Add package from git URL**, and paste:

```
https://github.com/Mana-Burn/plaiful-unity.git
```

The URL alone gets the newest `main`. To stay on one version, add its tag, for example
`https://github.com/Mana-Burn/plaiful-unity.git#v0.7.0`. Or add it to `Packages/manifest.json`:

```json
"com.plaiful.sdk": "https://github.com/Mana-Burn/plaiful-unity.git"
```

The repo is private for now: Git on your machine needs access to it.

## Quickstart

### 1. Write the config

From the terminal, in the game's repo:

```
plaiful login
plaiful init <your product>
```

`plaiful init` sees the Unity project and writes `Assets/Plaiful/plaiful-config.json`: dev from Plaiful (with the dev
analytics ingest key, for the product's editors), and staging and prod from their CDN copies once their CDN is known.
The SDK imports it into `Assets/Plaiful/Resources/PlaifulConfig.asset` whenever Unity sees it change. Commit the
asset; the JSON stays out of git (`plaiful init` adds it to `Assets/Plaiful/.gitignore`). `plaiful env` rewrites it.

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
| **U5** | Mana Burn on the SDK. Not started: it waits for Mana Burn's players to move from their email to their Firebase uid, and for Mana Burn's client to send the product and a real token on the socket |

## What's proven, and what isn't

Proven:

- THESPIS, live, on a test game's dev (ShatterDelve).
- The WebGL quickstart, in a browser, built with Unity 6.
- The 53 EditMode tests, in Unity 6, in a local project (0.7.0). The THESPIS streaming test is timing-sensitive: it
  sometimes misses the chunk and passes on a rerun.
- The dotnet tests and the conformance suite, on every push (GitHub Actions).

Not proven yet:

- The quickstart on Windows, macOS, iOS and Android builds.
- The EditMode tests on 2021.3 and 2022.3 in CI: those jobs are skipped until the repo has a Unity licence (below).
- The wallet, live: no game has published a MIDAS declaration with a wallet yet. The conformance suite checks it
  against a recorded fixture.
- Apple and Play Games sign-in, and the registration of a game's mobile apps, live.

Parts of 0.6 wait for a platform release that isn't out yet: the Apple and Play Games routes, the mobile apps in the
config, the contract version on answers, word-by-word THESPIS replies, the line cap and the wallet's `instance_id`
check. `plaiful sign-in` waits for the next CLI. Until then Apple and Play Games sign-in fail (`not_found` while the
route isn't there, `not_configured` while the game's settings aren't), THESPIS replies come in one piece, and the
SDK has no server version to compare. Everything else works today.

Parts of 0.7 wait for the platform release with PLAI-245's server side: the `ETag`s and `304`s on `/game/{agent}` and
`/game/ovid/map`. Until then a kept copy is refreshed by age (18 hours) instead of revalidated, and served offline as
described.

Not done: an OpenUPM listing, and a tagged release.

For a coding agent in a Unity game repo, the `CLAUDE.md` to paste is in Plaiful's docs: `plaiful docs read
unity-client` ("A CLAUDE.md for your Unity repo").

## Develop

The package is at the repo root. `Tests~/` is ignored by Unity:

```
dotnet test "Tests~/Core.Tests"     # Plaiful.Core, built as .NET Standard 2.1 with C# 9 (Unity 2021.3's limits)
dotnet build "Tests~/Core.Build"    # the same, warnings as errors
```

The live socket's protocol (`LiveSession`), its router and backoff, OVID's request building, checks and REST client,
THESPIS's chat (`ThespisChat`: the turn queue, streaming, refusals, local generation) and the wallet's requests and
outbox are in `Plaiful.Core`, so `dotnet test` covers them; one test runs the native transport against a local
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
2021.3.45f2, 2022.3.62f2 and 6000.3.9f1, through GameCI) need a Unity licence in the repo's Actions secrets:
`UNITY_EMAIL`, `UNITY_PASSWORD`, and `UNITY_LICENSE` (the contents of a Personal licence's `.ulf` file) or
`UNITY_SERIAL` (a Pro serial). Without them those jobs are skipped, and the run says so. The repo has none yet, so
only the dotnet job runs.

### Unity tests

Unity tests: add the package to a project by path (`"com.plaiful.sdk": "file:<path to this repo>"`), add
`"testables": ["com.plaiful.sdk"]` to its `manifest.json`, and run the EditMode tests in the Test Runner.

Keep to C# 9: no file-scoped namespaces, no records, no `init` accessors, no `Awaitable`.
