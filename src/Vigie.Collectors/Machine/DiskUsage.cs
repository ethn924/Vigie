namespace Vigie.Collectors.Machine;

/// <summary>One entry of a folder: a sub-folder (with everything under it) or a file.</summary>
public sealed record UsageEntry(string Path, string Name, long Bytes, int Files, bool IsFolder);

/// <summary>Where the space of a folder goes. Sizes are file lengths as the file system reports them.</summary>
public sealed record UsageScan(
    string Root,
    IReadOnlyList<UsageEntry> Children,
    IReadOnlyList<UsageEntry> LargestFiles,
    long Bytes,
    int Files,
    int UnreadableFolders,
    TimeSpan Took,
    bool Cancelled);

/// <summary>
/// Read-only folder size scan. Junctions and symbolic links are not followed (no loops, nothing counted twice);
/// folders this account cannot open are counted as unreadable, never guessed.
/// </summary>
public static class DiskUsage
{
    public const string Source = "Système de fichiers (taille des fichiers)";

    public static UsageScan Scan(string root, int largest, IProgress<(int Files, long Bytes)>? progress, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var top = new PriorityQueue<UsageEntry, long>();
        var children = new List<UsageEntry>();
        long total = 0;
        var files = 0;
        var unreadable = 0;
        var lastReport = DateTime.UtcNow;

        void Keep(FileInfo f)
        {
            top.Enqueue(new UsageEntry(f.FullName, f.Name, f.Length, 1, false), f.Length);
            if (top.Count > largest)
            {
                top.Dequeue();
            }

            if (progress is not null && DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
            {
                lastReport = DateTime.UtcNow;
                progress.Report((files, total));
            }
        }

        (long Bytes, int Files) Folder(DirectoryInfo dir)
        {
            long bytes = 0;
            var count = 0;
            var stack = new Stack<DirectoryInfo>([dir]);
            while (stack.Count > 0 && !ct.IsCancellationRequested)
            {
                var d = stack.Pop();
                try
                {
                    foreach (var e in d.EnumerateFileSystemInfos())
                    {
                        if (e.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            continue;
                        }

                        if (e is DirectoryInfo sub)
                        {
                            stack.Push(sub);
                        }
                        else if (e is FileInfo f)
                        {
                            bytes += f.Length;
                            count++;
                            total += f.Length;
                            files++;
                            Keep(f);
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
                {
                    unreadable++;
                }
            }

            return (bytes, count);
        }

        var rootInfo = new DirectoryInfo(root);
        long looseBytes = 0;
        var looseFiles = 0;
        try
        {
            foreach (var e in rootInfo.EnumerateFileSystemInfos())
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                if (e is DirectoryInfo d)
                {
                    var (b, n) = Folder(d);
                    children.Add(new UsageEntry(d.FullName, d.Name, b, n, true));
                }
                else if (e is FileInfo f)
                {
                    looseBytes += f.Length;
                    looseFiles++;
                    total += f.Length;
                    files++;
                    Keep(f);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            unreadable++;
        }

        if (looseFiles > 0)
        {
            children.Add(new UsageEntry(rootInfo.FullName, "Fichiers à la racine de ce dossier", looseBytes, looseFiles, false));
        }

        var biggest = new List<UsageEntry>();
        while (top.Count > 0)
        {
            biggest.Add(top.Dequeue());
        }

        biggest.Reverse();
        return new UsageScan(rootInfo.FullName, [.. children.OrderByDescending(c => c.Bytes)], biggest, total, files, unreadable,
            DateTime.UtcNow - started, ct.IsCancellationRequested);
    }
}
