using System.Text.Json;

namespace Fototeka;

/// <summary>
/// One small JSON file with the user's own data (favourites, "Inne", screenshot choices, smart albums, folder list),
/// held in memory and saved atomically after every change.
/// A missing file simply means "nothing yet". A file that exists but can't be read (held by another program, damaged)
/// must never be replaced by an empty list: reading is retried, the file is copied aside as &lt;name&gt;.bad-&lt;time&gt;,
/// and nothing is saved over it until it has been read successfully (every change tries to read it again first).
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

    /// <summary>The file exists but could not be read: changes are kept in memory only (and the file is left alone).</summary>
    public bool Unreadable { get { lock (_lock) return _unreadable; } }

    public TR Read<TR>(Func<T, TR> read) { lock (_lock) return read(_value); }

    /// <summary>Read without a closure (called for every item of a long list).</summary>
    public TR Read<TA, TR>(TA arg, Func<T, TA, TR> read) { lock (_lock) return read(_value, arg); }

    /// <summary>Changes the data and saves it when <paramref name="change"/> returns true (false = nothing changed).</summary>
    public void Update(Func<T, bool> change)
    {
        lock (_lock)
        {
            // the file may be readable again: the change then goes on top of what it holds
            if (_unreadable) Load(attempts: 1);
            if (!change(_value)) return;
            if (_unreadable)
            {
                FileOps.Log($"{Path.GetFileName(_file)}: plik jest nieczytelny — zmiana zostaje tylko w pamięci, plik nie zostanie nadpisany");
                return;
            }
            try { FileOps.WriteAtomic(_file, _serialize(_value)); }
            catch { /* logged by WriteAtomic; the old file stays complete */ }
        }
    }

    // under _lock
    void Load(int attempts)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (!File.Exists(_file)) { _value = _empty(); _unreadable = false; return; }
                var text = File.ReadAllText(_file);
                // an empty file holds nothing that could be lost (e.g. left by a crash of a very old version)
                _value = string.IsNullOrWhiteSpace(text) ? _empty() : _parse(text) ?? _empty();
                _unreadable = false;
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < attempts) Thread.Sleep(100 * attempt); // e.g. an antivirus / backup program holds it for a moment
            }
        }
        if (_unreadable) return; // already reported and copied aside
        _unreadable = true;
        _value = _empty();
        var copy = FileOps.KeepBadCopy(_file);
        FileOps.Log($"{Path.GetFileName(_file)} nie daje się odczytać ({last?.GetType().Name}: {last?.Message}); " +
                    (copy != null ? $"kopia: {Path.GetFileName(copy)}; " : "") + "plik nie będzie nadpisywany, dopóki nie da się go odczytać");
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
