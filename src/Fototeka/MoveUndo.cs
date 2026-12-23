namespace Fototeka;

/// <summary>
/// The last move of files that can still be taken back: only the newest one, only once and only while the app runs.
/// The paths stay here; the page gets a token, so an old "Cofnij" can't undo a newer move.
/// </summary>
sealed class MoveUndo
{
    readonly object _lock = new();
    string? _token;
    List<(string From, string To)> _moves = [];

    /// <summary>Keeps this move instead of the previous one. A move of no files changes nothing and gives no token.</summary>
    public string? Remember(List<(string From, string To)> moves)
    {
        if (moves.Count == 0) return null;
        lock (_lock)
        {
            _moves = moves;
            return _token = Guid.NewGuid().ToString("N");
        }
    }

    /// <summary>Hands out the move of this token and forgets it. Null: a newer move came since, or it was undone already.</summary>
    public List<(string From, string To)>? Take(string? token)
    {
        lock (_lock)
        {
            if (token == null || token != _token) return null;
            var moves = _moves;
            _token = null;
            _moves = [];
            return moves;
        }
    }
}
