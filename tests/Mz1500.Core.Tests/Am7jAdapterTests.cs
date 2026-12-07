using Mz1500.Core.Input;
using Mz1500.Core.Machine;
using Mz1500.Core.State;

namespace Mz1500.Core.Tests;

public class Am7jAdapterTests
{
    [Fact]
    public void ReadPortBits_Disabled_ReturnsFixedUnconnectedMask()
    {
        var adapter = new Am7jAdapter { Enabled = false, Port1 = Am7jButtons.TriggerA | Am7jButtons.Up };
        Assert.Equal(0x7E, adapter.ReadPortBits(0));
        Assert.Equal(0x7E, adapter.ReadPortBits(50));
        Assert.Equal(0x7E, adapter.ReadPortBits(80));
        Assert.Equal(0x7E, adapter.ReadPortBits(110));
    }

    [Fact]
    public void ReadPortBits_Port1_EncodesAllFourPhases()
    {
        var adapter = new Am7jAdapter { Enabled = true };

        // Neutral: phase 0 has JA2=0, JA1=1; phases 1..3 have JA2=1, JA1=1
        Assert.Equal(0x02, adapter.ReadPortBits(0) & 0x06);
        Assert.Equal(0x06, adapter.ReadPortBits(40) & 0x06);
        Assert.Equal(0x06, adapter.ReadPortBits(70) & 0x06);
        Assert.Equal(0x06, adapter.ReadPortBits(100) & 0x06);

        // Up + TriggerA + Right -> P0: JA1=0; P1: y1=0; P2: y0=0, RIGHT=0; P3: LEFT=1
        adapter.Port1 = Am7jButtons.Up | Am7jButtons.TriggerA | Am7jButtons.Right;
        Assert.Equal(0x00, adapter.ReadPortBits(10) & 0x06);
        Assert.Equal(0x02, adapter.ReadPortBits(50) & 0x06);
        Assert.Equal(0x00, adapter.ReadPortBits(80) & 0x06);
        Assert.Equal(0x06, adapter.ReadPortBits(110) & 0x06);

        // Down + TriggerB + Left -> P0: JA1=1; P1: y1=0, TRG-B=0; P2: y0=1, RIGHT=1; P3: LEFT=0
        adapter.Port1 = Am7jButtons.Down | Am7jButtons.TriggerB | Am7jButtons.Left;
        Assert.Equal(0x02, adapter.ReadPortBits(10) & 0x06);
        Assert.Equal(0x00, adapter.ReadPortBits(50) & 0x06);
        Assert.Equal(0x06, adapter.ReadPortBits(80) & 0x06);
        Assert.Equal(0x04, adapter.ReadPortBits(110) & 0x06);
    }

    [Fact]
    public void ReadPortBits_Port2_IndependentAndMapsToBits3And4()
    {
        var adapter = new Am7jAdapter
        {
            Enabled = true,
            Port1 = Am7jButtons.None,
            Port2 = Am7jButtons.Select | Am7jButtons.TriggerA,
        };

        // Select: y1=0, y0=1, LEFT=1(active low -> 0), RIGHT=1(active low -> 0)
        // P1 remains neutral while P2 encodes Select + TriggerA on bits 3-4.
        Assert.Equal(0x02, adapter.ReadPortBits(10) & 0x06);
        Assert.Equal(0x00, adapter.ReadPortBits(10) & 0x18);
        Assert.Equal(0x08, adapter.ReadPortBits(50) & 0x18);  // y1=0, TRG-B=1
        Assert.Equal(0x10, adapter.ReadPortBits(80) & 0x18);  // y0=1, RIGHT=pressed(0)
        Assert.Equal(0x10, adapter.ReadPortBits(110) & 0x18); // JA2=1, LEFT=pressed(0)
    }

    [Fact]
    public void MachineIntegration_E008ReadAndSaveStatePreserveAm7j()
    {
        var machine = new Mz1500Machine();
        machine.Reset();
        machine.Am7j.Enabled = true;
        machine.Am7j.Port1 = Am7jButtons.TriggerA;

        // Clock phase 0 (T=0): bit 1 (JA1=TRG-A) = 0, bit 2 (JA2=0) = 0.
        var portVal = machine.Memory.Read(0xE008);
        Assert.Equal(0x00, portVal & 0x06);

        var tempState = Path.Combine(Path.GetTempPath(), $"mz1500_am7j_state_{Guid.NewGuid():N}.mz15s");
        try
        {
            MachineStateSerializer.SaveToFile(machine, tempState, "Am7jTest");

            machine.Reset();
            Assert.True(machine.Am7j.Enabled);
            Assert.Equal(Am7jButtons.None, machine.Am7j.Port1);

            MachineStateSerializer.LoadFromFile(machine, tempState);
            Assert.True(machine.Am7j.Enabled);
            Assert.Equal(Am7jButtons.TriggerA, machine.Am7j.Port1);
        }
        finally
        {
            if (File.Exists(tempState))
            {
                File.Delete(tempState);
            }
        }
    }

    [Fact]
    public void GamepadAndKeyboardMapping_ProduceExpectedAm7jButtons()
    {
        var tracker = new GamepadInputEngine.Am7jRapidTracker();

        // Pad snapshot: LeftStickDown + ButtonA + Start(Run), plus ButtonY (always rapid)
        var mask = GamepadSnapshot.MaskFor(GamepadControl.LeftStickDown)
            | GamepadSnapshot.MaskFor(GamepadControl.ButtonA)
            | GamepadSnapshot.MaskFor(GamepadControl.ButtonY)
            | GamepadSnapshot.MaskFor(GamepadControl.Start);
        var snap = new GamepadSnapshot(true, "xinput:0", "TestPad", mask);

        var frame0 = GamepadInputEngine.ResolveAm7jFromSnapshot(snap, tracker, frameNumber: 0, rapidHz: 15, rapidFirePrimaryTriggers: false);
        Assert.True(frame0.HasFlag(Am7jButtons.Down));
        Assert.True(frame0.HasFlag(Am7jButtons.TriggerA));
        Assert.True(frame0.HasFlag(Am7jButtons.TriggerB)); // Y rapid phase ON at frame 0
        Assert.True(frame0.HasFlag(Am7jButtons.Run));

        // 15 Hz at 60 fps => period = 4 frames (on for 0..1, off for 2..3)
        var frame2 = GamepadInputEngine.ResolveAm7jFromSnapshot(snap, tracker, frameNumber: 2, rapidHz: 15, rapidFirePrimaryTriggers: false);
        Assert.True(frame2.HasFlag(Am7jButtons.TriggerA));  // non-rapid A stays held
        Assert.False(frame2.HasFlag(Am7jButtons.TriggerB)); // rapid Y drops on off half-cycle

        // Physical keyboard mapping
        var kbTracker = new GamepadInputEngine.Am7jRapidTracker();
        var kb = new KeyboardMatrix();
        kb.SetKey(0x26, true); // ArrowUp
        kb.SetKey('Z', true);  // TriggerA
        kb.SetKey('A', true);  // Select

        var kbButtons = GamepadInputEngine.ResolveAm7jFromKeyboard(kb, kbTracker, frameNumber: 0, rapidHz: 15, rapidFireTriggers: false);
        Assert.Equal(Am7jButtons.Up | Am7jButtons.TriggerA | Am7jButtons.Select, kbButtons);
    }
}
