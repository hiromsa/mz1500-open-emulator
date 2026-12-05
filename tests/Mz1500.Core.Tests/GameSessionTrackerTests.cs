using Mz1500.Core.Machine;
using Mz1500.Core.Storage;
using Mz1500.Gui;

namespace Mz1500.Core.Tests;

public class GameSessionTrackerTests
{
    [Fact]
    public void Session_RemainsAnchoredDuringMultiDiskSwapWithoutReset()
    {
        var tracker = new GameSessionTracker(@"C:\FakeStates");
        Assert.Equal(GameSessionTracker.DefaultSessionKey, tracker.CurrentSessionKey);

        // First disk inserted -> establishes game session
        tracker.OnMediaInserted(@"C:\Games\SpaceGame_Disk1.qdf");
        Assert.Equal("SpaceGame_Disk1", tracker.CurrentSessionKey);
        Assert.Equal("SpaceGame_Disk1", tracker.CurrentSessionLabel);

        // Swapping to Disk 2 without resetting -> keeps the Disk 1 session group
        tracker.OnMediaInserted(@"C:\Games\SpaceGame_Disk2.qdf");
        Assert.Equal("SpaceGame_Disk1", tracker.CurrentSessionKey);
        Assert.EndsWith(Path.Combine("SpaceGame_Disk1", "quick.mzstate"), tracker.GetQuickSlotFilePath());
        Assert.EndsWith(Path.Combine("SpaceGame_Disk1", "slot_10.mzstate"), tracker.GetSlotFilePath(10));
    }

    [Fact]
    public void Session_SwitchesWhenResetWithNewPrimaryMediaOrBooted()
    {
        var tracker = new GameSessionTracker(@"C:\FakeStates");
        tracker.OnMediaBooted(@"C:\Games\GameA.qdf");
        Assert.Equal("GameA", tracker.CurrentSessionKey);

        var machine = new Mz1500Machine();
        machine.Reset();
        tracker.OnMachineReset(machine);
        Assert.Equal(GameSessionTracker.DefaultSessionKey, tracker.CurrentSessionKey);

        var tempFd = Path.Combine(Path.GetTempPath(), "GameB_Test.d88");
        try
        {
            FloppyDiskImage.CreateBlankD88File(tempFd, FloppyMediaType.Media2D);
            Assert.True(machine.FloppyController.OpenDisk(0, tempFd));
            tracker.OnMachineReset(machine);
            Assert.Equal("GameB_Test", tracker.CurrentSessionKey);
        }
        finally
        {
            machine.FloppyController.CloseDisk(0);
            if (File.Exists(tempFd))
            {
                File.Delete(tempFd);
            }
        }
    }

    [Fact]
    public void SanitizeFileName_ReplacesInvalidCharacters()
    {
        var sanitized = GameSessionTracker.SanitizeFileName("Game: Part 1 / <Test>*?");
        Assert.DoesNotContain(':', sanitized);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('<', sanitized);
        Assert.DoesNotContain('>', sanitized);
        Assert.DoesNotContain('*', sanitized);
        Assert.DoesNotContain('?', sanitized);
    }
}
