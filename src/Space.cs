using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Windows;

namespace Sweep;

/// <summary>One folder in a disk scan. Sizes are what files really take on disk.</summary>
public sealed class DirNode
{
    public required string Name { get; init; }
    public DirNode? Parent { get; init; }
    public List<DirNode> Dirs { get; } = [];
    public List<(string Name, long Size)> TopFiles { get; } = [];   // largest files directly in this folder (1 MB and up)
    public long FilesSize;
    public int FileCount;
    public long Size;          // everything below
    public long TotalFiles;    // file count below
    public bool Unreadable;
    public string FullPath => Parent == null ? Name : Path.Combine(Parent.FullPath, Name);
}

/// <summary>Walks a drive the way WinDirStat/WizTree do, without following links, and keeps the biggest folders and files.</summary>
public sealed class SpaceScan
{
    const int TopPerFolder = 8, TopOverall = 200;
    const long MinListed = 1L << 20;

    static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public required DirNode Root { get; init; }
    public List<(string Path, long Size)> Largest { get; } = [];
    public long Scanned => Root.Size;
    int files;
    public int Files { get => files; init => files = value; }
    public long Progress => Interlocked.Read(ref progressBytes);
    long progressBytes;

    readonly record struct Entry(string Name, bool IsDir, long Length, FileAttributes Attr);

    public static SpaceScan Start(string root, CancellationToken ct, out Task task)
    {
        var scan = new SpaceScan { Root = new DirNode { Name = root } };
        task = Task.Run(() => scan.Run(ct), ct);
        return scan;
    }

    void Run(CancellationToken ct)
    {
        ReadFolder(Root, Root.Name);
        Parallel.ForEach(Root.Dirs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, d => Walk(d, ct));
        Total(Root);
        lock (Largest) Largest.Sort((a, b) => b.Size.CompareTo(a.Size));
    }

    void Walk(DirNode node, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        ReadFolder(node, node.FullPath);
        foreach (var d in node.Dirs) Walk(d, ct);
    }

    void ReadFolder(DirNode node, string path)
    {
        try
        {
            var en = new FileSystemEnumerable<Entry>(path, (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.IsDirectory, e.Length, e.Attributes), Opts);
            foreach (var e in en)
            {
                if (e.IsDir) { node.Dirs.Add(new DirNode { Name = e.Name, Parent = node }); continue; }
                long size = OnDisk(path, e);
                node.FilesSize += size; node.FileCount++;
                Interlocked.Increment(ref files);
                Interlocked.Add(ref progressBytes, size);
                if (size < MinListed) continue;
                Keep(node.TopFiles, (e.Name, size), TopPerFolder);
                lock (Largest) Keep(Largest, (Path.Combine(path, e.Name), size), TopOverall);
            }
        }
        catch { node.Unreadable = true; }
    }

    static void Keep(List<(string, long Size)> list, (string, long Size) item, int max)
    {
        if (list.Count >= max)
        {
            int min = 0;
            for (int i = 1; i < list.Count; i++) if (list[i].Size < list[min].Size) min = i;
            if (list[min].Size >= item.Size) return;
            list.RemoveAt(min);
        }
        list.Add(item);
    }

    static void Total(DirNode n)
    {
        long size = n.FilesSize, count = n.FileCount;
        foreach (var d in n.Dirs) { Total(d); size += d.Size; count += d.TotalFiles; }
        n.Size = size; n.TotalFiles = count;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string path, out uint high);

    static long OnDisk(string dir, in Entry e)
    {
        const FileAttributes cloudOnly = FileAttributes.Offline | (FileAttributes)0x00400000 /* recall on data access */ | (FileAttributes)0x00040000 /* recall on open */;
        if ((e.Attr & cloudOnly) != 0) return 0;   // OneDrive/Dropbox placeholders take no local space
        if ((e.Attr & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return e.Length;
        uint low = GetCompressedFileSizeW(Path.Combine(dir, e.Name), out uint high);
        return low == uint.MaxValue && Marshal.GetLastWin32Error() != 0 ? e.Length : ((long)high << 32) | low;
    }
}

/// <summary>A row in the Space tab.</summary>
public sealed class SpaceRow
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required long Size { get; init; }
    public required double Percent { get; init; }
    public bool IsDir { get; init; }
    public bool IsAggregate { get; init; }
    public DirNode? Node { get; init; }
    public string Detail { get; init; } = "";
    public string SizeText => Fmt.Bytes(Size);
    public string PercentText => Percent >= 0.1 ? $"{Percent:0.#}%" : "<0.1%";
    public string Glyph => IsAggregate ? "" : IsDir ? "" : "";      // folder / document
    // Hidden (not Collapsed) so every row keeps the same columns and the bars line up.
    public Visibility DrillVisibility => IsDir && !IsAggregate ? Visibility.Visible : Visibility.Hidden;
    public Visibility OpenVisibility => IsAggregate ? Visibility.Hidden : Visibility.Visible;
}
