using DockHouse.Core.Models;
using DockHouse.Core.Playlists;

namespace DockHouse.Core.Library;

public enum LibraryChangeKind
{
    TracksAdded,
    TracksUpdated,
    TracksRemoved,
    StatsUpdated,
    PlaylistsChanged,
    WatchFoldersChanged,
    Reloaded,
}

public sealed class LibraryChangedEventArgs : EventArgs
{
    public LibraryChangedEventArgs(LibraryChangeKind kind, IReadOnlyCollection<long>? ids = null)
    {
        Kind = kind;
        TrackIds = ids ?? Array.Empty<long>();
    }

    public LibraryChangeKind Kind { get; }
    public IReadOnlyCollection<long> TrackIds { get; }
}

/// <summary>
/// The in-memory music library. All reads and writes go through here; it is thread-safe and saves
/// itself (debounced) through <see cref="LibraryStore"/>. Readers take an immutable snapshot, which is
/// cached until the next change, so the UI can filter and sort 50,000+ tracks without locking.
/// </summary>
public sealed class MusicLibrary : IDisposable
{
    private readonly object _lock = new();
    private readonly LibraryStore? _store;
    private readonly Timer _saveTimer;
    private readonly TimeSpan _saveDelay;
    private readonly TimeSpan _statsSaveDelay;
    private DateTime _saveDueUtc = DateTime.MaxValue;

    private LibraryData _data;
    private readonly Dictionary<long, Track> _byId = new();
    private readonly Dictionary<string, Track> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private AlbumGrouping _albums = new();
    private Track[]? _snapshot;
    private bool _dirty;
    private bool _disposed;

    public MusicLibrary(LibraryStore? store, TimeSpan? saveDelay = null)
    {
        _store = store;
        _saveDelay = saveDelay ?? TimeSpan.FromSeconds(2);
        // Play counts change every few minutes; batching them keeps disk writes low for big libraries.
        _statsSaveDelay = saveDelay is null ? TimeSpan.FromSeconds(30) : saveDelay.Value;
        _saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
        _data = store?.Load() ?? new LibraryData();
        _needsFullReread = _data.Version < LibraryData.CurrentVersion;
        RebuildIndexes();
        EnsureDefaultSmartPlaylists();
    }

    private bool _needsFullReread;

    /// <summary>True when the library was saved by an older version: the next scan rereads every file once,
    /// even if its size and modified time are unchanged, to pick up newly read tags. Ratings, play counts,
    /// dates added and playlists are kept, as for any rescan.</summary>
    public bool NeedsFullReread
    {
        get { lock (_lock) return _needsFullReread; }
    }

    /// <summary>Called after a scan of all watch folders has reread everything; the library then saves as the current version.</summary>
    public void MarkFullRereadDone()
    {
        lock (_lock)
        {
            if (!_needsFullReread) return;
            _needsFullReread = false;
            _data.Version = LibraryData.CurrentVersion;
            MarkChanged();
        }
    }

    public event EventHandler<LibraryChangedEventArgs>? Changed;

    /// <summary>Raised if a background save fails (for example, the disk is full).</summary>
    public event EventHandler<Exception>? SaveFailed;

    public string? RecoveredFrom => _store?.RecoveredFrom;

    public int Count
    {
        get { lock (_lock) return _byId.Count; }
    }

    /// <summary>Monotonic number that increases with every change. Handy for cheap cache checks.</summary>
    public long Revision { get; private set; }

    public IReadOnlyList<Track> Snapshot()
    {
        lock (_lock)
        {
            return _snapshot ??= _byId.Values.ToArray();
        }
    }

    public Track? Get(long id)
    {
        lock (_lock) return _byId.TryGetValue(id, out var t) ? t : null;
    }

    public Track? GetByPath(string path)
    {
        lock (_lock) return _byPath.TryGetValue(NormalizePath(path), out var t) ? t : null;
    }

    public IReadOnlyList<string> WatchFolders
    {
        get { lock (_lock) return _data.WatchFolders.ToArray(); }
    }

    public IReadOnlyList<Playlist> Playlists
    {
        get { lock (_lock) return _data.Playlists.ToArray(); }
    }

    // ---------- Tracks ----------

    /// <summary>Adds new tracks or refreshes existing ones (matched by path) from scan results.</summary>
    public (int added, int updated) AddOrUpdateFromScan(IEnumerable<Track> scanned)
    {
        var addedIds = new List<long>();
        var updatedIds = new List<long>();
        lock (_lock)
        {
            foreach (var s in scanned)
            {
                var key = NormalizePath(s.Path);
                if (_byPath.TryGetValue(key, out var existing))
                {
                    if (s.ReadFailed) continue;   // locked or damaged right now: keep what the library already knows
                    existing.CopyFileDataFrom(s);
                    updatedIds.Add(existing.Id);
                }
                else
                {
                    s.Path = key;
                    s.Id = _data.NextId++;
                    if (s.DateAddedUtc == default) s.DateAddedUtc = DateTime.UtcNow;
                    _data.Tracks.Add(s);
                    _byId[s.Id] = s;
                    _byPath[key] = s;
                    addedIds.Add(s.Id);
                }
            }
            if (addedIds.Count + updatedIds.Count > 0)
            {
                _albums.Changed(addedIds.Concat(updatedIds).Select(id => _byId[id]));
                MarkChanged();
            }
        }
        if (addedIds.Count > 0) Raise(LibraryChangeKind.TracksAdded, addedIds);
        if (updatedIds.Count > 0) Raise(LibraryChangeKind.TracksUpdated, updatedIds);
        return (addedIds.Count, updatedIds.Count);
    }

    public int Remove(IEnumerable<long> ids)
    {
        var removed = new HashSet<long>();
        var gone = new List<Track>();
        lock (_lock)
        {
            foreach (var id in ids)
            {
                if (!_byId.Remove(id, out var t)) continue;
                _byPath.Remove(t.Path);
                removed.Add(id);
                gone.Add(t);
            }
            if (removed.Count == 0) return 0;
            _albums.Removed(gone);
            _data.Tracks.RemoveAll(t => removed.Contains(t.Id));
            foreach (var p in _data.Playlists) p.TrackIds.RemoveAll(removed.Contains);
            MarkChanged();
        }
        Raise(LibraryChangeKind.TracksRemoved, removed);
        return removed.Count;
    }

    /// <summary>Applies an in-place edit to tracks under the lock and notifies listeners.</summary>
    public void Update(IEnumerable<long> ids, Action<Track> edit, LibraryChangeKind kind = LibraryChangeKind.TracksUpdated)
    {
        var touched = new List<long>();
        lock (_lock)
        {
            foreach (var id in ids)
            {
                if (!_byId.TryGetValue(id, out var t)) continue;
                edit(t);
                t.InvalidateCaches();
                touched.Add(id);
            }
            if (touched.Count == 0) return;
            if (kind != LibraryChangeKind.StatsUpdated) _albums.Changed(touched.Select(id => _byId[id]));
            MarkChanged(statsOnly: kind == LibraryChangeKind.StatsUpdated);
        }
        Raise(kind, touched);
    }

    public void RecordPlay(long id, DateTime? whenUtc = null) =>
        Update(new[] { id }, t => { t.PlayCount++; t.LastPlayedUtc = whenUtc ?? DateTime.UtcNow; }, LibraryChangeKind.StatsUpdated);

    public void RecordSkip(long id, DateTime? whenUtc = null) =>
        Update(new[] { id }, t => { t.SkipCount++; t.LastSkippedUtc = whenUtc ?? DateTime.UtcNow; }, LibraryChangeKind.StatsUpdated);

    public void SetRating(IEnumerable<long> ids, int stars)
    {
        var rating = Math.Clamp(stars, 0, 5) * 20;
        Update(ids, t => t.Rating = rating, LibraryChangeKind.StatsUpdated);
    }

    // ---------- Watch folders ----------

    public bool AddWatchFolder(string folder)
    {
        var full = NormalizeFolder(folder);
        lock (_lock)
        {
            if (_data.WatchFolders.Any(f => SameFolder(f, full))) return false;
            _data.WatchFolders.Add(full);
            MarkChanged();
        }
        Raise(LibraryChangeKind.WatchFoldersChanged);
        return true;
    }

    public bool RemoveWatchFolder(string folder)
    {
        bool removed;
        lock (_lock)
        {
            removed = _data.WatchFolders.RemoveAll(f => SameFolder(f, folder)) > 0;
            if (removed) MarkChanged();
        }
        if (removed) Raise(LibraryChangeKind.WatchFoldersChanged);
        return removed;
    }

    // ---------- Playlists ----------

    /// <param name="words">The description it was made from: its songs are picked now and stay (<see cref="NewMix"/>).</param>
    public Playlist CreatePlaylist(string name, SmartRules? rules = null, string? words = null)
    {
        Playlist p;
        lock (_lock)
        {
            p = new Playlist { Id = _data.NextId++, Name = UniquePlaylistName(name), IsSmart = rules is not null, Rules = rules, Words = rules is null ? null : words };
            if (p.StaysPut) p.TrackIds = Pick(p, null);
            _data.Playlists.Add(p);
            MarkChanged();
        }
        Raise(LibraryChangeKind.PlaylistsChanged);
        return p;
    }

    public void RenamePlaylist(long playlistId, string name) => EditPlaylist(playlistId, p => p.Name = name.Trim().Length > 0 ? name.Trim() : p.Name);

    public void DeletePlaylist(long playlistId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _data.Playlists.RemoveAll(p => p.Id == playlistId) > 0;
            if (removed) MarkChanged();
        }
        if (removed) Raise(LibraryChangeKind.PlaylistsChanged);
    }

    public void AddToPlaylist(long playlistId, IEnumerable<long> trackIds) =>
        EditPlaylist(playlistId, p => { if (!p.IsSmart) p.TrackIds.AddRange(trackIds); });

    public void RemoveFromPlaylist(long playlistId, IEnumerable<long> trackIds)
    {
        var set = trackIds.ToHashSet();
        EditPlaylist(playlistId, p => { if (!p.IsSmart) p.TrackIds.RemoveAll(set.Contains); });
    }

    /// <summary>
    /// Puts a regular playlist's songs in a new order (drag to reorder). Only applied when <paramref name="newOrder"/>
    /// holds exactly the same songs as the playlist now (the same ids, as many times each), so a stale drop can't add
    /// or lose songs. Returns whether the order was changed.
    /// </summary>
    public bool SetPlaylistOrder(long playlistId, IReadOnlyList<long> newOrder)
    {
        bool changed;
        lock (_lock)
        {
            var p = _data.Playlists.FirstOrDefault(x => x.Id == playlistId);
            if (p is null || p.IsSmart || !SameSongs(p.TrackIds, newOrder) || p.TrackIds.SequenceEqual(newOrder)) return false;
            p.TrackIds = newOrder.ToList();
            MarkChanged();
            changed = true;
        }
        if (changed) Raise(LibraryChangeKind.PlaylistsChanged);
        return changed;
    }

    private static bool SameSongs(IReadOnlyList<long> a, IReadOnlyList<long> b)
    {
        if (a.Count != b.Count) return false;
        var counts = new Dictionary<long, int>();
        foreach (var id in a) counts[id] = counts.GetValueOrDefault(id) + 1;
        foreach (var id in b)
        {
            if (!counts.TryGetValue(id, out var n) || n == 0) return false;
            counts[id] = n - 1;
        }
        return true;
    }

    /// <summary>New rules for a smart playlist. One made from words gets a new mix only if they changed; without words it updates by itself.</summary>
    public void SetSmartRules(long playlistId, SmartRules rules, string? words = null) => EditPlaylist(playlistId, p =>
    {
        var same = p.StaysPut && rules.SameAs(p.Rules);
        (p.IsSmart, p.Rules, p.Words) = (true, rules, words);
        if (words is null) p.TrackIds = [];
        else if (!same) p.TrackIds = Pick(p, null);
    });

    /// <summary>Other songs for a smart playlist, as far as there are any. False, and nothing changes, if no song fits its rules any more.
    /// Off the UI thread: it goes through the whole library.</summary>
    public bool NewMix(long playlistId)
    {
        lock (_lock)
        {
            var p = _data.Playlists.FirstOrDefault(x => x.Id == playlistId);
            if (p is not { IsSmart: true, Rules: not null }) return false;
            p.Mix++;
            if (p.StaysPut)
            {
                var songs = Pick(p, p.TrackIds.ToHashSet());
                if (songs.Count == 0) { p.Mix--; return false; }
                p.TrackIds = songs;
            }
            MarkChanged();
        }
        Raise(LibraryChangeKind.PlaylistsChanged);
        return true;
    }

    private List<long> Pick(Playlist p, IReadOnlySet<long>? last) =>
        SmartPlaylistEvaluator.Evaluate(_data.Tracks.Where(t => t.IsMusic), p.Rules!, DateTime.UtcNow, SmartPlaylistEvaluator.Seed(p), last).Select(t => t.Id).ToList();

    /// <summary>Resolves a playlist to tracks (a smart playlist's rules, unless its songs stay put). Everyone gets the same songs: the screen, the player and the iPod.</summary>
    public IReadOnlyList<Track> GetPlaylistTracks(long playlistId)
    {
        Playlist? p;
        lock (_lock) p = _data.Playlists.FirstOrDefault(x => x.Id == playlistId);
        if (p is null) return Array.Empty<Track>();
        if (p.IsSmart && !p.StaysPut && p.Rules is not null) return SmartPlaylistEvaluator.Evaluate(LibraryQuery.OfKind(Snapshot(), MediaKind.Music), p.Rules, DateTime.UtcNow, SmartPlaylistEvaluator.Seed(p));
        lock (_lock) return p.TrackIds.Select(id => _byId.TryGetValue(id, out var t) ? t : null).OfType<Track>().ToArray();
    }

    private void EditPlaylist(long playlistId, Action<Playlist> edit)
    {
        lock (_lock)
        {
            var p = _data.Playlists.FirstOrDefault(x => x.Id == playlistId);
            if (p is null) return;
            edit(p);
            MarkChanged();
        }
        Raise(LibraryChangeKind.PlaylistsChanged);
    }

    private string UniquePlaylistName(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Untitled Playlist" : name.Trim();
        var candidate = name;
        for (var n = 2; _data.Playlists.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{name} {n}";
        return candidate;
    }

    private void EnsureDefaultSmartPlaylists()
    {
        lock (_lock)
        {
            if (_data.Playlists.Count > 0 || _data.Tracks.Count > 0) return;
            foreach (var (name, rules) in SmartPlaylistPresets.All())
                _data.Playlists.Add(new Playlist { Id = _data.NextId++, Name = name, IsSmart = true, Rules = rules });
        }
    }

    // ---------- Saving ----------

    private readonly object _saveLock = new();

    /// <summary>Writes pending changes now. If a background save is already running, waits for it.</summary>
    public void SaveNow()
    {
        if (_store is null) return;
        lock (_saveLock) SaveCore();
    }

    private void SaveCore()
    {
        LibraryData copy;
        lock (_lock)
        {
            _saveDueUtc = DateTime.MaxValue;
            if (!_dirty) return;
            _dirty = false;
            // Shallow copy of lists so the save can run while the library keeps changing.
            copy = new LibraryData
            {
                Version = _data.Version,
                NextId = _data.NextId,
                Tracks = _data.Tracks.Select(t => t.Clone()).ToList(),
                Playlists = _data.Playlists.Select(p => new Playlist { Id = p.Id, Name = p.Name, IsSmart = p.IsSmart, Rules = p.Rules, Words = p.Words, Mix = p.Mix, TrackIds = p.TrackIds.ToList() }).ToList(),
                WatchFolders = _data.WatchFolders.ToList(),
            };
        }
        try
        {
            _store!.Save(copy);
        }
        catch (Exception ex)
        {
            lock (_lock) _dirty = true;
            SaveFailed?.Invoke(this, ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _saveTimer.Dispose();
        SaveNow();
    }

    private void MarkChanged(bool statsOnly = false)
    {
        _snapshot = null;
        _dirty = true;
        Revision++;
        if (_disposed) return;
        // Only ever move the pending save earlier, never later.
        var delay = statsOnly ? _statsSaveDelay : _saveDelay;
        var due = DateTime.UtcNow + delay;
        if (due < _saveDueUtc)
        {
            _saveDueUtc = due;
            _saveTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void Raise(LibraryChangeKind kind, IReadOnlyCollection<long>? ids = null) =>
        Changed?.Invoke(this, new LibraryChangedEventArgs(kind, ids));

    private void RebuildIndexes()
    {
        _byId.Clear();
        _byPath.Clear();
        foreach (var t in _data.Tracks)
        {
            t.Path = NormalizePath(t.Path);
            _byId[t.Id] = t;
            _byPath[t.Path] = t;
        }
        _albums = new AlbumGrouping();
        _albums.Changed(_data.Tracks);
        _snapshot = null;
    }

    /// <summary>
    /// A folder's full path without a trailing separator, except a drive root, which keeps it ("C:\"). A drive stored
    /// as "C:" means the root too (Path.GetFullPath alone would turn it into the current folder on that drive).
    /// </summary>
    public static string NormalizeFolder(string folder)
    {
        try
        {
            var withSeparator = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(withSeparator));
        }
        catch
        {
            return folder;
        }
    }

    /// <summary>Whether two folder paths name the same folder ("C:" and "C:\" are the same).</summary>
    public static bool SameFolder(string a, string b) =>
        string.Equals(NormalizeFolder(a), NormalizeFolder(b), StringComparison.OrdinalIgnoreCase);

    public static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}
