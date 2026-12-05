using Mz1500.Core.Machine;
using Mz1500.Core.Memory;
using Mz1500.Core.State;
using Mz1500.Core.Storage;

namespace Mz1500.Core.Tests;

public class MachineStateAndRewindTests : IDisposable
{
    private readonly string tempDir = Path.Combine(
        Path.GetTempPath(),
        "Mz1500StateTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static Mz1500Machine CreateBootedLoopMachine()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        // Switch 0000h-0FFFh to RAM so we can place a small Z80 counter loop at 0000h.
        machine.Memory.WriteControlPort(0xE0, 0);
        // Loop at 0000h:
        //   LD HL, 8000h   (21 00 80)
        //   INC (HL)       (34)
        //   INC A          (3C)
        //   OUT (F2h), A   (D3 F2)
        //   JR -6          (18 FA -> back to 0003h: INC (HL))
        byte[] program = [0x21, 0x00, 0x80, 0x34, 0x3C, 0xD3, 0xF2, 0x18, 0xFA];
        Array.Copy(program, machine.Memory.Ram, program.Length);
        return machine;
    }

    private static byte[] CreateMinimalMzt(string name, byte[] body, ushort loadAddr = 0x1200, ushort execAddr = 0x1200)
    {
        var mzt = new byte[128 + body.Length];
        mzt[0] = 0x01; // machine code
        for (var i = 0; i < Math.Min(name.Length, 16); i++)
        {
            mzt[1 + i] = (byte)name[i];
        }

        mzt[17] = 0x0D;
        mzt[0x12] = (byte)(body.Length & 0xFF);
        mzt[0x13] = (byte)(body.Length >> 8);
        mzt[0x14] = (byte)(loadAddr & 0xFF);
        mzt[0x15] = (byte)(loadAddr >> 8);
        mzt[0x16] = (byte)(execAddr & 0xFF);
        mzt[0x17] = (byte)(execAddr >> 8);
        Array.Copy(body, 0, mzt, 128, body.Length);
        return mzt;
    }

    [Fact]
    public void SaveAndLoadFile_RestoresExactDeterminismAcrossSubsequentFrames()
    {
        Directory.CreateDirectory(tempDir);
        var statePath = Path.Combine(tempDir, "test_state.mzstate");

        var reference = CreateBootedLoopMachine();
        reference.RamFileEnabled = false;
        reference.RamFile.Memory[0x1234] = 0xAB;
        reference.CmosRam.Memory[0x0456] = 0xCD;
        reference.Memory.Vram[0x0010] = 0x41;
        reference.Memory.PcgRam[0x0100] = 0x5A;
        reference.Cpu.Registers.Alternate.BC = 0x1357;
        reference.Cpu.Registers.IX = 0x2468;

        for (var i = 0; i < 12; i++)
        {
            reference.RunFrame();
        }

        var savedMeta = MachineStateSerializer.SaveToFile(reference, statePath, "TestSession");
        Assert.True(File.Exists(statePath));
        Assert.Equal(12, savedMeta.FrameCount);
        Assert.Equal("TestSession", savedMeta.SessionLabel);

        Assert.True(MachineStateSerializer.TryReadMetadata(statePath, out var readMeta));
        Assert.NotNull(readMeta);
        Assert.Equal(12, readMeta!.FrameCount);
        Assert.Equal("TestSession", readMeta.SessionLabel);

        // Advance reference 10 more frames to establish expected future state.
        for (var i = 0; i < 10; i++)
        {
            reference.RunFrame();
        }

        // Load state into a brand new / wiped machine and advance 10 frames.
        var restored = new Mz1500Machine();
        restored.Reset();
        var loadedMeta = MachineStateSerializer.LoadFromFile(restored, statePath);
        Assert.Equal(12, loadedMeta.FrameCount);
        Assert.False(restored.RamFileEnabled);
        Assert.Equal(0xAB, restored.RamFile.Memory[0x1234]);
        Assert.Equal(0xCD, restored.CmosRam.Memory[0x0456]);
        Assert.Equal(0x41, restored.Memory.Vram[0x0010]);
        Assert.Equal(0x5A, restored.Memory.PcgRam[0x0100]);
        Assert.Equal(0x1357, restored.Cpu.Registers.Alternate.BC);
        Assert.Equal(0x2468, restored.Cpu.Registers.IX);

        for (var i = 0; i < 10; i++)
        {
            restored.RunFrame();
        }

        Assert.Equal(reference.FrameCount, restored.FrameCount);
        Assert.Equal(reference.Cpu.TStatesElapsed, restored.Cpu.TStatesElapsed);
        Assert.Equal(reference.Cpu.Registers.PC, restored.Cpu.Registers.PC);
        Assert.Equal(reference.Cpu.Registers.AF, restored.Cpu.Registers.AF);
        Assert.Equal(reference.Memory.Ram, restored.Memory.Ram);
        Assert.Equal(reference.Memory.Vram, restored.Memory.Vram);
        Assert.Equal(reference.Memory.PcgRam, restored.Memory.PcgRam);
        Assert.Equal(reference.FrameBuffer, restored.FrameBuffer);
    }

    [Fact]
    public void SaveAndLoadFile_PreservesModifiedQuickDiskFloppyAndTapeMedia()
    {
        Directory.CreateDirectory(tempDir);
        var statePath = Path.Combine(tempDir, "media_state.mzstate");
        var qdPath = Path.Combine(tempDir, "game_disk1.qdf");
        var fdPath = Path.Combine(tempDir, "save_disk.d88");
        var tapePath = Path.Combine(tempDir, "intro.mzt");

        File.WriteAllBytes(qdPath, QuickDiskImage.CreateBlankQdfBytes(formatted: true));
        FloppyDiskImage.CreateBlankD88File(fdPath, FloppyMediaType.Media2D, "SAVEDISK");
        File.WriteAllBytes(tapePath, CreateMinimalMzt("TAPEAPP", [0xC9]));

        var machine = CreateBootedLoopMachine();
        machine.FloppyEnabled = true;
        machine.QuickDisk.OpenDisk(qdPath);
        machine.QuickDisk.Image.WriteEntry(100, 0x42); // simulate in-memory QD write
        Assert.True(machine.FloppyController.OpenDisk(0, fdPath));
        var fdImage = machine.FloppyController.GetDisk(0);
        Assert.True(fdImage.FormatTrack(0, 0));
        fdImage.InsertSector(0, 0, 1, 1, deleted: false, dataCrcError: false, fillData: 0xE5, length: 256);
        fdImage.SyncBuffer();
        Assert.True(fdImage.GetSector(0, 0, 0));
        Assert.True(fdImage.WriteSectorByte(5, 0x99));
        machine.DataRecorder.OpenTape(tapePath);
        machine.DataRecorder.SetRemote(true);
        machine.RunFrame();

        var meta = MachineStateSerializer.SaveToFile(machine, statePath, "MultiMedia");
        Assert.Contains("QD:game_disk1.qdf", meta.MediaSummary);
        Assert.Contains("FD1:save_disk.d88", meta.MediaSummary);
        Assert.Contains("Tape:intro.mzt", meta.MediaSummary);

        // Eject everything and reset a fresh machine, then restore state.
        var restored = new Mz1500Machine();
        restored.Reset();
        MachineStateSerializer.LoadFromFile(restored, statePath);

        Assert.True(restored.QuickDisk.IsInserted);
        Assert.Equal(qdPath, restored.QuickDisk.FilePath);
        Assert.Equal((ushort)0x42, restored.QuickDisk.Image.Buffer[100]);
        Assert.True(restored.QuickDisk.Image.Modified);

        var restoredFd = restored.FloppyController.GetDisk(0);
        Assert.True(restored.FloppyEnabled);
        Assert.True(restoredFd.Inserted);
        Assert.Equal(fdPath, restoredFd.FilePath);
        Assert.True(restoredFd.GetSector(0, 0, 0));
        Assert.Equal((byte)0x99, restoredFd.ReadSectorByte(5));

        Assert.True(restored.DataRecorder.IsPlaying);
        Assert.Equal(tapePath, restored.DataRecorder.FilePath);
        Assert.True(restored.DataRecorder.TapePosition > 0);
    }

    [Fact]
    public void RewindHistory_StepsBackwardAndForwardAndTruncatesBranchOnResume()
    {
        var machine = CreateBootedLoopMachine();
        var history = new RewindHistory { IntervalFrames = 5, MaxDurationSeconds = 60 };

        // Record initial state at frame 0, then execute 25 frames (captures at 0, 5, 10, 15, 20, 25).
        history.ResetToCurrent(machine);
        for (var i = 0; i < 25; i++)
        {
            machine.RunFrame();
            history.OnFrameExecuted(machine);
        }

        Assert.Equal(25, machine.FrameCount);
        Assert.Equal(6, history.Count);
        Assert.True(history.CanStepBackward);
        Assert.False(history.CanStepForward);

        // Execute 2 extra frames beyond the last periodic checkpoint, then initiate rewind.
        machine.RunFrame();
        machine.RunFrame();
        Assert.Equal(27, machine.FrameCount);
        history.CaptureBeforeRewind(machine);
        Assert.Equal(7, history.Count);

        var frame27Ram = machine.Memory.Ram[0x8000];

        // Step backward twice (27 -> 25 -> 20).
        Assert.True(history.StepBackward(machine));
        Assert.Equal(25, machine.FrameCount);
        Assert.True(history.StepBackward(machine));
        Assert.Equal(20, machine.FrameCount);
        var frame20Ram = machine.Memory.Ram[0x8000];
        Assert.NotEqual(frame27Ram, frame20Ram);
        Assert.True(history.CanStepForward);

        // Over-rewound: step forward back to 25 and then 27.
        Assert.True(history.StepForward(machine));
        Assert.Equal(25, machine.FrameCount);
        Assert.True(history.StepForward(machine));
        Assert.Equal(27, machine.FrameCount);
        Assert.Equal(frame27Ram, machine.Memory.Ram[0x8000]);
        Assert.False(history.CanStepForward);

        // Step back to frame 15 and resume normal execution (should discard 20, 25, 27).
        Assert.True(history.StepBackward(machine)); // 25
        Assert.True(history.StepBackward(machine)); // 20
        Assert.True(history.StepBackward(machine)); // 15
        Assert.Equal(15, machine.FrameCount);

        machine.RunFrame();
        history.OnFrameExecuted(machine);
        Assert.Equal(16, machine.FrameCount);
        Assert.False(history.CanStepForward);
        Assert.Equal(4, history.Count); // 0, 5, 10, 15 remain until next interval at 20
    }

    [Fact]
    public void RewindHistory_TrimsOldestEntriesWhileKeepingRemainingTimelineConsistent()
    {
        var machine = CreateBootedLoopMachine();
        var history = new RewindHistory { IntervalFrames = 5, MaxDurationSeconds = 5 };
        var maxEntries = history.MaxEntries;

        history.ResetToCurrent(machine);
        var totalFrames = (maxEntries + 10) * 5;
        for (var i = 0; i < totalFrames; i++)
        {
            machine.RunFrame();
            history.OnFrameExecuted(machine);
        }

        Assert.Equal(maxEntries, history.Count);
        Assert.Equal(totalFrames, history.LatestFrameCount);

        // Walk all the way back to the oldest retained snapshot, then walk all the way forward.
        var stepsBack = 0;
        while (history.StepBackward(machine))
        {
            stepsBack++;
        }

        Assert.Equal(maxEntries - 1, stepsBack);
        var oldestFrame = machine.FrameCount;
        Assert.Equal(totalFrames - (maxEntries - 1) * 5, oldestFrame);

        var stepsForward = 0;
        while (history.StepForward(machine))
        {
            stepsForward++;
        }

        Assert.Equal(maxEntries - 1, stepsForward);
        Assert.Equal(totalFrames, machine.FrameCount);
    }

    [Fact]
    public void RewindHistory_RestoresQuickDiskSwapAcrossMediaChange()
    {
        Directory.CreateDirectory(tempDir);
        var disk1Path = Path.Combine(tempDir, "disk1.qdf");
        var disk2Path = Path.Combine(tempDir, "disk2.qdf");

        var disk1Bytes = QuickDiskImage.CreateBlankQdfBytes(formatted: true);
        var disk2Bytes = QuickDiskImage.CreateBlankQdfBytes(formatted: true);
        File.WriteAllBytes(disk1Path, disk1Bytes);
        File.WriteAllBytes(disk2Path, disk2Bytes);

        var machine = CreateBootedLoopMachine();
        machine.QuickDisk.OpenDisk(disk1Path);
        machine.QuickDisk.Image.WriteEntry(200, 0x11);

        var history = new RewindHistory { IntervalFrames = 2, MaxDurationSeconds = 10 };
        history.ResetToCurrent(machine);
        for (var i = 0; i < 4; i++)
        {
            machine.RunFrame();
            history.OnFrameExecuted(machine);
        }

        // Swap to Disk 2 without resetting
        machine.QuickDisk.OpenDisk(disk2Path);
        machine.QuickDisk.Image.WriteEntry(200, 0x22);
        for (var i = 0; i < 4; i++)
        {
            machine.RunFrame();
            history.OnFrameExecuted(machine);
        }

        Assert.Equal(disk2Path, machine.QuickDisk.FilePath);
        Assert.Equal((ushort)0x22, machine.QuickDisk.Image.Buffer[200]);

        // Rewind before the swap -> Disk 1 should return
        while (machine.FrameCount > 2 && history.StepBackward(machine))
        {
        }

        Assert.Equal(disk1Path, machine.QuickDisk.FilePath);
        Assert.Equal((ushort)0x11, machine.QuickDisk.Image.Buffer[200]);

        // Step forward past the swap -> Disk 2 should return
        while (history.StepForward(machine))
        {
        }

        Assert.Equal(disk2Path, machine.QuickDisk.FilePath);
        Assert.Equal((ushort)0x22, machine.QuickDisk.Image.Buffer[200]);
    }

    [Fact]
    public void SparseXor_RoundTripsArbitraryChanges()
    {
        var a = new byte[1027];
        var b = new byte[1027];
        var rng = new Random(42);
        rng.NextBytes(a);
        Array.Copy(a, b, a.Length);
        b[12] ^= 0x55;
        b[13] ^= 0xAA;
        b[500] ^= 0xFF;
        b[1026] ^= 0x01;

        var delta = RewindHistory.ComputeSparseXor(a, b);
        var work = a.ToArray();

        RewindHistory.ApplySparseXor(work, delta);
        Assert.Equal(b, work);

        RewindHistory.ApplySparseXor(work, delta);
        Assert.Equal(a, work);
    }
}
