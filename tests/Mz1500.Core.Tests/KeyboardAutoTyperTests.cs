using Mz1500.Core.Input;
using Mz1500.Core.Machine;

namespace Mz1500.Core.Tests;

/// <summary>
/// Tests for the automated key typing (quick disk insertion helper): keys are
/// pressed one after another, each held a few frames and released.
/// </summary>
public class KeyboardAutoTyperTests
{
    private const int KeyQ = 0x51; // matrix column 2, row 7
    private const int KeySpace = 0x20; // matrix column 6, row 4

    private static byte PortData(KeyboardMatrix keyboard, int column)
    {
        keyboard.SetColumn(column);
        return keyboard.GetPortBData();
    }

    [Fact]
    public void TypeKeys_TypesEachKeyInSequence_WithPressAndReleaseTiming()
    {
        var keyboard = new KeyboardMatrix();
        keyboard.Reset();
        var typer = new KeyboardAutoTyper(keyboard);
        typer.TypeKeys([KeyQ, KeySpace]);

        // frame 1: Q goes down (column 2, row 7)
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 7), PortData(keyboard, 2));

        // frames 2-3: Q stays down
        typer.AdvanceFrame();
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 7), PortData(keyboard, 2));

        // frame 4: Q released, then an inter key delay of 2 frames
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 2));
        Assert.Equal(0xFF, PortData(keyboard, 6));
        typer.AdvanceFrame();
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 6));

        // frame 7: space goes down (column 6, row 4)
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 4), PortData(keyboard, 6));

        // frames 8-9: space stays down; frame 10: released, sequence finished
        typer.AdvanceFrame();
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 4), PortData(keyboard, 6));
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 6));
        Assert.False(typer.IsTyping);
    }

    [Fact]
    public void TypeKeys_IgnoresInvalidKeyCodes()
    {
        var keyboard = new KeyboardMatrix();
        keyboard.Reset();
        var typer = new KeyboardAutoTyper(keyboard);
        typer.TypeKeys([0, 0x100, KeyQ]);

        Assert.Equal(1, typer.PendingKeyCount);
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 7), PortData(keyboard, 2));
    }

    [Fact]
    public void Cancel_ReleasesTheHeldKeyAndDropsPendingKeys()
    {
        var keyboard = new KeyboardMatrix();
        keyboard.Reset();
        var typer = new KeyboardAutoTyper(keyboard);
        typer.TypeKeys([KeyQ, KeySpace]);
        typer.AdvanceFrame();
        Assert.Equal(0xFF & ~(1 << 7), PortData(keyboard, 2));

        typer.Cancel();
        Assert.Equal(0xFF, PortData(keyboard, 2));
        Assert.False(typer.IsTyping);

        // the pending space is gone: further frames keep everything released
        for (var i = 0; i < 10; i++)
        {
            typer.AdvanceFrame();
        }

        Assert.Equal(0xFF, PortData(keyboard, 6));
    }

    [Fact]
    public void Machine_Reset_CancelsTheAutoTyping()
    {
        var machine = new Mz1500Machine();
        machine.AutoKey.TypeKeys([KeyQ, KeySpace]);
        machine.AutoKey.AdvanceFrame();
        Assert.True(machine.AutoKey.IsTyping);

        machine.Reset();
        Assert.False(machine.AutoKey.IsTyping);
    }

    [Fact]
    public void TypeKeys_SupportsInitialDelayAndCustomHoldFrames()
    {
        var keyboard = new KeyboardMatrix();
        keyboard.Reset();
        var typer = new KeyboardAutoTyper(keyboard);
        typer.TypeKeys([KeyQ], delayFrames: 2, pressFrames: 5);

        // Wait 2 delay frames
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 2));
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 2));

        // Held for 5 frames
        for (var i = 0; i < 5; i++)
        {
            typer.AdvanceFrame();
            Assert.Equal(0xFF & ~(1 << 7), PortData(keyboard, 2));
        }

        // Released on 6th frame after press started
        typer.AdvanceFrame();
        Assert.Equal(0xFF, PortData(keyboard, 2));
        Assert.False(typer.IsTyping);
    }
}