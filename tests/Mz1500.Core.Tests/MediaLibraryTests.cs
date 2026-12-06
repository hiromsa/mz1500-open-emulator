using System.IO.Compression;
using System.Text;
using Mz1500.Gui;

namespace Mz1500.Core.Tests;

/// <summary>
/// Unit tests for the managed Quick Disk / Cassette Tape library: title/side parsing,
/// copying/extracting folders and ZIP archives into a configurable library folder,
/// grouping edits (merge / split / reorder), favorites, and keyword filtering.
/// </summary>
public class MediaLibraryTests
{
    [Fact]
    public void MediaTitleParser_GroupsSideABAndMultiDiskNames()
    {
        var a = MediaTitleParser.ParseTitleAndLabel("SampleGame (Side A).qdf");
        var b = MediaTitleParser.ParseTitleAndLabel("SampleGame (Side B).qdf");
        Assert.Equal("SampleGame", a.GroupTitle);
        Assert.Equal("SampleGame", b.GroupTitle);
        Assert.Equal("A面", a.ItemLabel);
        Assert.Equal("B面", b.ItemLabel);
        Assert.True(a.SortOrder < b.SortOrder);

        var d1 = MediaTitleParser.ParseTitleAndLabel("DemoRpg_Disk1.qdf");
        var d2 = MediaTitleParser.ParseTitleAndLabel("DemoRpg_Disk2.qdf");
        Assert.Equal("DemoRpg", d1.GroupTitle);
        Assert.Equal("DemoRpg", d2.GroupTitle);
        Assert.Equal("Disk 1", d1.ItemLabel);
        Assert.Equal("Disk 2", d2.ItemLabel);

        var p1 = MediaTitleParser.ParseTitleAndLabel("boot.qdf", "MyAwesomeGame");
        var p2 = MediaTitleParser.ParseTitleAndLabel("data.qdf", "MyAwesomeGame");
        Assert.Equal("MyAwesomeGame", p1.GroupTitle);
        Assert.Equal("MyAwesomeGame", p2.GroupTitle);
        Assert.Equal("System", p1.ItemLabel);
        Assert.Equal("Data", p2.ItemLabel);

        // Inline archive-style metadata after disk/side/role marker
        var t1 = MediaTitleParser.ParseTitleAndLabel("DemoAction (Side A)(198X)(Publisher).qdf");
        var t2 = MediaTitleParser.ParseTitleAndLabel("DemoAction (PCG Data)(198X)(Publisher).qdf");
        var tA = MediaTitleParser.ParseTitleAndLabel("a.qdf", "DemoAction (Side A)(198X)(Publisher)");
        var tB = MediaTitleParser.ParseTitleAndLabel("b.qdf", "DemoAction (Side A)(198X)(Publisher)");
        Assert.Equal("DemoAction (198X)(Publisher)", t1.GroupTitle);
        Assert.Equal("DemoAction (198X)(Publisher)", t2.GroupTitle);
        Assert.Equal("DemoAction (198X)(Publisher)", tA.GroupTitle);
        Assert.Equal("DemoAction (198X)(Publisher)", tB.GroupTitle);
        Assert.Equal("A面", t1.ItemLabel);
        Assert.Equal("PCG Data", t2.ItemLabel);
        Assert.Equal("A面", tA.ItemLabel);
        Assert.Equal("B面", tB.ItemLabel);
    }

    [Fact]
    public void MediaTitleParser_ReadsMztInternalTitle()
    {
        var mzt = new byte[128];
        mzt[0] = 0x01;
        var nameBytes = Encoding.ASCII.GetBytes("DEMO TITLE");
        Array.Copy(nameBytes, 0, mzt, 1, nameBytes.Length);
        mzt[1 + nameBytes.Length] = 0x0D;

        Assert.Equal("DEMO TITLE", MediaTitleParser.TryReadMztInternalTitle(mzt));
    }

    [Fact]
    public void MediaLibraryService_CopiesFilesAndExtractsZipIntoManagedLibraryDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mz1500_lib_test_{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(root, "source_roms");
        var libraryDir = Path.Combine(root, "managed_library");
        var libraryPath = Path.Combine(root, "library.json");
        Directory.CreateDirectory(sourceDir);

        try
        {
            var mztBytes = new byte[140];
            mztBytes[0] = 0x01;
            Encoding.ASCII.GetBytes("TEST GAME").CopyTo(mztBytes, 1);
            mztBytes[10] = 0x0D;
            var srcMzt = Path.Combine(sourceDir, "TestGame.mzt");
            File.WriteAllBytes(srcMzt, mztBytes);

            var zipPath = Path.Combine(sourceDir, "TwoDiskPackage.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteZipEntry(zip, "boot.qdf", [1, 2, 3, 4]);
                WriteZipEntry(zip, "scenario.qdf", [5, 6, 7, 8]);
            }

            var service = new MediaLibraryService(libraryPath, libraryDir);
            var summary = service.AddPaths([sourceDir]);
            Assert.Equal(3, summary.FilesCopiedOrExtracted);
            Assert.Equal(3, summary.ItemsAdded);
            Assert.Equal(2, service.Groups.Count);

            var zipGroup = Assert.Single(service.Groups, g => g.Title == "TwoDiskPackage");
            Assert.Equal(2, zipGroup.Items.Count);
            Assert.All(zipGroup.Items, item =>
            {
                Assert.False(item.IsFromArchive);
                Assert.StartsWith(libraryDir, item.FilePath, StringComparison.OrdinalIgnoreCase);
                Assert.True(File.Exists(item.FilePath));
            });

            var mztGroup = Assert.Single(service.Groups, g => g.Title == "TestGame");
            Assert.Equal("TEST GAME", mztGroup.Items[0].InternalTitle);
            Assert.StartsWith(libraryDir, mztGroup.Items[0].FilePath, StringComparison.OrdinalIgnoreCase);

            // Re-scanning the managed library directory is idempotent
            var rescan = service.RescanAll();
            Assert.Equal(0, rescan.ItemsAdded);

            // Loading bytes returns direct copied path for write-back without touching original source
            var loaded = service.LoadItemBytes(zipGroup.Items[0], LibraryInsertTarget.QuickDisk, out var writeBack);
            Assert.Equal([1, 2, 3, 4], loaded);
            Assert.Equal(zipGroup.Items[0].FilePath, writeBack);

            // Deleting with deleteCopiedFiles removes copied files inside libraryDir, never original source
            service.DeleteGroup(mztGroup.Id, deleteCopiedFiles: true);
            Assert.False(File.Exists(mztGroup.Items[0].FilePath));
            Assert.True(File.Exists(srcMzt));

            // Persistence roundtrip preserves remaining group and libraryDir
            var reloadedService = new MediaLibraryService(libraryPath);
            reloadedService.Load();
            Assert.Single(reloadedService.Groups);
            Assert.Equal(Path.GetFullPath(libraryDir), reloadedService.LibraryDirectory);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void MediaLibraryService_MergeSplitFavoritesAndSearchWorkAsExpected()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mz1500_lib_ops_{Guid.NewGuid():N}");
        var srcDir = Path.Combine(root, "src");
        var libDir = Path.Combine(root, "lib");
        Directory.CreateDirectory(srcDir);

        try
        {
            var opPath = Path.Combine(srcDir, "OP_DISK.qdf");
            var mainPath = Path.Combine(srcDir, "MAIN_GAME.qdf");
            var tapePath = Path.Combine(srcDir, "COOL_TAPE.mzf");
            File.WriteAllBytes(opPath, [0x4D]);
            File.WriteAllBytes(mainPath, [0x4D]);
            File.WriteAllBytes(tapePath, [0x01, (byte)'H', (byte)'I', 0x0D]);

            var service = new MediaLibraryService(
                Path.Combine(root, "library.json"),
                libDir);
            service.AddPaths([opPath, mainPath, tapePath]);
            Assert.Equal(3, service.Groups.Count);

            var opGroup = Assert.Single(service.Groups, g => g.Title == "OP_DISK");
            var mainGroup = Assert.Single(service.Groups, g => g.Title == "MAIN_GAME");

            // Merge unrelated multi-disk game files into one group
            var merged = service.MergeGroups([opGroup.Id, mainGroup.Id], "Legend RPG");
            Assert.NotNull(merged);
            Assert.Equal("Legend RPG", merged!.Title);
            Assert.Equal(2, merged.Items.Count);
            Assert.Equal(2, service.Groups.Count);

            // Reorder disks inside group
            var secondId = merged.Items[1].Id;
            service.MoveItemWithinGroup(merged.Id, secondId, -1);
            Assert.Equal(secondId, merged.Items[0].Id);

            // Favorite & filters
            service.SetGroupFavorite(merged.Id, true);
            Assert.Single(service.FilterGroups("", LibraryFilterKind.Favorites, LibrarySortOrder.TitleAscending));
            Assert.Single(service.FilterGroups("Legend", LibraryFilterKind.QuickDisk, LibrarySortOrder.TitleAscending));
            Assert.Empty(service.FilterGroups("Legend", LibraryFilterKind.Tape, LibrarySortOrder.TitleAscending));
            Assert.Single(service.FilterGroups("COOL", LibraryFilterKind.Tape, LibrarySortOrder.TitleAscending));

            // Split item back out
            var split = service.SplitItemToNewGroup(merged.Id, secondId);
            Assert.NotNull(split);
            Assert.Equal(3, service.Groups.Count);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void WriteZipEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }
}
