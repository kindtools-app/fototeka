using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fototeka;

/// <summary>
/// Whether two paths lead to one and the same file: a folder can be reached twice through a junction, a "subst" drive or
/// a mapped share of this computer. Such a pair has the same content, but removing one removes both.
/// </summary>
public static class FileIdentity
{
    /// <param name="Id">volume and file number, null when the file system gives none</param>
    /// <param name="FinalPath">the path with junctions and "subst" drives resolved</param>
    /// <param name="Links">names of the file on its volume (hard links): each can go without losing the content</param>
    public sealed record Info((uint Volume, ulong Index)? Id, string? FinalPath, uint Links);

    /// <summary>Null when the file can't be opened.</summary>
    public static Info? Of(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            (uint, ulong)? id = null;
            uint links = 1;
            if (GetFileInformationByHandle(h, out var i))
            {
                ulong index = (ulong)i.IndexHigh << 32 | i.IndexLow;
                if (index != 0) id = (i.VolumeSerial, index);
                links = i.Links;
            }
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
            if (n > sb.Capacity) { sb.Capacity = (int)n; n = GetFinalPathNameByHandle(h, sb, n, 0); }
            return new Info(id, n > 0 ? sb.ToString() : null, links);
        }
        catch (Exception ex) { FileOps.LogQuiet("rozpoznanie pliku", ex); return null; }
    }

    /// <summary>The same file under two paths. Two hard links are not: each keeps the content without the other.</summary>
    public static bool Same(Info a, Info b)
    {
        if (a.FinalPath != null && string.Equals(a.FinalPath, b.FinalPath, StringComparison.OrdinalIgnoreCase)) return true;
        return a.Id != null && a.Id == b.Id && a.Links <= 1 && b.Links <= 1;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct ByHandle
    {
        public uint Attributes;
        public long Created, Accessed, Written; // FILETIMEs (two DWORDs each: hence Pack = 4)
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandle info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint size, uint flags);
}
