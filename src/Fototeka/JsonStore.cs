using System.Text.Json;

namespace Fototeka;

/// <summary>
/// One small JSON file with the user's own data (favourites, "Inne", screenshot choices, smart albums, folder list),
/// held in memory and saved atomically after every change.
/// A missing file simply means "nothing yet". A file that exists but can't be read (held by another program, damaged)
/// must never be replaced by an empty list: reading is retried, the file is copied aside as &lt;name&gt;.bad-&lt;time&gt;,
/// and nothing is saved over it until it has been read successfully (every change tries to read it again first).
/// Changes made meanwhile are remembered and go on top of what the file holds once it can be read.
/// The last good content is also kept as &lt;name&gt;.bak: a damaged file (e.g. after a power cut) is restored from it.
/// </summary>
public sealed class JsonStore<T> where T : class
{
    readonly string _file;
    readonly Func<T> _empty;
    readonly Func<string, T?> _parse;
    readonly Func<T, byte[]> _serialize;
    readonly object _lock = new();
    T _value;
    bool _unreadable;
    bool _held;
    readonly List<Func<T, bool>> _pending = []; // changes made while the file was unreadable

    public JsonStore(string file, Func<T> empty, Func<string, T?> parse, Func<T, byte[]> serialize)
    {
        _file = file;
        _empty = empty;
        _parse = parse;
        _serialize = serialize;
        _value = empty();
        lock (_lock) Load(attempts: 4);
    }

    public string FilePath => _file;

    string BackupPath => _file + ".bak";

    /// <summary>The file exists but could not be read: changes are kept in memory only (and the file is left alone).</summary>
    public bool Unreadable { get { lock (_lock) return _unreadable; } }

    /// <summary><see cref="Unreadable"/> because another program holds the file (this can pass), not because it is damaged.</summary>
    public bool Held { get { lock (_lock) return _unreadable && _held; } }

    /// <summary>One more try to read an unreadable file; true when the data is complete (again).</summary>
    public bool TryReload()
    {
        lock (_lock)
        {
            if (_unreadable) Load(attempts: 1);
            return !_unreadable;
        }
    }

    public TR Read<TR>(Func<T, TR> read) { lock (_lock) return read(_value); }

    /// <summary>Read without a closure (called for every item of a long list).</summary>
    public TR Read<TA, TR>(TA arg, Func<T, TA, TR> read) { lock (_lock) return read(_value, arg); }

    /// <summary>Changes the data and saves it when <paramref name="change"/> returns true (false = nothing changed).</summary>
    /// <param name="onUnseen">Used instead of <paramref name="change"/> on data the caller could not have seen (the file
    /// was unreadable until now): for a change that replaces everything.</param>
    public void Update(Func<T, bool> change, Func<T, bool>? onUnseen = null)
    {
        lock (_lock)
        {
            // the file may be readable again: the change then goes on top of what it holds
            bool unseen = false;
            if (_unreadable) { Load(attempts: 1); unseen = !_unreadable; }
            if (!(unseen && onUnseen != null ? onUnseen : change)(_value)) return;
            if (_unreadable)
            {
                _pending.Add(onUnseen ?? change);
                FileOps.Log($"{Path.GetFileName(_file)}: plik jest nieczytelny — zmiana zostaje tylko w pamięci, plik nie zostanie nadpisany");
                return;
            }
            Save();
        }
    }

    // under _lock; false = not on the disk (the old file stays complete), SaveWatch tells the user and tries again
    bool Save()
    {
        var data = _serialize(_value);
        try { FileOps.WriteAtomic(_file, data); }
        catch (Exception ex) { SaveWatch.Failed(_file, ex, SaveAgain); return false; } // logged by WriteAtomic
        SaveWatch.Saved(_file);
        try { FileOps.WriteAtomic(BackupPath, data); } catch { /* logged by WriteAtomic; made with the next save */ }
        return true;
    }

    bool SaveAgain() { lock (_lock) return Save(); }

    // under _lock
    void Loaded(T value)
    {
        _value = value;
        _unreadable = _held = false;
        if (_pending.Count == 0) return;
        bool changed = false;
        foreach (var change in _pending) changed |= change(_value);
        _pending.Clear();
        FileOps.Log($"{Path.GetFileName(_file)}: plik znowu czytelny — dopisuję zmiany zrobione w międzyczasie");
        if (changed) Save();
    }

    /// <summary>The .bak follows a file that was read well: made on the first run of a version that keeps it, and
    /// renewed when an older version (which does not write it) or the user changed the file since.</summary>
    void KeepBackup(string text)
    {
        try
        {
            if (File.Exists(BackupPath) && File.ReadAllText(BackupPath) == text) return;
            FileOps.WriteAtomic(BackupPath, System.Text.Encoding.UTF8.GetBytes(text));
        }
        catch (Exception ex) { FileOps.LogQuiet($"kopia {Path.GetFileName(BackupPath)}", ex); } // made with the next save
    }

    /// <summary>The last good content for a damaged (or emptied) file; null when there is none.</summary>
    T? FromBackup()
    {
        try
        {
            if (!File.Exists(BackupPath)) return null;
            var text = File.ReadAllText(BackupPath);
            return string.IsNullOrWhiteSpace(text) ? null : _parse(text);
        }
        catch (Exception ex) { FileOps.LogQuiet($"kopia {Path.GetFileName(BackupPath)}", ex); return null; }
    }

    // under _lock
    void Load(int attempts)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (!File.Exists(_file)) { Loaded(_empty()); return; }
                var text = File.ReadAllText(_file);
                if (string.IsNullOrWhiteSpace(text))
                {
                    // an empty file holds nothing that could be lost by itself, but the last good content may still be there
                    if (FromBackup() is { } kept) Restore(kept, copy: null); else Loaded(_empty());
                    return;
                }
                var value = _parse(text) ?? _empty();
                KeepBackup(text);
                Loaded(value);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < attempts) Thread.Sleep(100 * attempt); // e.g. an antivirus / backup program holds it for a moment
            }
        }
        _held = last != null && FileOps.IsHeld(last);
        // damaged: the last good content comes back (the damaged file is first copied aside)
        string? copy = null;
        if (!_held && (copy = FileOps.KeepBadCopy(_file)) != null && FromBackup() is { } good) { Restore(good, copy); return; }
        if (_unreadable) return; // already reported and copied aside
        _unreadable = true;
        _value = _empty();
        copy ??= FileOps.KeepBadCopy(_file);
        FileOps.Log($"{Path.GetFileName(_file)} nie daje się odczytać ({last?.GetType().Name}: {last?.Message}); " +
                    (copy != null ? $"kopia: {Path.GetFileName(copy)}; " : "") + "plik nie będzie nadpisywany, dopóki nie da się go odczytać");
    }

    // under _lock
    void Restore(T good, string? copy)
    {
        FileOps.Log($"{Path.GetFileName(_file)} był uszkodzony: przywrócono ostatnią dobrą zawartość" + (copy != null ? $"; uszkodzony plik: {Path.GetFileName(copy)}" : ""));
        Loaded(good);
        Save();
    }
}

public static class JsonStore
{
    /// <summary>A set of file paths (case-insensitive) kept as a JSON list of strings.</summary>
    public static JsonStore<HashSet<string>> PathSet(string file) => new(file,
        () => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        json => new HashSet<string>(JsonSerializer.Deserialize<List<string>>(json) ?? [], StringComparer.OrdinalIgnoreCase),
        set => JsonSerializer.SerializeToUtf8Bytes(set.ToList()));
}
