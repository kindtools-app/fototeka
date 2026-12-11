namespace Fototeka;

/// <summary>
/// "Inne" (other): a category the user fills by hand — receipts, documents, notes… Items in it are left out of
/// Zdjęcia / Filmy / Zrzuty ekranu. Kept in others.json (list of paths); the files themselves are not changed.
/// </summary>
public sealed partial class Library
{
    readonly JsonStore<HashSet<string>> _others;
    string OthersFile => System.IO.Path.Combine(_dataDir, "others.json");

    public bool IsOther(Photo p) => _others.Read(p.Path, static (s, path) => s.Contains(path));

    public void SetOther(IEnumerable<Photo> items, bool on) => _others.Update(s =>
    {
        foreach (var p in items) { if (on) s.Add(p.Path); else s.Remove(p.Path); }
        return true;
    });

    void MovedOther(string from, string to) => _others.Update(s => Moved(s, from, to));
}
