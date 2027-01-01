namespace Fototeka;

/// <summary>
/// A slow-motion video starts muted; the choice made for it (🔇) ends with it. Windows remembers a program's mute even after it
/// is closed, so it has to be taken back every time. The mute from before waits in a small file meanwhile: when the program was
/// killed during such a video, or there was no sound device to take it back on, the next video does it.
/// </summary>
/// <param name="set">false = it could not be set</param>
sealed class SlowMotionMute(string file, Func<bool> get, Func<bool, bool> set)
{
    bool _quiet;

    /// <summary>Before a video starts.</summary>
    public void Before(bool slow)
    {
        if (!_quiet) Restore(); // left from another run
        if (!slow) return;
        if (!_quiet && !File.Exists(file))
        {
            var before = get();
            try { File.WriteAllText(file, before ? "1" : "0"); }
            catch (Exception ex) when (FileOps.IsHeld(ex)) { FileOps.LogQuiet("wyciszenie filmu: zapis", ex); }
            _before = before;
        }
        _quiet = true;
        set(true);
    }

    bool _before;

    /// <summary>After the video has stopped, not before: no scrap of its sound is heard.</summary>
    public void After()
    {
        if (!_quiet) return;
        _quiet = false;
        if (!Restore()) set(_before); // the file could not be written
    }

    /// <summary>false = there is nothing written down.</summary>
    bool Restore()
    {
        try
        {
            if (!File.Exists(file)) return false;
            if (set(File.ReadAllText(file) == "1")) File.Delete(file);
        }
        catch (Exception ex) when (FileOps.IsHeld(ex)) { FileOps.LogQuiet("wyciszenie filmu: przywrócenie", ex); }
        return true;
    }
}
