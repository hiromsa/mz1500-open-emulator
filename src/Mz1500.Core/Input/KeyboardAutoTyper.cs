namespace Mz1500.Core.Input;

/// <summary>
/// Types a sequence of keys into the keyboard matrix at frame granularity,
/// as if a user pressed them: every key is held for a few frames and released
/// before the next key goes down. Used by the "press a key when a quick disk
/// is inserted" automation (the emulator inserts a disk and answers the
/// program's key prompt automatically).
/// </summary>
public sealed class KeyboardAutoTyper
{
    /// <summary>Frames a key stays pressed before it is released (about 50 ms).</summary>
    public const int PressFrames = 3;

    /// <summary>Frames between releasing a key and pressing the next one (about 33 ms).</summary>
    public const int ReleaseFrames = 2;

    private readonly KeyboardMatrix keyboard;
    private readonly Queue<int> pendingKeys = new();
    private int pressedKey; // virtual key code of the currently held key (0 = none)
    private int activePressFrames = PressFrames;
    private int framesUntilRelease;
    private int framesUntilNextPress;
    private Action? onSequenceStart;

    public KeyboardAutoTyper(KeyboardMatrix keyboard) => this.keyboard = keyboard;

    /// <summary>Number of keys not yet typed (including the one being held).</summary>
    public int PendingKeyCount => pendingKeys.Count + (pressedKey != 0 ? 1 : 0);

    /// <summary>True while a key sequence is being typed.</summary>
    public bool IsTyping => PendingKeyCount > 0;

    /// <summary>Starts typing the given virtual keys (cancels any running sequence).</summary>
    public void TypeKeys(
        IEnumerable<int> virtualKeys,
        int delayFrames = 0,
        int pressFrames = PressFrames,
        Action? onSequenceStart = null)
    {
        Cancel();
        framesUntilNextPress = Math.Max(0, delayFrames);
        activePressFrames = Math.Max(1, pressFrames);
        this.onSequenceStart = onSequenceStart;
        foreach (var key in virtualKeys)
        {
            if (key > 0 && key < 256)
            {
                pendingKeys.Enqueue(key);
            }
        }
    }

    /// <summary>Stops typing and releases the currently held key.</summary>
    public void Cancel()
    {
        pendingKeys.Clear();
        onSequenceStart = null;
        framesUntilNextPress = 0;
        framesUntilRelease = 0;
        if (pressedKey != 0)
        {
            keyboard.SetKey(pressedKey, false);
            pressedKey = 0;
        }
    }

    /// <summary>Advances the typing state by one emulation frame (call once per RunFrame).</summary>
    public void AdvanceFrame()
    {
        if (pressedKey != 0)
        {
            if (--framesUntilRelease <= 0)
            {
                keyboard.SetKey(pressedKey, false);
                pressedKey = 0;
                framesUntilNextPress = ReleaseFrames;
            }

            return;
        }

        if (framesUntilNextPress > 0)
        {
            framesUntilNextPress--;
            return;
        }

        if (pendingKeys.Count > 0)
        {
            var startCallback = onSequenceStart;
            onSequenceStart = null;
            startCallback?.Invoke();
            pressedKey = pendingKeys.Dequeue();
            keyboard.SetKey(pressedKey, true);
            framesUntilRelease = activePressFrames;
        }
    }

    private const int MaxSerializedKeys = 64;

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(pressedKey);
        writer.Write(framesUntilRelease);
        writer.Write(framesUntilNextPress);
        var count = Math.Min(pendingKeys.Count, MaxSerializedKeys);
        writer.Write(count);
        var index = 0;
        foreach (var key in pendingKeys)
        {
            if (index >= MaxSerializedKeys)
            {
                break;
            }

            writer.Write(key);
            index++;
        }

        for (; index < MaxSerializedKeys; index++)
        {
            writer.Write(0);
        }
    }

    internal void LoadState(BinaryReader reader)
    {
        pressedKey = reader.ReadInt32();
        framesUntilRelease = reader.ReadInt32();
        framesUntilNextPress = reader.ReadInt32();
        var count = Math.Clamp(reader.ReadInt32(), 0, MaxSerializedKeys);
        pendingKeys.Clear();
        for (var i = 0; i < MaxSerializedKeys; i++)
        {
            var key = reader.ReadInt32();
            if (i < count)
            {
                pendingKeys.Enqueue(key);
            }
        }
    }
}