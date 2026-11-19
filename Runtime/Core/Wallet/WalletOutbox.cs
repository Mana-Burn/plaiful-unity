using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>A wallet call kept for later (played offline, or the server didn't answer).</summary>
    public sealed class WalletOutboxItem
    {
        /// <summary>A quest claim.</summary>
        public const string ClaimType = "claim";

        /// <summary>Earning and spending reported (wallet "game").</summary>
        public const string ReportType = "report";

        /// <summary>The item's id.</summary>
        public string Id { get; set; }

        /// <summary><see cref="ClaimType"/> or <see cref="ReportType"/>.</summary>
        public string Type { get; set; }

        /// <summary>The player it's for (the uid at the time): it's only ever sent for that player.</summary>
        public string Uid { get; set; }

        /// <summary>The request body, as it will be sent.</summary>
        public JObject Body { get; set; }

        /// <summary>When it was queued (Unix milliseconds).</summary>
        public long CreatedMs { get; set; }

        /// <summary>How many times it was tried.</summary>
        public int Attempts { get; set; }

        /// <summary>The last failure, or null.</summary>
        public string LastError { get; set; }

        internal JObject ToJson()
        {
            return new JObject
            {
                ["id"] = Id, ["type"] = Type, ["uid"] = Uid, ["body"] = Body, ["createdMs"] = CreatedMs, ["attempts"] = Attempts,
                ["lastError"] = LastError,
            };
        }

        internal static WalletOutboxItem FromJson(JToken t)
        {
            var body = JsonRead.Obj(t, "body");
            var type = JsonRead.Str(t, "type");
            if (body == null || (type != ClaimType && type != ReportType) || string.IsNullOrEmpty(JsonRead.Str(t, "uid"))) return null;
            return new WalletOutboxItem
            {
                Id = JsonRead.Str(t, "id") ?? WalletKeys.New("ob_"), Type = type, Uid = JsonRead.Str(t, "uid"), Body = body,
                CreatedMs = JsonRead.Long(t, "createdMs") ?? 0, Attempts = JsonRead.Int(t, "attempts"), LastError = JsonRead.Str(t, "lastError"),
            };
        }
    }

    /// <summary>Keeps the wallet outbox between runs. Called one call at a time.</summary>
    public interface IWalletOutboxStore
    {
        /// <summary>The saved items, oldest first (empty when there are none or they can't be read).</summary>
        List<WalletOutboxItem> Load();

        /// <summary>Replaces the saved items.</summary>
        void Save(IReadOnlyList<WalletOutboxItem> items);
    }

    /// <summary>An outbox that lasts only as long as the process.</summary>
    public sealed class MemoryWalletOutboxStore : IWalletOutboxStore
    {
        private string _json;

        /// <inheritdoc />
        public List<WalletOutboxItem> Load()
        {
            return _json == null ? new List<WalletOutboxItem>() : FileWalletOutboxStore.Parse(_json);
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<WalletOutboxItem> items)
        {
            _json = FileWalletOutboxStore.Serialize(items);
        }
    }

    /// <summary>The outbox as one JSON file, written to a temporary file and swapped in. One file per environment and product.</summary>
    public sealed class FileWalletOutboxStore : IWalletOutboxStore
    {
        /// <summary>Creates a store at <paramref name="path"/>.</summary>
        public FileWalletOutboxStore(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            Path = path;
        }

        /// <summary>The outbox file.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public List<WalletOutboxItem> Load()
        {
            try
            {
                if (!File.Exists(Path) || new FileInfo(Path).Length > 8L * 1024 * 1024) return new List<WalletOutboxItem>();
                return Parse(File.ReadAllText(Path, Encoding.UTF8));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                PlaifulLog.Warning("The wallet outbox couldn't be read: " + e.Message);
                return new List<WalletOutboxItem>();
            }
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<WalletOutboxItem> items)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (items == null || items.Count == 0)
                {
                    if (File.Exists(Path)) File.Delete(Path);
                    return;
                }

                var tmp = Path + ".tmp";
                File.WriteAllText(tmp, Serialize(items), new UTF8Encoding(false));
                if (File.Exists(Path)) File.Replace(tmp, Path, null);
                else File.Move(tmp, Path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PlatformNotSupportedException)
            {
                PlaifulLog.Warning("The wallet outbox couldn't be saved: " + e.Message);
            }
        }

        /// <summary>The outbox file's JSON.</summary>
        public static string Serialize(IReadOnlyList<WalletOutboxItem> items)
        {
            return new JObject { ["v"] = 1, ["items"] = new JArray((items ?? Array.Empty<WalletOutboxItem>()).Select(i => (object)i.ToJson()).ToArray()) }.ToString(Formatting.None);
        }

        /// <summary>Reads an outbox file's JSON; anything unreadable is skipped (a damaged file reads as empty).</summary>
        public static List<WalletOutboxItem> Parse(string json)
        {
            var list = new List<WalletOutboxItem>();
            try
            {
                if (JToken.Parse(json) is JObject o && o["items"] is JArray a)
                {
                    foreach (var t in a)
                    {
                        var item = WalletOutboxItem.FromJson(t);
                        if (item != null) list.Add(item);
                    }
                }
            }
            catch (JsonException)
            {
            }

            return list;
        }
    }

    /// <summary>Settings for a <see cref="WalletOutbox"/>.</summary>
    public sealed class WalletOutboxOptions
    {
        /// <summary>The most items kept; queueing past it is refused. Default 500.</summary>
        public int MaxItems { get; set; } = 500;

        /// <summary>The clock (Unix milliseconds). Defaults to the system clock.</summary>
        public Func<long> NowMs { get; set; }

        /// <summary>Awaited after each request, to continue on the outbox's thread (the Unity layer: the main thread). Null: none.</summary>
        public Func<Task> Resume { get; set; }
    }

    /// <summary>What one <see cref="WalletOutbox.FlushAsync"/> did.</summary>
    public sealed class WalletFlushResult
    {
        internal WalletFlushResult(int sent, int dropped, int remaining, PlaifulError stoppedBy)
        {
            Sent = sent;
            Dropped = dropped;
            Remaining = remaining;
            StoppedBy = stoppedBy;
        }

        /// <summary>Items the server took.</summary>
        public int Sent { get; }

        /// <summary>Items the server refused for good (see <see cref="WalletOutbox.Dropped"/>).</summary>
        public int Dropped { get; }

        /// <summary>Items still waiting (for this player or another).</summary>
        public int Remaining { get; }

        /// <summary>Why the flush stopped early (offline, signed out, the wallet option not set yet), or null.</summary>
        public PlaifulError StoppedBy { get; }
    }

    /// <summary>
    /// Quest claims and earn/spend reports kept until the server takes them, so a game played offline is paid later.
    /// Both are safe to send again: the server pays a quest once per player, and records each report entry once by its
    /// idempotency key. (A repeatable quest is paid at most once per cooldown window, counted when the claim arrives:
    /// a claim that reached the server but whose answer was lost can be paid again if it's re-sent in a later window.)
    /// Spends aren't queued: a purchase needs the server's answer now. Items are kept per player (uid) and only sent
    /// for that player. Sent oldest first; consecutive reports go together, up to 100 entries a request.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class WalletOutbox
    {
        private readonly WalletRestClient _api;
        private readonly IWalletOutboxStore _store;
        private readonly Func<string> _uid;
        private readonly WalletOutboxOptions _options;
        private readonly List<WalletOutboxItem> _items;
        private Task<WalletFlushResult> _flushing;

        /// <summary>Creates the outbox and loads what was kept.</summary>
        public WalletOutbox(WalletRestClient api, IWalletOutboxStore store, Func<string> uid, WalletOutboxOptions options = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _store = store ?? new MemoryWalletOutboxStore();
            _uid = uid ?? (() => null);
            _options = options ?? new WalletOutboxOptions();
            _items = _store.Load();
        }

        /// <summary>A kept claim was paid (or was already claimed).</summary>
        public event Action<WalletOutboxItem, WalletClaim> Claimed;

        /// <summary>Kept reports were recorded (the items sent together, and the server's count).</summary>
        public event Action<IReadOnlyList<WalletOutboxItem>, WalletReport> Reported;

        /// <summary>The server refused an item for good (a quest that isn't live, a bad entry...); it's removed.</summary>
        public event Action<WalletOutboxItem, PlaifulError> Dropped;

        /// <summary>Every item kept, oldest first.</summary>
        public IReadOnlyList<WalletOutboxItem> Items => _items.ToList();

        /// <summary>How many items are kept (for every player).</summary>
        public int Count => _items.Count;

        /// <summary>Keeps a quest claim for the signed-in player; <see cref="FlushAsync"/> sends it. Returns the item's id.</summary>
        public PlaifulResult<string> QueueClaim(string questId, string instanceId = null, IEnumerable<string> bonus = null)
        {
            var body = WalletRequests.Claim(questId, instanceId, bonus);
            return body.Ok ? Add(WalletOutboxItem.ClaimType, body.Value) : body.AsFailure<string>();
        }

        /// <summary>Keeps earning and spending (wallet "game") for the signed-in player; <see cref="FlushAsync"/> sends it.</summary>
        public PlaifulResult<string> QueueReport(IEnumerable<WalletReportEntry> entries)
        {
            var body = WalletRequests.Report(entries);
            return body.Ok ? Add(WalletOutboxItem.ReportType, body.Value) : body.AsFailure<string>();
        }

        /// <summary>Removes every item (for every player).</summary>
        public void Clear()
        {
            _items.Clear();
            _store.Save(_items);
        }

        /// <summary>
        /// Sends the signed-in player's items, oldest first. Stops at the first failure that would fail the rest too
        /// (offline, a timeout, 429 or 5xx, signed out, 403, or the declaration's wallet option not set yet: the items
        /// stay); drops an item the server refuses for itself (400, 404, <c>409 not_live</c> / <c>not_priced</c>). One
        /// flush at a time: a call while one runs returns that one.
        /// </summary>
        public Task<WalletFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (_flushing != null && !_flushing.IsCompleted) return _flushing;
            _flushing = Flush(cancellationToken);
            return _flushing;
        }

        private PlaifulResult<string> Add(string type, JObject body)
        {
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: a claim or report is the signed-in player's."));
            if (_items.Count >= _options.MaxItems) return PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.Throttled, 0, "outbox_full", "The wallet outbox holds " + _options.MaxItems + " items: flush it before queueing more."));
            var item = new WalletOutboxItem { Id = WalletKeys.New("ob_"), Type = type, Uid = uid, Body = body, CreatedMs = Now() };
            _items.Add(item);
            _store.Save(_items);
            return PlaifulResult<string>.Success(item.Id, 0);
        }

        private async Task<WalletFlushResult> Flush(CancellationToken cancellationToken)
        {
            var sent = 0;
            var dropped = 0;
            PlaifulError stopped = null;
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return new WalletFlushResult(0, 0, _items.Count, new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."));
            var splitReports = false;
            while (stopped == null)
            {
                var mine = _items.Where(i => i.Uid == uid).ToList();
                if (mine.Count == 0) break;
                var head = mine[0];
                var batch = new List<WalletOutboxItem> { head };
                if (head.Type == WalletOutboxItem.ReportType && !splitReports)
                {
                    var entries = Entries(head).Count;
                    foreach (var next in mine.Skip(1))
                    {
                        var n = Entries(next).Count;
                        if (next.Type != WalletOutboxItem.ReportType || entries + n > WalletRequests.MaxReportEntries) break;
                        batch.Add(next);
                        entries += n;
                    }
                }

                PlaifulError error;
                if (head.Type == WalletOutboxItem.ClaimType)
                {
                    var bonus = (head.Body["bonus"] as JArray)?.Select(t => t.ToString()).ToList();
                    var r = await _api.ClaimAsync((string)head.Body["quest_id"], (string)head.Body["instance_id"], bonus, cancellationToken);
                    if (_options.Resume != null) await _options.Resume();
                    error = r.Ok ? null : r.Error;
                    if (r.Ok)
                    {
                        Remove(batch);
                        sent++;
                        Raise(Claimed, head, r.Value);
                    }
                }
                else
                {
                    var r = await _api.ReportAsync(batch.SelectMany(Entries).ToList(), cancellationToken);
                    if (_options.Resume != null) await _options.Resume();
                    error = r.Ok ? null : r.Error;
                    if (r.Ok)
                    {
                        Remove(batch);
                        sent += batch.Count;
                        Raise(Reported, (IReadOnlyList<WalletOutboxItem>)batch, r.Value);
                    }
                }

                splitReports = false;
                if (error == null) continue;
                foreach (var i in batch)
                {
                    i.Attempts++;
                    i.LastError = error.ToString();
                }

                if (KeepsEverything(error))
                {
                    stopped = error;
                    _store.Save(_items);
                    break;
                }

                if (batch.Count > 1)
                {
                    // One of the reports sent together was refused: send them one by one to find it.
                    splitReports = true;
                    continue;
                }

                Remove(batch);
                dropped++;
                PlaifulLog.Warning("The wallet refused a kept " + head.Type + " for good (" + error + "); it's dropped.");
                Raise(Dropped, head, error);
            }

            return new WalletFlushResult(sent, dropped, _items.Count, stopped);
        }

        /// <summary>True for a failure that isn't about the item: keep everything and stop.</summary>
        private static bool KeepsEverything(PlaifulError e)
        {
            if (e.IsTransient || e.Code == PlaifulErrorCode.Cancelled || e.Code == PlaifulErrorCode.NotConfigured ||
                e.Code == PlaifulErrorCode.Unauthorized || e.Code == PlaifulErrorCode.Forbidden || e.Code == PlaifulErrorCode.InvalidResponse)
            {
                return true;
            }

            // The declaration's wallet option or the economy package may be set later; the route itself is missing (an old product).
            if (e.Code == PlaifulErrorCode.Conflict) return e.ServerCode != WalletErrors.NotLive && e.ServerCode != WalletErrors.NotPriced;
            if (e.Code == PlaifulErrorCode.NotFound) return e.ServerCode != WalletErrors.NoQuest;
            return false;
        }

        private static List<WalletReportEntry> Entries(WalletOutboxItem item)
        {
            return ((item.Body["entries"] as JArray) ?? new JArray()).OfType<JObject>().Select(WalletReportEntry.FromJson).ToList();
        }

        private static void Raise<TA, TB>(Action<TA, TB> handler, TA a, TB b)
        {
            if (handler == null) return;
            foreach (Action<TA, TB> one in handler.GetInvocationList())
            {
                try
                {
                    one(a, b);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A wallet outbox handler threw: " + e);
                }
            }
        }

        private void Remove(List<WalletOutboxItem> batch)
        {
            foreach (var i in batch) _items.Remove(i);
            _store.Save(_items);
        }

        private long Now()
        {
            return _options.NowMs != null ? _options.NowMs() : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }
}
