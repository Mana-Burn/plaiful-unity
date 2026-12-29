using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>One progression track as the server keeps it: XP, the level the current curve gives it, and unspent points.</summary>
    public sealed class ProgressionTrack
    {
        /// <summary>Creates one.</summary>
        public ProgressionTrack(string id, long xp, int level, int? cap, long? nextLevelXp, IReadOnlyDictionary<string, long> points, JObject raw = null)
        {
            Id = id;
            Xp = xp;
            Level = level;
            Cap = cap;
            NextLevelXp = nextLevelXp;
            Points = points ?? new Dictionary<string, long>();
            Raw = raw ?? new JObject();
        }

        /// <summary>The track's id (<c>player</c>, <c>spellcraft</c>; a per-key track is <c>{track}#{key}</c>).</summary>
        public string Id { get; }

        /// <summary>The XP earned.</summary>
        public long Xp { get; }

        /// <summary>The level the current curve gives that XP.</summary>
        public int Level { get; }

        /// <summary>The highest level, or null.</summary>
        public int? Cap { get; }

        /// <summary>The XP the next level needs (total), or null at the cap.</summary>
        public long? NextLevelXp { get; }

        /// <summary>Unspent points from level-up grants (<c>attribute_points</c>…); a bare number is under <c>points</c>.</summary>
        public IReadOnlyDictionary<string, long> Points { get; }

        /// <summary>True at the cap.</summary>
        public bool IsCapped => Cap.HasValue && Level >= Cap.Value;

        /// <summary>The server's JSON for the track.</summary>
        public JObject Raw { get; }

        /// <summary>Unspent points of <paramref name="kind"/> (0 when none).</summary>
        public long PointsOf(string kind)
        {
            return kind != null && Points.TryGetValue(kind, out var v) ? v : 0;
        }

        internal static ProgressionTrack Read(string id, JToken t)
        {
            if (!(t is JObject o)) return null;
            IReadOnlyDictionary<string, long> points;
            var p = o["points"];
            if (p is JObject) points = JsonRead.LongMap(p);
            else
            {
                var n = JsonRead.Long(p);
                points = n.HasValue ? new Dictionary<string, long> { ["points"] = n.Value } : new Dictionary<string, long>();
            }

            var cap = JsonRead.Long(o, "cap");
            return new ProgressionTrack(id, JsonRead.Long(o, "xp") ?? 0, JsonRead.Int(o, "level", 1), cap.HasValue ? (int?)(int)cap.Value : null, JsonRead.Long(o, "next_level_xp"), points, (JObject)o.DeepClone());
        }
    }

    /// <summary>
    /// A track's curve, for display (the server computes levels; it's MIDAS's <c>progression-curves</c> row): a table of
    /// the total XP each level needs (<c>table[0]</c> is level 1), or a formula, and the cap.
    /// </summary>
    public sealed class ProgressionCurve
    {
        private const int MaxLevels = 10000;

        /// <summary>Creates one.</summary>
        public ProgressionCurve(string trackId, IReadOnlyList<long> table, int? cap, double? formulaBase, double? formulaExponent, string round, JArray grants = null)
        {
            TrackId = trackId;
            Table = table ?? Array.Empty<long>();
            Cap = cap;
            FormulaBase = formulaBase;
            FormulaExponent = formulaExponent;
            Round = string.IsNullOrEmpty(round) ? "round" : round;
            Grants = grants ?? new JArray();
        }

        /// <summary>The track.</summary>
        public string TrackId { get; }

        /// <summary>The total XP each level needs (index 0 is level 1), or empty for a formula.</summary>
        public IReadOnlyList<long> Table { get; }

        /// <summary>The highest level, or null.</summary>
        public int? Cap { get; }

        /// <summary>A formula's base, or null.</summary>
        public double? FormulaBase { get; }

        /// <summary>A formula's exponent, or null.</summary>
        public double? FormulaExponent { get; }

        /// <summary>How a formula rounds: <c>round</c> (default), <c>floor</c> or <c>ceil</c>.</summary>
        public string Round { get; }

        /// <summary>The level-up grants as declared (<c>[{every, add:{attribute_points:2}}]</c>).</summary>
        public JArray Grants { get; }

        /// <summary>
        /// The total XP level <paramref name="level"/> needs: 0 for level 1; the table's row; or the formula
        /// <c>base × (level − 1) ^ exponent</c>. Null past the cap or the table, or with no curve.
        /// </summary>
        public long? XpForLevel(int level)
        {
            if (level <= 1) return 0;
            if (Cap.HasValue && level > Cap.Value) return null;
            if (Table.Count > 0) return level - 1 < Table.Count ? Table[level - 1] : (long?)null;
            if (!FormulaBase.HasValue) return null;
            var raw = FormulaBase.Value * Math.Pow(level - 1, FormulaExponent ?? 1);
            if (double.IsNaN(raw) || double.IsInfinity(raw) || raw > long.MaxValue) return null;
            switch (Round)
            {
                case "floor": return (long)Math.Floor(raw);
                case "ceil": return (long)Math.Ceiling(raw);
                default: return (long)Math.Round(raw, MidpointRounding.AwayFromZero);
            }
        }

        /// <summary>The level <paramref name="xp"/> gives on this curve (at least 1, at most the cap).</summary>
        public int LevelForXp(long xp)
        {
            var level = 1;
            var top = Cap ?? (Table.Count > 0 ? Table.Count : MaxLevels);
            while (level < top && level < MaxLevels)
            {
                var need = XpForLevel(level + 1);
                if (!need.HasValue || need.Value > xp) break;
                level++;
            }

            return level;
        }

        internal static ProgressionCurve Read(string id, JToken t)
        {
            if (!(t is JObject o)) return null;
            var table = new List<long>();
            if (o["table"] is JArray a)
            {
                foreach (var row in a)
                {
                    var v = JsonRead.Long(row);
                    if (v.HasValue) table.Add(v.Value);
                }
            }

            var f = o["formula"] as JObject;
            var cap = JsonRead.Long(o, "cap");
            return new ProgressionCurve(id, table, cap.HasValue ? (int?)(int)cap.Value : null, JsonRead.Num(f, "base"), JsonRead.Num(f, "exponent"), JsonRead.Str(f, "round"), o["grants"] as JArray);
        }
    }

    /// <summary>A track went up a level.</summary>
    public sealed class ProgressionLevelUp
    {
        internal ProgressionLevelUp(ProgressionTrack track, int from)
        {
            Track = track;
            From = from;
        }

        /// <summary>The track's id.</summary>
        public string TrackId => Track.Id;

        /// <summary>The level before.</summary>
        public int From { get; }

        /// <summary>The level now.</summary>
        public int To => Track.Level;

        /// <summary>The track now.</summary>
        public ProgressionTrack Track { get; }
    }

    /// <summary>The player's progression: every track and its curve.</summary>
    public sealed class ProgressionSnapshot
    {
        internal ProgressionSnapshot(IReadOnlyDictionary<string, ProgressionTrack> tracks, IReadOnlyDictionary<string, ProgressionCurve> curves, PlayerStateSource source, PlaifulError error)
        {
            Tracks = tracks;
            Curves = curves;
            Source = source;
            Error = error;
        }

        /// <summary>The tracks, by id.</summary>
        public IReadOnlyDictionary<string, ProgressionTrack> Tracks { get; }

        /// <summary>The curves, by track id.</summary>
        public IReadOnlyDictionary<string, ProgressionCurve> Curves { get; }

        /// <summary>Downloaded now, or the copy the device has (from the player state's bundle).</summary>
        public PlayerStateSource Source { get; }

        /// <summary>Why the server couldn't be read, when the device's copy was served; else null.</summary>
        public PlaifulError Error { get; }

        /// <summary>A track, or null.</summary>
        public ProgressionTrack Track(string id)
        {
            return id != null && Tracks.TryGetValue(id, out var t) ? t : null;
        }
    }

    /// <summary>What a reward paid or will pay (an attempt's frozen roll, a commit's event, an action's pick): currencies, XP, items.</summary>
    public sealed class RewardSummary
    {
        internal RewardSummary(JToken raw)
        {
            var o = raw as JObject;
            Raw = raw?.DeepClone() ?? new JObject();
            Currencies = JsonRead.LongMap(o?["currencies"] ?? o?["granted"]);
            var xp = o?["xp"];
            if (xp is JObject) Xp = JsonRead.LongMap(xp);
            else
            {
                var n = JsonRead.Long(xp);
                Xp = n.HasValue ? new Dictionary<string, long> { ["xp"] = n.Value } : new Dictionary<string, long>();
            }

            Items = (o?["items"] as JArray)?.Select(i => i.DeepClone()).ToList() ?? new List<JToken>();
        }

        /// <summary>Currencies, by kind.</summary>
        public IReadOnlyDictionary<string, long> Currencies { get; }

        /// <summary>XP, by track (a bare number is under <c>xp</c>).</summary>
        public IReadOnlyDictionary<string, long> Xp { get; }

        /// <summary>Items, as the server sent them (<c>{id, amount}</c>…).</summary>
        public IReadOnlyList<JToken> Items { get; }

        /// <summary>The server's JSON.</summary>
        public JToken Raw { get; }

        /// <summary>True when it pays nothing.</summary>
        public bool IsEmpty => Currencies.Count == 0 && Xp.Count == 0 && Items.Count == 0;

        internal static RewardSummary ReadOrNull(JToken t)
        {
            return t == null || t.Type == JTokenType.Null ? null : new RewardSummary(t);
        }
    }

    /// <summary>
    /// The player's progression on the device (from the bundle, <c>GET /game/progression</c>, and each action, attempt
    /// and commit), with <see cref="LeveledUp"/> when a track's level goes up. Thread-safe; events are raised on the
    /// thread that applied the change.
    /// </summary>
    public sealed class ProgressionStore
    {
        private readonly object _gate = new object();
        private Dictionary<string, ProgressionTrack> _tracks = new Dictionary<string, ProgressionTrack>(StringComparer.Ordinal);
        private Dictionary<string, ProgressionCurve> _curves = new Dictionary<string, ProgressionCurve>(StringComparer.Ordinal);

        /// <summary>A track went up a level (raised once per track per change; never for the first read).</summary>
        public event Action<ProgressionLevelUp> LeveledUp;

        /// <summary>The tracks or curves changed.</summary>
        public event Action<ProgressionSnapshot> Changed;

        /// <summary>True once any progression was read.</summary>
        public bool IsLoaded { get; private set; }

        /// <summary>The tracks, by id.</summary>
        public IReadOnlyDictionary<string, ProgressionTrack> Tracks
        {
            get
            {
                lock (_gate) return new Dictionary<string, ProgressionTrack>(_tracks, StringComparer.Ordinal);
            }
        }

        /// <summary>The curves, by track id.</summary>
        public IReadOnlyDictionary<string, ProgressionCurve> Curves
        {
            get
            {
                lock (_gate) return new Dictionary<string, ProgressionCurve>(_curves, StringComparer.Ordinal);
            }
        }

        /// <summary>A track (<c>player</c>), or null.</summary>
        public ProgressionTrack Track(string id)
        {
            if (id == null) return null;
            lock (_gate) return _tracks.TryGetValue(id, out var t) ? t : null;
        }

        /// <summary>
        /// One key of a per-key track (<c>skill</c>, <c>fire</c>), or null. The server answers a per-key track as
        /// <c>{per_key: true, keys: {fire: {xp, level, …}}}</c>; the key's entry is read from there (and, for older
        /// answers, from a flat <c>rune#fire</c> track).
        /// </summary>
        public ProgressionTrack Track(string id, string key)
        {
            if (string.IsNullOrEmpty(key)) return Track(id);
            var whole = Track(id);
            if (whole != null && whole.Raw != null && whole.Raw["keys"] is JObject keys)
            {
                var one = ProgressionTrack.Read(id + "#" + key, keys[key]);
                if (one != null) return one;
            }
            return Track(id + "#" + key) ?? Track(id + "." + key);
        }

        /// <summary>A track's curve, or null.</summary>
        public ProgressionCurve Curve(string id)
        {
            if (id == null) return null;
            lock (_gate)
            {
                if (_curves.TryGetValue(id, out var c)) return c;
                var hash = id.IndexOf('#');
                return hash > 0 && _curves.TryGetValue(id.Substring(0, hash), out var b) ? b : null;
            }
        }

        /// <summary>The current tracks and curves.</summary>
        public ProgressionSnapshot Snapshot(PlayerStateSource source = PlayerStateSource.Cache, PlaifulError error = null)
        {
            return new ProgressionSnapshot(Tracks, Curves, source, error);
        }

        /// <summary>
        /// Applies the server's progression (<c>{tracks, curves}</c>, or a map of tracks): tracks given replace the
        /// device's; the others stay. Returns true when anything changed.
        /// </summary>
        public bool Apply(JToken progression, bool raiseLevelUps = true)
        {
            if (!(progression is JObject o)) return false;
            var tracksJson = o["tracks"] as JObject;
            var curvesJson = o["curves"] as JObject;
            if (tracksJson == null && curvesJson == null) tracksJson = o; // a bare map of tracks
            var ups = new List<ProgressionLevelUp>();
            var changed = false;
            lock (_gate)
            {
                var wasLoaded = IsLoaded;
                if (tracksJson != null)
                {
                    var next = new Dictionary<string, ProgressionTrack>(_tracks, StringComparer.Ordinal);
                    foreach (var p in tracksJson.Properties())
                    {
                        var t = ProgressionTrack.Read(p.Name, p.Value);
                        if (t == null) continue;
                        if (next.TryGetValue(p.Name, out var before))
                        {
                            if (raiseLevelUps && wasLoaded && t.Level > before.Level) ups.Add(new ProgressionLevelUp(t, before.Level));
                        }

                        next[p.Name] = t;
                        changed = true;
                    }

                    _tracks = next;
                }

                if (curvesJson != null)
                {
                    var next = new Dictionary<string, ProgressionCurve>(_curves, StringComparer.Ordinal);
                    foreach (var p in curvesJson.Properties())
                    {
                        var c = ProgressionCurve.Read(p.Name, p.Value);
                        if (c == null) continue;
                        next[p.Name] = c;
                        changed = true;
                    }

                    _curves = next;
                }

                if (changed) IsLoaded = true;
            }

            if (!changed) return false;
            var snapshot = Snapshot();
            Raise(Changed, snapshot);
            foreach (var up in ups) Raise(LeveledUp, up);
            return true;
        }

        /// <summary>Forgets everything (another player signed in).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _tracks = new Dictionary<string, ProgressionTrack>(StringComparer.Ordinal);
                _curves = new Dictionary<string, ProgressionCurve>(StringComparer.Ordinal);
                IsLoaded = false;
            }
        }

        internal JObject ToJson()
        {
            lock (_gate)
            {
                var tracks = new JObject();
                foreach (var t in _tracks) tracks[t.Key] = t.Value.Raw.DeepClone();
                var curves = new JObject();
                foreach (var c in _curves)
                {
                    var o = new JObject();
                    if (c.Value.Table.Count > 0) o["table"] = new JArray(c.Value.Table.Select(x => (object)x).ToArray());
                    if (c.Value.Cap.HasValue) o["cap"] = c.Value.Cap.Value;
                    if (c.Value.FormulaBase.HasValue) o["formula"] = new JObject { ["base"] = c.Value.FormulaBase.Value, ["exponent"] = c.Value.FormulaExponent ?? 1, ["round"] = c.Value.Round };
                    if (c.Value.Grants.Count > 0) o["grants"] = c.Value.Grants.DeepClone();
                    curves[c.Key] = o;
                }

                return new JObject { ["tracks"] = tracks, ["curves"] = curves };
            }
        }

        private static void Raise<T>(Action<T> handler, T arg)
        {
            if (handler == null) return;
            foreach (Action<T> h in handler.GetInvocationList())
            {
                try
                {
                    h(arg);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A progression handler threw: " + e);
                }
            }
        }
    }
}
