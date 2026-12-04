namespace Mz1500.Core.Sound;

/// <summary>
/// Monitor switch of a single DCSG channel (sound debugging). If any channel
/// of any DCSG chip is soloed, only the soloed channels are audible.
/// </summary>
public enum DcsgChannelSwitch
{
    On = 0,
    Solo = 1,
    Mute = 2,
}