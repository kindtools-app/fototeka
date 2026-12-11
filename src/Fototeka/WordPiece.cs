using System.Globalization;
using System.Text;

namespace Fototeka;

/// <summary>
/// BERT WordPiece tokenizer as used by the multilingual (cased) DistilBERT text encoder: no lower-casing, no accent
/// stripping, CJK characters and punctuation split off, then greedy longest-match sub-words ("##" continuations).
/// </summary>
public sealed class WordPiece
{
    readonly Dictionary<string, int> _vocab;
    public readonly int Cls, Sep, Unk;
    public const int MaxLength = 128; // what the sentence-transformers model was trained with

    public WordPiece(string vocabText)
    {
        _vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        var lines = vocabText.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimEnd('\r');
            if (t.Length > 0) _vocab.TryAdd(t, i); // token id = line number
        }
        Cls = _vocab["[CLS]"];
        Sep = _vocab["[SEP]"];
        Unk = _vocab["[UNK]"];
    }

    public List<int> Encode(string text)
    {
        var ids = new List<int> { Cls };
        foreach (var word in BasicTokens(text))
        {
            WordPieces(word, ids);
            if (ids.Count >= MaxLength - 1) break;
        }
        if (ids.Count > MaxLength - 1) ids.RemoveRange(MaxLength - 1, ids.Count - (MaxLength - 1));
        ids.Add(Sep);
        return ids;
    }

    static IEnumerable<string> BasicTokens(string text)
    {
        var sb = new StringBuilder();
        foreach (var r in text.EnumerateRunes())
        {
            int c = r.Value;
            if (c == 0 || c == 0xFFFD || (Rune.IsControl(r) && c is not ('\t' or '\n' or '\r'))) continue;
            if (Rune.IsWhiteSpace(r)) { sb.Append(' '); continue; }
            if (IsCjk(c) || IsPunct(r)) { sb.Append(' ').Append(r.ToString()).Append(' '); continue; }
            sb.Append(r.ToString());
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    void WordPieces(string word, List<int> ids)
    {
        if (word.Length > 100) { ids.Add(Unk); return; }
        var pieces = new List<int>();
        int start = 0;
        while (start < word.Length)
        {
            int end = word.Length, found = -1;
            while (start < end)
            {
                var sub = (start > 0 ? "##" : "") + word[start..end];
                if (_vocab.TryGetValue(sub, out var id)) { found = id; break; }
                end--;
                if (end > start && char.IsLowSurrogate(word[end])) end--; // never split a surrogate pair
            }
            if (found < 0) { ids.Add(Unk); return; }
            pieces.Add(found);
            start = end;
        }
        ids.AddRange(pieces);
    }

    static bool IsPunct(Rune r)
    {
        int c = r.Value;
        if (c is >= 33 and <= 47 or >= 58 and <= 64 or >= 91 and <= 96 or >= 123 and <= 126) return true;
        return Rune.GetUnicodeCategory(r) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }

    static bool IsCjk(int c) =>
        c is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0x20000 and <= 0x2A6DF or >= 0x2A700 and <= 0x2B73F
          or >= 0x2B740 and <= 0x2B81F or >= 0x2B820 and <= 0x2CEAF or >= 0xF900 and <= 0xFAFF or >= 0x2F800 and <= 0x2FA1F;
}
