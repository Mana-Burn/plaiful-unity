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
    /// <summary>An activity report kept until the server takes it.</summary>
    public sealed class ActivityOutboxItem
    {
        /// <summary>The item's id.</summary>
        public string Id { get; set; }

        /// <summary>The player it's for (the uid when it was queued): it's only ever sent for that player.</summary>
        public string Uid { get; set; }

        /// <summary>The report as it will be sent (<c>{activity_type, details?, occurred_at}</c>).</summary>
        public JObject Entry { get; set; }

        /// <summary>When it was queued (Unix milliseconds).</summary>
        public long CreatedMs { get; set; }

        /// <summary>How many times it was tried.</summary>
        public int Attempts { get; set; }

        /// <summary>The last failure, or null.</summary>
        public string LastError { get; set; }

        /// <summary>The report's type (upper case).</summary>
        public string ActivityType => (string)Entry?["activity_type"];

        internal JObject ToJson()
        {
            return new JObject { ["id"] = Id, ["uid"] = Uid, ["entry"] = Entry, ["createdMs"] = CreatedMs, ["attempts"] = Attempts, ["lastError"] = LastError };
        }

        internal static ActivityOutboxItem FromJson(JToken t)
        {
            var entry = JsonRead.Obj(t, "entry");
            if (entry == null || string.IsNullOrEmpty(JsonRead.Str(entry, "activity_type")) || string.IsNullOrEmpty(JsonRead.Str(t, "uid"))) return null;
            return new ActivityOutboxItem
            {
                Id = JsonRead.Str(t, "id") ?? WalletKeys.New("ac_"), Uid = JsonRead.Str(t, "uid"), Entry = entry,
                CreatedMs = JsonRead.Long(t, "createdMs") ?? 0, Attempts = JsonRead.Int(t, "attempts"), LastError = JsonRead.Str(t, "lastError"),
            };
        }
    }

    /// <summary>Keeps the activity outbox between runs. Called one call at a time.</summary>
    public interface IActivityOutboxStore
    {
        /// <summary>The saved items, oldest first (empty when there are none or they can't be read).</summary>
        List<ActivityOutboxItem> Load();

        /// <summary>Replaces the saved items.</summary>
        void Save(IReadOnlyList<ActivityOutboxItem> items);
    }

    /// <summary>An activity outbox that lasts only as long as the process.</summary>
    public sealed class MemoryActivityOutboxStore : IActivityOutboxStore
    {
        private string _json;

        /// <inheritdoc />
        public List<ActivityOutboxItem> Load()
        {
            return _json == null ? new List<ActivityOutboxItem>() : FileActivityOutboxStore.Parse(_json);
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<ActivityOutboxItem> items)
        {
            _json = FileActivityOutboxStore.Serialize(items);
        }
    }

    /// <summary>The activity outbox as one JSON file, written to a temporary file and swapped in. One file per environment and product.</summary>
    public sealed class FileActivityOutboxStore : IActivityOutboxStore
    {
        /// <summary>Creates a store at <paramref name="path"/>.</summary>
        public FileActivityOutboxStore(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            Path = path;
        }

        /// <summary>The outbox file.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public List<ActivityOutboxItem> Load()
        {
            try
            {
                if (!File.Exists(Path) || new FileInfo(Path).Length > 16L * 1024 * 1024) return new List<ActivityOutboxItem>();
                return Parse(File.ReadAllText(Path, Encoding.UTF8));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                PlaifulLog.Warning("The activity outbox couldn't be read: " + e.Message);
                return new List<ActivityOutboxItem>();
            }
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<ActivityOutboxItem> items)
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
                PlaifulLog.Warning("The activity outbox couldn't be saved: " + e.Message);
            }
        }

        /// <summary>The outbox file's JSON.</summary>
        public static string Serialize(IReadOnlyList<ActivityOutboxItem> items)
        {
            return new JObject { ["v"] = 1, ["items"] = new JArray((items ?? Array.Empty<ActivityOutboxItem>()).Select(i => (object)i.ToJson()).ToArray()) }.ToString(Formatting.None);
        }

        /// <summary>Reads an outbox file's JSON; anything unreadable is skipped (a damaged file reads as empty).</summary>
        public static List<ActivityOutboxItem> Parse(string json)
        {
            var list = new List<ActivityOutboxItem>();
            try
            {
                // Dates stay text: a kept report goes out exactly as it was queued.
                JToken root;
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                {
                    root = JToken.ReadFrom(reader);
                }

                if (root is JObject o && o["items"] is JArray a)
                {
                    foreach (var t in a)
                    {
                        var item = ActivityOutboxItem.FromJson(t);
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

    /// <summary>Settings for an <see cref="ActivityOutbox"/>.</summary>
    public sealed class ActivityOutboxOptions
    {
        /// <summary>The most reports kept (for every player). Past it the oldest is dropped, with a warning. Default 1000.</summary>
        public int MaxItems { get; set; } = 1000;

        /// <summary>The wait after the first failed send that may pass (offline, a timeout, <c>429</c>, <c>5xx</c>); doubled after each. Default 5 s.</summary>
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The longest wait between tries. Default 5 minutes.</summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>How long to stop sending after <c>404 activity_not_provisioned</c> (the game isn't caught up here). Default 10 minutes.</summary>
        public TimeSpan NotProvisionedPause { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>The clock (Unix milliseconds). Defaults to the system clock.</summary>
        public Func<long> NowMs { get; set; }

        /// <summary>Awaited after each request, to continue on the outbox's thread (the Unity layer: the main thread). Null: none.</summary>
        public Func<Task> Resume { get; set; }
    }

    /// <summary>What one <see cref="ActivityOutbox.FlushAsync"/> did.</summary>
    public sealed class ActivityFlushResult
    {
        internal ActivityFlushResult(int sent, int dropped, int remaining, PlaifulError stoppedBy, IReadOnlyDictionary<string, ActivityAccepted> accepted, IReadOnlyDictionary<string, PlaifulError> droppedItems, IReadOnlyList<string> unknownTypes)
        {
            Sent = sent;
            Dropped = dropped;
            Remaining = remaining;
            StoppedBy = stoppedBy;
            Accepted = accepted;
            DroppedItems = droppedItems;
            UnknownTypes = unknownTypes;
        }

        /// <summary>Reports the server stored.</summary>
        public int Sent { get; }

        /// <summary>Reports the server refused for good (see <see cref="ActivityOutbox.Dropped"/>).</summary>
        public int Dropped { get; }

        /// <summary>Reports still waiting (for this player or another).</summary>
        public int Remaining { get; }

        /// <summary>Why the flush stopped early (offline, signed out, <c>activity_not_provisioned</c>), or null.</summary>
        public PlaifulError StoppedBy { get; }

        /// <summary>The server's row for each item sent, by item id.</summary>
        public IReadOnlyDictionary<string, ActivityAccepted> Accepted { get; }

        /// <summary>Why each dropped item was refused, by item id.</summary>
        public IReadOnlyDictionary<string, PlaifulError> DroppedItems { get; }

        /// <summary>Types the game's activity map doesn't name, across the batches sent.</summary>
        public IReadOnlyList<string> UnknownTypes { get; }
    }

    /// <summary>
    /// Activity reports kept on the device until the server takes them, so a game played offline still reports. Sent
    /// oldest first, up to 25 a request and under 64 KiB, each with the time it was queued (or given). A failure that
    /// may pass (offline, a timeout, <c>429</c>, <c>5xx</c>) keeps everything and backs off (<see cref="RetryAtMs"/>);
    /// <c>404 activity_not_provisioned</c> keeps everything and pauses longer; a report the server refuses
    /// (<c>400</c>) is dropped with a warning and the rest are sent. Bounded: past <see cref="ActivityOutboxOptions.MaxItems"/>
    /// the oldest report is dropped. Kept per player (uid) and only sent for that player.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class ActivityOutbox
    {
        private readonly ActivityRestClient _api;
        private readonly IActivityOutboxStore _store;
        private readonly Func<string> _uid;
        private readonly ActivityOutboxOptions _options;
        private readonly List<ActivityOutboxItem> _items;
        private Task<ActivityFlushResult> _flushing;
        private int _failures;

        /// <summary>Creates the outbox and loads what was kept.</summary>
        public ActivityOutbox(ActivityRestClient api, IActivityOutboxStore store, Func<string> uid, ActivityOutboxOptions options = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _store = store ?? new MemoryActivityOutboxStore();
            _uid = uid ?? (() => null);
            _options = options ?? new ActivityOutboxOptions();
            _items = _store.Load();
            Trim();
        }

        /// <summary>Kept reports were stored (the items sent together, and the server's answer).</summary>
        public event Action<IReadOnlyList<ActivityOutboxItem>, ActivityBatchResult> Sent;

        /// <summary>A report was dropped: the server refused it for good, or the outbox was full (<see cref="ActivityErrors.OutboxFull"/>).</summary>
        public event Action<ActivityOutboxItem, PlaifulError> Dropped;

        /// <summary>Every report kept, oldest first.</summary>
        public IReadOnlyList<ActivityOutboxItem> Items => _items.ToList();

        /// <summary>How many reports are kept (for every player).</summary>
        public int Count => _items.Count;

        /// <summary>The last failure that kept everything (offline, <c>activity_not_provisioned</c>...), or null after a send went through.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>When the outbox should try again after <see cref="LastError"/> (Unix milliseconds); 0 when it may send now.</summary>
        public long RetryAtMs { get; private set; }

        /// <summary>True while the outbox is waiting out a failure (<see cref="RetryAtMs"/> is ahead).</summary>
        public bool IsBackingOff => RetryAtMs > Now();

        /// <summary>How many reports are kept for <paramref name="uid"/>.</summary>
        public int CountFor(string uid)
        {
            return _items.Count(i => i.Uid == uid);
        }

        /// <summary>
        /// Checks every report and keeps them for the signed-in player, stamped with the time now when they have none.
        /// Returns the items' ids; or, when any report would be refused, every problem (<see cref="ActivityErrors.Problems"/>)
        /// and nothing kept.
        /// </summary>
        public PlaifulResult<IReadOnlyList<string>> Queue(IEnumerable<ActivityReport> reports)
        {
            var built = ActivityRequests.BuildAll(reports, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
            if (!built.Ok) return built.AsFailure<IReadOnlyList<string>>();
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<IReadOnlyList<string>>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: an activity report is the signed-in player's."));
            var ids = new List<string>();
            var now = Now();
            foreach (var entry in built.Value)
            {
                var item = new ActivityOutboxItem { Id = WalletKeys.New("ac_"), Uid = uid, Entry = entry, CreatedMs = now };
                _items.Add(item);
                ids.Add(item.Id);
            }

            Trim();
            _store.Save(_items);
            return PlaifulResult<IReadOnlyList<string>>.Success(ids, 0);
        }

        /// <summary>True when the item is still kept.</summary>
        public bool Contains(string id)
        {
            return _items.Any(i => i.Id == id);
        }

        /// <summary>Removes every report (for every player).</summary>
        public void Clear()
        {
            _items.Clear();
            _store.Save(_items);
        }

        /// <summary>
        /// Sends the signed-in player's reports now, oldest first, whatever <see cref="RetryAtMs"/> says. One flush at a
        /// time: a call while one runs returns that one.
        /// </summary>
        public Task<ActivityFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (_flushing != null && !_flushing.IsCompleted) return _flushing;
            _flushing = Flush(cancellationToken);
            return _flushing;
        }

        private async Task<ActivityFlushResult> Flush(CancellationToken cancellationToken)
        {
            var accepted = new Dictionary<string, ActivityAccepted>();
            var droppedItems = new Dictionary<string, PlaifulError>();
            var unknown = new List<string>();
            var sent = 0;
            PlaifulError stopped = null;
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return new ActivityFlushResult(0, 0, _items.Count, new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."), accepted, droppedItems, unknown);
            var cap = ActivityRequests.MaxBatch;
            var singles = 0;
            while (stopped == null)
            {
                var mine = _items.Where(i => i.Uid == uid).ToList();
                if (mine.Count == 0) break;
                var batch = new List<ActivityOutboxItem>();
                var bytes = 0;
                var limit = singles > 0 ? 1 : cap;
                foreach (var i in mine)
                {
                    var size = ActivityRequests.SizeOf(i.Entry);
                    if (batch.Count > 0 && (batch.Count >= limit || bytes + size > ActivityRequests.BatchBodyBudget)) break;
                    batch.Add(i);
                    bytes += size;
                }

                if (singles > 0) singles--;
                var r = await _api.SendAsync(batch.Select(i => i.Entry).ToList(), cancellationToken);
                if (_options.Resume != null) await _options.Resume();
                if (r.Ok)
                {
                    Remove(batch);
                    sent += batch.Count;
                    for (var k = 0; k < batch.Count && k < r.Value.Activities.Count; k++) accepted[batch[k].Id] = r.Value.Activities[k];
                    foreach (var t in r.Value.UnknownTypes)
                    {
                        if (!unknown.Contains(t)) unknown.Add(t);
                    }

                    _failures = 0;
                    LastError = null;
                    RetryAtMs = 0;
                    Raise(Sent, (IReadOnlyList<ActivityOutboxItem>)batch, r.Value);
                    continue;
                }

                var error = r.Error;
                foreach (var i in batch)
                {
                    i.Attempts++;
                    i.LastError = error.ToString();
                }

                if (error.Code != PlaifulErrorCode.BadRequest)
                {
                    // Not about the reports (offline, busy, signed out, not caught up): keep everything and wait.
                    stopped = error;
                    LastError = error;
                    if (ActivityErrors.IsNotProvisioned(error))
                    {
                        RetryAtMs = Now() + (long)_options.NotProvisionedPause.TotalMilliseconds;
                        PlaifulLog.Warning("Activity reports are kept: this game has no activity table here yet (" + error.Message + "). Catch the game up (provisioning v24).");
                    }
                    else if (error.Code != PlaifulErrorCode.Cancelled)
                    {
                        _failures++;
                        var ms = _options.RetryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(_failures - 1, 16));
                        RetryAtMs = Now() + (long)Math.Min(ms, _options.MaxRetryDelay.TotalMilliseconds);
                    }

                    _store.Save(_items);
                    break;
                }

                if (error.ServerCode == ActivityErrors.PayloadTooLarge && batch.Count > 1)
                {
                    cap = Math.Max(1, batch.Count / 2);
                    _store.Save(_items);
                    continue;
                }

                // Refused: drop the reports the server names, or find them one by one.
                var named = ActivityErrors.Problems(error).Where(p => p.Index.HasValue && p.Index.Value >= 0 && p.Index.Value < batch.Count).Select(p => p.Index.Value).Distinct().ToList();
                List<ActivityOutboxItem> drop;
                if (batch.Count == 1) drop = batch;
                else if (named.Count > 0) drop = named.Select(n => batch[n]).ToList();
                else
                {
                    singles = batch.Count;
                    _store.Save(_items);
                    continue;
                }

                Remove(drop);
                foreach (var d in drop)
                {
                    droppedItems[d.Id] = error;
                    PlaifulLog.Warning("The server refused a kept activity report (" + d.ActivityType + ": " + error + "); it's dropped.");
                    Raise(Dropped, d, error);
                }
            }

            return new ActivityFlushResult(sent, droppedItems.Count, _items.Count, stopped, accepted, droppedItems, unknown);
        }

        private void Trim()
        {
            var max = Math.Max(1, _options.MaxItems);
            if (_items.Count <= max) return;
            var over = _items.Count - max;
            var gone = _items.GetRange(0, over);
            _items.RemoveRange(0, over);
            PlaifulLog.Warning("The activity outbox holds " + max + " reports: the oldest " + over + " " + (over == 1 ? "was" : "were") + " dropped.");
            var error = new PlaifulError(PlaifulErrorCode.Throttled, 0, ActivityErrors.OutboxFull, "The activity outbox was full (" + max + " reports): the oldest was dropped.");
            foreach (var g in gone) Raise(Dropped, g, error);
        }

        private void Remove(List<ActivityOutboxItem> batch)
        {
            foreach (var i in batch) _items.Remove(i);
            _store.Save(_items);
        }

        private long Now()
        {
            return _options.NowMs != null ? _options.NowMs() : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
                    PlaifulLog.Error("An activity outbox handler threw: " + e);
                }
            }
        }
    }
}
