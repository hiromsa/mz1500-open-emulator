using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mz1500.Gui;

public enum MediaSourceKind
{
    Folder,
    ZipArchive,
    File,
}

public enum LibraryFilterKind
{
    All,
    Favorites,
    QuickDisk,
    Tape,
}

public enum LibrarySortOrder
{
    TitleAscending,
    RecentlyPlayed,
    RecentlyAdded,
}

public sealed class MediaSourceEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Path { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MediaSourceKind Kind { get; set; }
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class MediaLibraryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? SourceId { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string? ArchiveEntryPath { get; set; }
    public string DisplayLabel { get; set; } = "本体";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LibraryMediaKind Kind { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LibraryInsertTarget PreferredTarget { get; set; } = LibraryInsertTarget.Auto;
    public string? InternalTitle { get; set; }
    public long FileSize { get; set; }
    public int SortOrder { get; set; }
    public DateTime? LastPlayedUtc { get; set; }

    [JsonIgnore]
    public bool IsMissingCached { get; set; }

    [JsonIgnore]
    public bool IsFromArchive => !string.IsNullOrEmpty(ArchiveEntryPath);

    [JsonIgnore]
    public string FileName => IsFromArchive
        ? Path.GetFileName(ArchiveEntryPath!)
        : Path.GetFileName(FilePath);

    [JsonIgnore]
    public string Extension => Path.GetExtension(FileName).ToLowerInvariant();

    [JsonIgnore]
    public string DisplayLocation => IsFromArchive
        ? $"{Path.GetFileName(FilePath)} :: {ArchiveEntryPath}"
        : FilePath;

    [JsonIgnore]
    public string SessionKey => IsFromArchive
        ? $"{FilePath}::{ArchiveEntryPath}"
        : FilePath;
}

public sealed class MediaLibraryGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastPlayedUtc { get; set; }
    public int PlayCount { get; set; }
    public List<MediaLibraryItem> Items { get; set; } = [];
}

public sealed class MediaLibraryData
{
    public string? LibraryDirectory { get; set; }
    public List<MediaSourceEntry> Sources { get; set; } = [];
    public List<MediaLibraryGroup> Groups { get; set; } = [];
}

public sealed record LibraryScanSummary(int FilesCopiedOrExtracted, int ItemsAdded, int ItemsUpdated);

/// <summary>
/// Managed Quick Disk / Cassette Tape library: copies imported files and extracts ZIP
/// media entries into a configurable local library directory so runtime browsing,
/// filtering, and write-back stay instant with zero archive overhead.
/// </summary>
public sealed class MediaLibraryService
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly object sync = new();
    private readonly string libraryFilePath;
    private readonly string saveOverlayDirectory;
    private string libraryDirectory;
    private MediaLibraryData data = new();

    public event Action? LibraryChanged;

    public MediaLibraryService(
        string? libraryFilePath = null,
        string? libraryDirectory = null,
        string? saveOverlayDirectory = null)
    {
        this.libraryFilePath = libraryFilePath ?? GetDefaultLibraryFilePath();
        this.libraryDirectory = NormalizeDirectoryPath(
            string.IsNullOrWhiteSpace(libraryDirectory)
                ? EmulatorSettings.GetDefaultLibraryDirectory()
                : libraryDirectory);
        this.saveOverlayDirectory = saveOverlayDirectory ?? GetDefaultSaveOverlayDirectory();
    }

    public string LibraryDirectory
    {
        get
        {
            lock (sync)
            {
                return libraryDirectory;
            }
        }
    }

    public IReadOnlyList<MediaLibraryGroup> Groups
    {
        get
        {
            lock (sync)
            {
                return data.Groups.ToList();
            }
        }
    }

    public static string GetDefaultLibraryFilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "library.json");

    public static string GetDefaultSaveOverlayDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Mz1500Emulator",
            "library_saves");

    public void SetLibraryDirectory(string directory, bool rescan = false)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var normalized = NormalizeDirectoryPath(directory);
        lock (sync)
        {
            libraryDirectory = normalized;
            data.LibraryDirectory = normalized;
            Directory.CreateDirectory(libraryDirectory);
        }

        Save();
        if (rescan)
        {
            RescanAll();
        }
        else
        {
            LibraryChanged?.Invoke();
        }
    }

    public void Load(string? preferredLibraryDirectory = null)
    {
        lock (sync)
        {
            try
            {
                if (File.Exists(libraryFilePath))
                {
                    var loaded = JsonSerializer.Deserialize<MediaLibraryData>(File.ReadAllText(libraryFilePath), SerializerOptions);
                    data = loaded ?? new MediaLibraryData();
                    data.Sources ??= [];
                    data.Groups ??= [];
                    foreach (var group in data.Groups)
                    {
                        group.Items ??= [];
                    }
                }
                else
                {
                    data = new MediaLibraryData();
                }
            }
            catch (Exception)
            {
                data = new MediaLibraryData();
            }

            if (!string.IsNullOrWhiteSpace(preferredLibraryDirectory))
            {
                libraryDirectory = NormalizeDirectoryPath(preferredLibraryDirectory);
            }
            else if (!string.IsNullOrWhiteSpace(data.LibraryDirectory))
            {
                libraryDirectory = NormalizeDirectoryPath(data.LibraryDirectory);
            }

            data.LibraryDirectory = libraryDirectory;
            RefreshExistenceCacheLocked();
        }
    }

    public void Save()
    {
        try
        {
            string json;
            lock (sync)
            {
                data.LibraryDirectory = libraryDirectory;
                json = JsonSerializer.Serialize(data, SerializerOptions);
            }

            var dir = Path.GetDirectoryName(libraryFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(libraryFilePath, json);
        }
        catch (Exception)
        {
            // Ignore write failures so UI never crashes.
        }
    }

    /// <summary>
    /// Background-friendly import: copies external files / extracts external ZIPs into
    /// <see cref="LibraryDirectory"/> (or indexes in place if already inside it).
    /// </summary>
    public Task<LibraryScanSummary> AddPathsAsync(IEnumerable<string> paths, IProgress<string>? progress = null)
    {
        var pathList = paths.ToList();
        return Task.Run(() => AddPaths(pathList, progress));
    }

    /// <summary>
    /// Copies external media files / extracts ZIP media entries into <see cref="LibraryDirectory"/>
    /// and indexes them into title groups. Files already inside <see cref="LibraryDirectory"/> are
    /// indexed directly without redundant copying.
    /// </summary>
    public LibraryScanSummary AddPaths(IEnumerable<string> paths, IProgress<string>? progress = null)
    {
        string targetRoot;
        lock (sync)
        {
            targetRoot = libraryDirectory;
        }

        Directory.CreateDirectory(targetRoot);

        var importedFiles = new List<(string FilePath, string? PreferredPackageTitle, int PreferredCount)>();
        var copiedOrExtracted = 0;

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception)
            {
                continue;
            }

            if (Directory.Exists(fullPath))
            {
                var insideLibrary = IsPathInsideDirectory(fullPath, targetRoot);
                try
                {
                    foreach (var file in Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories))
                    {
                        var ext = Path.GetExtension(file).ToLowerInvariant();
                        if (ext == ".zip")
                        {
                            copiedOrExtracted += ExtractZipIntoLibrary(file, targetRoot, importedFiles, progress);
                        }
                        else if (MediaTitleParser.IsSupportedMediaExtension(ext))
                        {
                            if (insideLibrary)
                            {
                                importedFiles.Add((file, null, 0));
                            }
                            else
                            {
                                var copied = CopyFileIntoLibrary(file, fullPath, targetRoot, progress);
                                if (copied is not null)
                                {
                                    importedFiles.Add((copied, null, 0));
                                    copiedOrExtracted++;
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Skip inaccessible subfolders.
                }
            }
            else if (File.Exists(fullPath))
            {
                var ext = Path.GetExtension(fullPath).ToLowerInvariant();
                if (ext == ".zip")
                {
                    copiedOrExtracted += ExtractZipIntoLibrary(fullPath, targetRoot, importedFiles, progress);
                }
                else if (MediaTitleParser.IsSupportedMediaExtension(ext))
                {
                    if (IsPathInsideDirectory(fullPath, targetRoot))
                    {
                        importedFiles.Add((fullPath, null, 0));
                    }
                    else
                    {
                        var copied = CopySingleFileIntoLibrary(fullPath, targetRoot, progress);
                        if (copied is not null)
                        {
                            importedFiles.Add((copied, null, 0));
                            copiedOrExtracted++;
                        }
                    }
                }
            }
        }

        var discovered = BuildDiscoveredList(importedFiles, progress);
        int itemsAdded;
        int itemsUpdated;
        lock (sync)
        {
            (itemsAdded, itemsUpdated) = MergeDiscoveredMediaLocked(discovered);
            RefreshExistenceCacheLocked();
        }

        if (copiedOrExtracted > 0 || itemsAdded > 0 || itemsUpdated > 0)
        {
            Save();
            LibraryChanged?.Invoke();
        }

        return new LibraryScanSummary(copiedOrExtracted, itemsAdded, itemsUpdated);
    }

    public Task<LibraryScanSummary> RescanAllAsync(IProgress<string>? progress = null) =>
        Task.Run(() => RescanAll(progress));

    /// <summary>Scans the managed <see cref="LibraryDirectory"/> for media files and updates the catalog.</summary>
    public LibraryScanSummary RescanAll(IProgress<string>? progress = null)
    {
        string targetRoot;
        lock (sync)
        {
            targetRoot = libraryDirectory;
        }

        Directory.CreateDirectory(targetRoot);
        var discoveredFiles = new List<(string FilePath, string? PreferredPackageTitle, int PreferredCount)>();

        try
        {
            foreach (var file in Directory.EnumerateFiles(targetRoot, "*", SearchOption.AllDirectories))
            {
                if (MediaTitleParser.IsSupportedMediaExtension(Path.GetExtension(file)))
                {
                    discoveredFiles.Add((file, null, 0));
                }
            }
        }
        catch (Exception)
        {
            // Ignore transient directory errors.
        }

        var discovered = BuildDiscoveredList(discoveredFiles, progress);
        int added;
        int updated;
        lock (sync)
        {
            (added, updated) = MergeDiscoveredMediaLocked(discovered);
            RefreshExistenceCacheLocked();
        }

        if (added > 0 || updated > 0)
        {
            Save();
            LibraryChanged?.Invoke();
        }

        return new LibraryScanSummary(0, added, updated);
    }

    public int PruneMissingItems()
    {
        int removed;
        lock (sync)
        {
            RefreshExistenceCacheLocked();
            removed = 0;
            foreach (var group in data.Groups)
            {
                removed += group.Items.RemoveAll(item => item.IsMissingCached);
            }

            data.Groups.RemoveAll(g => g.Items.Count == 0);
        }

        if (removed > 0)
        {
            Save();
            LibraryChanged?.Invoke();
        }

        return removed;
    }

    public bool HasSavedOverlay(MediaLibraryItem item) =>
        item.IsFromArchive && File.Exists(GetZipSaveOverlayPath(item));

    public string GetZipSaveOverlayPath(MediaLibraryItem item)
    {
        var key = $"{Path.GetFullPath(item.FilePath).ToLowerInvariant()}|{item.ArchiveEntryPath}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        var ext = item.Extension;
        if (string.IsNullOrEmpty(ext))
        {
            ext = ".qdf";
        }

        return Path.Combine(saveOverlayDirectory, $"{hash}{ext}");
    }

    public byte[] LoadItemBytes(MediaLibraryItem item, LibraryInsertTarget target, out string? writeBackPath)
    {
        if (!item.IsFromArchive)
        {
            writeBackPath = item.FilePath;
            return File.ReadAllBytes(item.FilePath);
        }

        var overlayPath = GetZipSaveOverlayPath(item);
        if (target == LibraryInsertTarget.QuickDisk)
        {
            Directory.CreateDirectory(saveOverlayDirectory);
            writeBackPath = overlayPath;
            if (File.Exists(overlayPath))
            {
                return File.ReadAllBytes(overlayPath);
            }
        }
        else
        {
            writeBackPath = null;
        }

        using var archive = ZipFile.OpenRead(item.FilePath);
        var entry = archive.GetEntry(item.ArchiveEntryPath!)
            ?? throw new FileNotFoundException($"Archive entry not found: {item.ArchiveEntryPath}", item.FilePath);
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public void SetGroupFavorite(string groupId, bool isFavorite)
    {
        lock (sync)
        {
            var group = FindGroupLocked(groupId);
            if (group is null || group.IsFavorite == isFavorite)
            {
                return;
            }

            group.IsFavorite = isFavorite;
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public void RenameGroup(string groupId, string newTitle)
    {
        var trimmed = newTitle.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        lock (sync)
        {
            var group = FindGroupLocked(groupId);
            if (group is null || group.Title == trimmed)
            {
                return;
            }

            group.Title = trimmed;
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public void UpdateItem(string groupId, string itemId, string newLabel, LibraryInsertTarget preferredTarget)
    {
        lock (sync)
        {
            var group = FindGroupLocked(groupId);
            var item = group?.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
            {
                return;
            }

            var trimmedLabel = string.IsNullOrWhiteSpace(newLabel) ? item.DisplayLabel : newLabel.Trim();
            if (item.DisplayLabel == trimmedLabel && item.PreferredTarget == preferredTarget)
            {
                return;
            }

            item.DisplayLabel = trimmedLabel;
            item.PreferredTarget = preferredTarget;
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public void MoveItemWithinGroup(string groupId, string itemId, int delta)
    {
        lock (sync)
        {
            var group = FindGroupLocked(groupId);
            if (group is null)
            {
                return;
            }

            var index = group.Items.FindIndex(i => i.Id == itemId);
            var nextIndex = index + delta;
            if (index < 0 || nextIndex < 0 || nextIndex >= group.Items.Count || index == nextIndex)
            {
                return;
            }

            (group.Items[index], group.Items[nextIndex]) = (group.Items[nextIndex], group.Items[index]);
            for (var i = 0; i < group.Items.Count; i++)
            {
                group.Items[i].SortOrder = i + 1;
            }
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public MediaLibraryGroup? MergeGroups(IReadOnlyList<string> groupIds, string? customTitle = null)
    {
        if (groupIds.Count < 2)
        {
            return null;
        }

        MediaLibraryGroup? target;
        lock (sync)
        {
            var selected = data.Groups.Where(g => groupIds.Contains(g.Id)).ToList();
            if (selected.Count < 2)
            {
                return null;
            }

            target = selected[0];
            if (!string.IsNullOrWhiteSpace(customTitle))
            {
                target.Title = customTitle.Trim();
            }

            for (var i = 1; i < selected.Count; i++)
            {
                var other = selected[i];
                target.IsFavorite |= other.IsFavorite;
                target.PlayCount += other.PlayCount;
                if (other.LastPlayedUtc > target.LastPlayedUtc || !target.LastPlayedUtc.HasValue)
                {
                    target.LastPlayedUtc = other.LastPlayedUtc;
                }

                foreach (var item in other.Items)
                {
                    if (item.DisplayLabel == "本体")
                    {
                        item.DisplayLabel = $"Disk {target.Items.Count + 1}";
                    }

                    item.SortOrder = target.Items.Count + 1;
                    target.Items.Add(item);
                }

                data.Groups.Remove(other);
            }

            if (target.Items.Count > 1 && target.Items[0].DisplayLabel == "本体")
            {
                target.Items[0].DisplayLabel = "Disk 1";
            }
        }

        Save();
        LibraryChanged?.Invoke();
        return target;
    }

    public MediaLibraryGroup? SplitItemToNewGroup(string sourceGroupId, string itemId, string? newGroupTitle = null)
    {
        MediaLibraryGroup? created;
        lock (sync)
        {
            var source = FindGroupLocked(sourceGroupId);
            if (source is null || source.Items.Count <= 1)
            {
                return null;
            }

            var item = source.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
            {
                return null;
            }

            source.Items.Remove(item);
            var parsed = MediaTitleParser.ParseTitleAndLabel(item.FileName);
            created = new MediaLibraryGroup
            {
                Title = string.IsNullOrWhiteSpace(newGroupTitle) ? parsed.GroupTitle : newGroupTitle.Trim(),
                AddedAtUtc = DateTime.UtcNow,
                Items = [item],
            };
            data.Groups.Add(created);
        }

        Save();
        LibraryChanged?.Invoke();
        return created;
    }

    public void DeleteGroup(string groupId, bool deleteCopiedFiles = false)
    {
        List<MediaLibraryItem> removedItems = [];
        string targetRoot;
        bool removed;
        lock (sync)
        {
            targetRoot = libraryDirectory;
            var group = FindGroupLocked(groupId);
            if (group is null)
            {
                return;
            }

            removedItems.AddRange(group.Items);
            removed = data.Groups.Remove(group);
        }

        if (deleteCopiedFiles)
        {
            foreach (var item in removedItems)
            {
                DeleteFileIfInsideLibrary(item, targetRoot);
            }
        }

        if (removed)
        {
            Save();
            LibraryChanged?.Invoke();
        }
    }

    public void RemoveItem(string groupId, string itemId, bool deleteCopiedFile = false)
    {
        MediaLibraryItem? removedItem = null;
        string targetRoot;
        lock (sync)
        {
            targetRoot = libraryDirectory;
            var group = FindGroupLocked(groupId);
            if (group is null)
            {
                return;
            }

            removedItem = group.Items.FirstOrDefault(i => i.Id == itemId);
            if (removedItem is null)
            {
                return;
            }

            group.Items.Remove(removedItem);
            if (group.Items.Count == 0)
            {
                data.Groups.Remove(group);
            }
        }

        if (deleteCopiedFile && removedItem is not null)
        {
            DeleteFileIfInsideLibrary(removedItem, targetRoot);
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public void RecordPlayed(string groupId, string itemId)
    {
        lock (sync)
        {
            var group = FindGroupLocked(groupId);
            var item = group?.Items.FirstOrDefault(i => i.Id == itemId);
            if (group is null || item is null)
            {
                return;
            }

            var now = DateTime.UtcNow;
            group.LastPlayedUtc = now;
            group.PlayCount++;
            item.LastPlayedUtc = now;
        }

        Save();
        LibraryChanged?.Invoke();
    }

    public IReadOnlyList<MediaLibraryGroup> FilterGroups(
        string? query,
        LibraryFilterKind filter,
        LibrarySortOrder sort)
    {
        var terms = string.IsNullOrWhiteSpace(query)
            ? []
            : query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        lock (sync)
        {
            IEnumerable<MediaLibraryGroup> matches = data.Groups.Where(group =>
                MatchesFilter(group, filter) && MatchesSearch(group, terms));

            matches = sort switch
            {
                LibrarySortOrder.RecentlyPlayed => matches
                    .OrderByDescending(g => g.IsFavorite)
                    .ThenByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue)
                    .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase),
                LibrarySortOrder.RecentlyAdded => matches
                    .OrderByDescending(g => g.AddedAtUtc)
                    .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase),
                _ => matches
                    .OrderByDescending(g => g.IsFavorite)
                    .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase),
            };

            return matches.ToList();
        }
    }

    public MediaLibraryGroup? FindGroup(string groupId)
    {
        lock (sync)
        {
            return FindGroupLocked(groupId);
        }
    }

    private MediaLibraryGroup? FindGroupLocked(string groupId) =>
        data.Groups.FirstOrDefault(g => g.Id == groupId);

    private void RefreshExistenceCacheLocked()
    {
        foreach (var group in data.Groups)
        {
            foreach (var item in group.Items)
            {
                item.IsMissingCached = !File.Exists(item.FilePath);
            }
        }
    }

    private static void DeleteFileIfInsideLibrary(MediaLibraryItem item, string libraryRoot)
    {
        if (item.IsFromArchive || !IsPathInsideDirectory(item.FilePath, libraryRoot))
        {
            return;
        }

        try
        {
            if (File.Exists(item.FilePath))
            {
                File.Delete(item.FilePath);
            }

            var parentDir = Path.GetDirectoryName(item.FilePath);
            if (!string.IsNullOrEmpty(parentDir) &&
                !string.Equals(NormalizeDirectoryPath(parentDir), NormalizeDirectoryPath(libraryRoot), StringComparison.OrdinalIgnoreCase) &&
                IsPathInsideDirectory(parentDir, libraryRoot) &&
                Directory.Exists(parentDir) &&
                !Directory.EnumerateFileSystemEntries(parentDir).Any())
            {
                Directory.Delete(parentDir);
            }
        }
        catch (Exception)
        {
            // Ignore locked/missing file cleanup failures.
        }
    }

    private static int ExtractZipIntoLibrary(
        string zipPath,
        string libraryRoot,
        List<(string FilePath, string? PreferredPackageTitle, int PreferredCount)> importedFiles,
        IProgress<string>? progress)
    {
        var count = 0;
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var zipStem = Path.GetFileNameWithoutExtension(zipPath);
            var mediaEntries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name) &&
                            MediaTitleParser.IsSupportedMediaExtension(Path.GetExtension(e.Name)))
                .ToList();
            if (mediaEntries.Count == 0)
            {
                return 0;
            }

            var treatAsSingleGroup = ShouldTreatEntriesAsSingleGroup(mediaEntries, zipStem);
            var normalizedZipTitle = MediaTitleParser.ParseTitleAndLabel(zipStem + ".zip").GroupTitle;
            var zipFolderName = SanitizeFileName(zipStem);

            foreach (var entry in mediaEntries)
            {
                progress?.Report($"展開中: {zipStem}/{entry.Name}");
                var entryRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                var safeSubDir = Path.GetDirectoryName(entryRel);
                var destDir = string.IsNullOrEmpty(safeSubDir)
                    ? Path.Combine(libraryRoot, zipFolderName)
                    : Path.Combine(libraryRoot, zipFolderName, SanitizeRelativeSubpath(safeSubDir));
                Directory.CreateDirectory(destDir);

                var destFileName = SanitizeFileName(entry.Name);
                var destPath = Path.Combine(destDir, destFileName);
                destPath = CopyStreamToLibraryPath(entry, destPath);
                importedFiles.Add((destPath, treatAsSingleGroup ? normalizedZipTitle : null, mediaEntries.Count));
                count++;
            }
        }
        catch (Exception)
        {
            // Skip corrupt or unreadable ZIP archives cleanly.
        }

        return count;
    }

    private static string? CopyFileIntoLibrary(
        string sourceFile,
        string sourceRootFolder,
        string libraryRoot,
        IProgress<string>? progress)
    {
        try
        {
            var relDir = Path.GetRelativePath(sourceRootFolder, Path.GetDirectoryName(sourceFile) ?? sourceRootFolder);
            var rootName = SanitizeFileName(Path.GetFileName(sourceRootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            var destDir = relDir == "."
                ? Path.Combine(libraryRoot, rootName)
                : Path.Combine(libraryRoot, rootName, SanitizeRelativeSubpath(relDir));
            Directory.CreateDirectory(destDir);
            var destPath = ResolveDestinationPathForFile(sourceFile, Path.Combine(destDir, Path.GetFileName(sourceFile)));
            progress?.Report($"コピー中: {Path.GetFileName(sourceFile)}");
            if (!File.Exists(destPath))
            {
                File.Copy(sourceFile, destPath, overwrite: false);
            }

            return destPath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? CopySingleFileIntoLibrary(
        string sourceFile,
        string libraryRoot,
        IProgress<string>? progress)
    {
        try
        {
            var parsed = MediaTitleParser.ParseTitleAndLabel(Path.GetFileName(sourceFile));
            var folderName = SanitizeFileName(parsed.GroupTitle);
            var destDir = Path.Combine(libraryRoot, folderName);
            Directory.CreateDirectory(destDir);
            var destPath = ResolveDestinationPathForFile(sourceFile, Path.Combine(destDir, Path.GetFileName(sourceFile)));
            progress?.Report($"コピー中: {Path.GetFileName(sourceFile)}");
            if (!File.Exists(destPath))
            {
                File.Copy(sourceFile, destPath, overwrite: false);
            }

            return destPath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string CopyStreamToLibraryPath(ZipArchiveEntry entry, string preferredDestPath)
    {
        using var entryStream = entry.Open();
        using var ms = new MemoryStream();
        entryStream.CopyTo(ms);
        var bytes = ms.ToArray();

        var candidate = preferredDestPath;
        var dir = Path.GetDirectoryName(preferredDestPath)!;
        var stem = Path.GetFileNameWithoutExtension(preferredDestPath);
        var ext = Path.GetExtension(preferredDestPath);
        var suffix = 2;

        while (File.Exists(candidate))
        {
            var existing = File.ReadAllBytes(candidate);
            if (existing.AsSpan().SequenceEqual(bytes))
            {
                return candidate; // Identical file already present
            }

            candidate = Path.Combine(dir, $"{stem} ({suffix++}){ext}");
        }

        File.WriteAllBytes(candidate, bytes);
        return candidate;
    }

    private static string ResolveDestinationPathForFile(string sourceFile, string preferredDestPath)
    {
        var candidate = preferredDestPath;
        var dir = Path.GetDirectoryName(preferredDestPath)!;
        var stem = Path.GetFileNameWithoutExtension(preferredDestPath);
        var ext = Path.GetExtension(preferredDestPath);
        var srcInfo = new FileInfo(sourceFile);
        var suffix = 2;

        while (File.Exists(candidate))
        {
            var dstInfo = new FileInfo(candidate);
            if (srcInfo.Length == dstInfo.Length &&
                File.ReadAllBytes(sourceFile).AsSpan().SequenceEqual(File.ReadAllBytes(candidate)))
            {
                return candidate;
            }

            candidate = Path.Combine(dir, $"{stem} ({suffix++}){ext}");
        }

        return candidate;
    }

    private static bool ShouldTreatEntriesAsSingleGroup(List<ZipArchiveEntry> entries, string zipStem)
    {
        if (entries.Count <= 1 || entries.Count > 8)
        {
            return false;
        }

        var hasSubdirs = entries.Any(e => e.FullName.Replace('\\', '/').Contains('/'));
        var parsed = entries
            .Select(e =>
            {
                var entryDir = Path.GetDirectoryName(e.FullName.Replace('\\', '/'))?.Trim('/');
                var container = !string.IsNullOrEmpty(entryDir) ? Path.GetFileName(entryDir) : zipStem;
                return MediaTitleParser.ParseTitleAndLabel(e.Name, container);
            })
            .ToList();

        var distinctTitles = parsed.Select(p => p.GroupTitle).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (distinctTitles == 1)
        {
            return true;
        }

        return !hasSubdirs && entries.Count <= 4 && parsed.All(p => p.SortOrder > 0);
    }

    private static List<DiscoveredMedia> BuildDiscoveredList(
        List<(string FilePath, string? PreferredPackageTitle, int PreferredCount)> files,
        IProgress<string>? progress)
    {
        var output = new List<DiscoveredMedia>(files.Count);
        foreach (var (filePath, packageTitle, packageCount) in files)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            var kind = MediaTitleParser.ClassifyExtension(ext);
            if (kind is null)
            {
                continue;
            }

            var parentDir = Path.GetDirectoryName(filePath);
            var containerTitle = packageTitle ?? (string.IsNullOrEmpty(parentDir) ? null : Path.GetFileName(parentDir));
            var parsed = MediaTitleParser.ParseTitleAndLabel(Path.GetFileName(filePath), containerTitle);

            var groupTitle = !string.IsNullOrEmpty(packageTitle) ? packageTitle : parsed.GroupTitle;
            var itemLabel = !string.IsNullOrEmpty(packageTitle) && parsed.ItemLabel == "本体" && packageCount > 1
                ? Path.GetFileNameWithoutExtension(filePath)
                : parsed.ItemLabel;

            long size = 0;
            string? internalTitle = null;
            try
            {
                var info = new FileInfo(filePath);
                size = info.Length;
                if (kind is LibraryMediaKind.Tape or LibraryMediaKind.MztDual && size >= 18)
                {
                    var header = new byte[Math.Min(128, (int)size)];
                    using var fs = File.OpenRead(filePath);
                    var read = fs.Read(header, 0, header.Length);
                    internalTitle = MediaTitleParser.TryReadMztInternalTitle(header.AsSpan(0, read));
                }
            }
            catch (Exception)
            {
                // Ignore metadata read failures.
            }

            var groupKey = $"title:{groupTitle.ToLowerInvariant()}";

            output.Add(new DiscoveredMedia(
                filePath,
                groupKey,
                groupTitle,
                itemLabel,
                parsed.SortOrder,
                kind.Value,
                internalTitle,
                size));
        }

        progress?.Report($"カタログ更新中... ({output.Count} 件)");
        return output;
    }

    private (int Added, int Updated) MergeDiscoveredMediaLocked(List<DiscoveredMedia> discovered)
    {
        var added = 0;
        var updated = 0;

        var existingByPath = new Dictionary<string, (MediaLibraryGroup Group, MediaLibraryItem Item)>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var group in data.Groups)
        {
            foreach (var item in group.Items)
            {
                var key = string.IsNullOrEmpty(item.ArchiveEntryPath)
                    ? item.FilePath
                    : $"{item.FilePath}::{item.ArchiveEntryPath}";
                existingByPath[key] = (group, item);
            }
        }

        var groupsByAutoKey = new Dictionary<string, MediaLibraryGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in discovered)
        {
            if (existingByPath.TryGetValue(entry.FilePath, out var existing))
            {
                groupsByAutoKey.TryAdd(entry.GroupKey, existing.Group);
                var item = existing.Item;
                var changed = false;
                if (item.FileSize != entry.FileSize)
                {
                    item.FileSize = entry.FileSize;
                    changed = true;
                }

                if (!string.IsNullOrEmpty(entry.InternalTitle) && item.InternalTitle != entry.InternalTitle)
                {
                    item.InternalTitle = entry.InternalTitle;
                    changed = true;
                }

                if (changed)
                {
                    updated++;
                }

                continue;
            }

            if (!groupsByAutoKey.TryGetValue(entry.GroupKey, out var targetGroup))
            {
                targetGroup = data.Groups.FirstOrDefault(g =>
                    string.Equals(g.Title, entry.GroupTitle, StringComparison.OrdinalIgnoreCase));

                if (targetGroup is null)
                {
                    targetGroup = new MediaLibraryGroup
                    {
                        Title = entry.GroupTitle,
                        AddedAtUtc = DateTime.UtcNow,
                    };
                    data.Groups.Add(targetGroup);
                }

                groupsByAutoKey[entry.GroupKey] = targetGroup;
            }

            var newItem = new MediaLibraryItem
            {
                FilePath = entry.FilePath,
                DisplayLabel = entry.ItemLabel,
                Kind = entry.Kind,
                InternalTitle = entry.InternalTitle,
                FileSize = entry.FileSize,
                SortOrder = entry.SortOrder,
            };
            targetGroup.Items.Add(newItem);
            existingByPath[entry.FilePath] = (targetGroup, newItem);
            added++;
        }

        foreach (var group in groupsByAutoKey.Values.Distinct())
        {
            group.Items.Sort((a, b) =>
            {
                var cmp = a.SortOrder.CompareTo(b.SortOrder);
                return cmp != 0 ? cmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
            });
        }

        return (added, updated);
    }

    /// <summary>
    /// Re-normalizes group titles and disk/side labels across the existing catalog
    /// (for example merging "(Side A)", "(Side B)", and "(PCG Data)" variants of one game).
    /// </summary>
    public (int MergedGroups, int RelabeledItems) AutoOrganizeGroups()
    {
        var mergedCount = 0;
        var relabeledCount = 0;

        lock (sync)
        {
            var byNormalizedTitle = new Dictionary<string, MediaLibraryGroup>(StringComparer.OrdinalIgnoreCase);
            var nextGroups = new List<MediaLibraryGroup>(data.Groups.Count);

            foreach (var group in data.Groups)
            {
                var normalizedGroupTitle = MediaTitleParser.ParseTitleAndLabel(group.Title + ".qdf").GroupTitle;
                if (!string.Equals(group.Title, normalizedGroupTitle, StringComparison.Ordinal))
                {
                    group.Title = normalizedGroupTitle;
                }

                foreach (var item in group.Items)
                {
                    var parentName = Path.GetFileName(Path.GetDirectoryName(item.FilePath));
                    var parsed = MediaTitleParser.ParseTitleAndLabel(item.FileName, parentName);
                    if (parsed.ItemLabel != "本体" && !string.Equals(item.DisplayLabel, parsed.ItemLabel, StringComparison.Ordinal))
                    {
                        var stem = Path.GetFileNameWithoutExtension(item.FileName);
                        if (string.Equals(item.DisplayLabel, stem, StringComparison.OrdinalIgnoreCase) ||
                            item.DisplayLabel == "本体")
                        {
                            item.DisplayLabel = parsed.ItemLabel;
                            item.SortOrder = parsed.SortOrder;
                            relabeledCount++;
                        }
                    }
                }

                if (byNormalizedTitle.TryGetValue(group.Title, out var target))
                {
                    target.IsFavorite |= group.IsFavorite;
                    target.PlayCount += group.PlayCount;
                    if (group.LastPlayedUtc > target.LastPlayedUtc || !target.LastPlayedUtc.HasValue)
                    {
                        target.LastPlayedUtc = group.LastPlayedUtc;
                    }

                    foreach (var item in group.Items)
                    {
                        target.Items.Add(item);
                    }

                    mergedCount++;
                }
                else
                {
                    byNormalizedTitle[group.Title] = group;
                    nextGroups.Add(group);
                }
            }

            foreach (var group in nextGroups)
            {
                if (group.Items.Count > 1)
                {
                    var idx = 1;
                    foreach (var item in group.Items.Where(i => i.DisplayLabel == "本体"))
                    {
                        item.DisplayLabel = $"Disk {idx++}";
                        relabeledCount++;
                    }
                }

                group.Items.Sort((a, b) =>
                {
                    var cmp = a.SortOrder.CompareTo(b.SortOrder);
                    return cmp != 0 ? cmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
                });
            }

            data.Groups = nextGroups;
        }

        if (mergedCount > 0 || relabeledCount > 0)
        {
            Save();
            LibraryChanged?.Invoke();
        }

        return (mergedCount, relabeledCount);
    }

    private static bool MatchesFilter(MediaLibraryGroup group, LibraryFilterKind filter) => filter switch
    {
        LibraryFilterKind.Favorites => group.IsFavorite,
        LibraryFilterKind.QuickDisk => group.Items.Any(i => i.Kind is LibraryMediaKind.QuickDisk or LibraryMediaKind.MztDual),
        LibraryFilterKind.Tape => group.Items.Any(i => i.Kind is LibraryMediaKind.Tape or LibraryMediaKind.MztDual),
        _ => true,
    };

    private static bool MatchesSearch(MediaLibraryGroup group, string[] terms)
    {
        if (terms.Length == 0)
        {
            return true;
        }

        foreach (var term in terms)
        {
            var hit = group.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || group.Items.Any(item =>
                    item.DisplayLabel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    item.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(item.InternalTitle) &&
                     item.InternalTitle.Contains(term, StringComparison.OrdinalIgnoreCase)));

            if (!hit)
            {
                return false;
            }
        }

        return true;
    }

    private static string NormalizeDirectoryPath(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsPathInsideDirectory(string candidatePath, string directoryPath)
    {
        var fullCandidate = Path.GetFullPath(candidatePath);
        var fullDir = NormalizeDirectoryPath(directoryPath);
        if (string.Equals(fullCandidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), fullDir, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return fullCandidate.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        var result = sb.ToString().TrimEnd('.', ' ');
        return string.IsNullOrEmpty(result) ? "Imported" : result;
    }

    private static string SanitizeRelativeSubpath(string subPath)
    {
        var parts = subPath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0
            ? string.Empty
            : Path.Combine(parts.Select(SanitizeFileName).ToArray());
    }

    private sealed record DiscoveredMedia(
        string FilePath,
        string GroupKey,
        string GroupTitle,
        string ItemLabel,
        int SortOrder,
        LibraryMediaKind Kind,
        string? InternalTitle,
        long FileSize);
}
