using Mz1500.Core.Memory;

namespace Mz1500.Core.Tests;

public class RamFileBoardTests
{
    [Fact]
    public void WriteAndRead_AutoIncrementsAcrossAll64Kb()
    {
        byte regB = 0;
        var board = new RamFileBoard(() => regB);

        // Set counter to $12FE (B=$12, data=$FE) and write across $12FF->$1300 wrap.
        regB = 0x12;
        board.WritePort(0xEB, 0xFE);
        Assert.Equal((ushort)0x12FE, board.AddressCounter);

        board.WritePort(0xEA, 0xAA);
        board.WritePort(0xEA, 0xBB);
        board.WritePort(0xEA, 0xCC);
        Assert.Equal((ushort)0x1301, board.AddressCounter);

        // Wrap past $FFFF -> $0000 cleanly.
        regB = 0xFF;
        board.WritePort(0xEB, 0xFF);
        board.WritePort(0xEA, 0x5A);
        Assert.Equal((ushort)0x0000, board.AddressCounter);

        // Seek back to $12FE and read back sequentially.
        regB = 0x12;
        board.WritePort(0xEB, 0xFE);
        Assert.Equal(0xAA, board.ReadPort(0xEA));
        Assert.Equal(0xBB, board.ReadPort(0xEA));
        Assert.Equal(0xCC, board.ReadPort(0xEA));
        Assert.Equal(0xFF, board.ReadPort(0xEB));

        regB = 0xFF;
        board.WritePort(0xEB, 0xFF);
        Assert.Equal(0x5A, board.ReadPort(0xEA));
    }

    [Fact]
    public void DisabledBoard_ActsAsOpenBusWithoutModifyingMemory()
    {
        byte regB = 0;
        var board = new RamFileBoard(() => regB);
        board.WritePort(0xEB, 0x00);
        board.WritePort(0xEA, 0x42);
        Assert.Equal((ushort)0x0001, board.AddressCounter);

        board.Enabled = false;
        Assert.False(board.HandlesPort(0xEA));
        Assert.False(board.HandlesPort(0xEB));
        Assert.Equal((byte)0xFF, board.ReadPort(0xEA));
        Assert.Equal((byte)0xFF, board.ReadPort(0xEB));

        regB = 0x55;
        board.WritePort(0xEB, 0xAA);
        board.WritePort(0xEA, 0x99);
        Assert.Equal((ushort)0x0001, board.AddressCounter);
        Assert.Equal((byte)0x42, board.Memory[0]);

        board.Enabled = true;
        board.WritePort(0xEB, 0x00);
        regB = 0x00;
        board.WritePort(0xEB, 0x00);
        Assert.Equal((byte)0x42, board.ReadPort(0xEA));
    }
}
