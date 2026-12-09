using System.Diagnostics;
using Mz1500.Core.Machine;
using Mz1500.Core.State;

namespace Mz1500.Gui;

/// <summary>
/// Drives the machine on a dedicated thread at the native frame rate
/// (about 59.94 fps), paced with a stopwatch. The UI polls
/// <see cref="FrameVersion"/> to pick up finished frames and can submit
/// actions that run on the emulation thread between frames (media inserts,
/// resets), keeping all machine state accesses single threaded.
/// </summary>
public sealed class EmulatorRunner : IDisposable
{
    private const int AudioLeadFrames = 4;

    private readonly object gate = new();
    private Thread thread;
    private readonly Stopwatch stopwatch = new();
    private readonly Queue<Action> pendingActions = new();
    private volatile bool running;
    private volatile bool disposed;
    private volatile bool paused;
    private double nextFrameTime;

    /// <summary>The emulated machine. Access from the UI thread only through <see cref="Post"/>.</summary>
    public Mz1500Machine Machine { get; }

    /// <summary>Rolling snapshot history supporting rewind and step-forward.</summary>
    public RewindHistory Rewind { get; } = new();

    /// <summary>Incremented after every completed frame; polled by the UI.</summary>
    public long FrameVersion { get; private set; }

    /// <summary>
    /// Raised on the emulation thread right after a machine frame has been
    /// executed (inside the machine lock): subscribers may read the frame
    /// buffer and palette of the machine, but must return quickly.
    /// Used e.g. by the video recording to capture every rendered frame.
    /// </summary>
    public event Action? FrameExecuted;

    /// <summary>Frames executed per second (rolling average), for the status bar.</summary>
    public double FramesPerSecond { get; private set; }

    public EmulatorRunner(Mz1500Machine machine)
    {
        Machine = machine;
        thread = new Thread(RunLoop)
        {
            Name = "MZ-1500 emulation",
            IsBackground = true,
        };
    }

    public bool IsRunning => running;

    /// <summary>Freezes frame execution; queued actions (reset, media) still run.</summary>
    public bool Paused
    {
        get => paused;
        set => paused = value;
    }

    /// <summary>Optional predicate checked per frame; when true, runs without frame-rate sleep (e.g. fast tape load).</summary>
    public Func<bool>? FastForwardCondition { get; set; }

    /// <summary>
    /// Optional callback executed on the emulation thread immediately before each
    /// machine frame runs; receives the monotonic frame index.
    /// </summary>
    public Action<long>? BeforeFrame { get; set; }

    /// <summary>Starts the emulation thread.</summary>
    public void Start()
    {
        if (running || disposed)
        {
            return;
        }

        running = true;
        stopwatch.Start();
        ResetAudioLead();
        if (thread.ThreadState is System.Threading.ThreadState.Stopped or System.Threading.ThreadState.Aborted)
        {
            // a thread cannot be restarted after it ran to completion:
            // create a fresh one (Start → Pause/Stop → Start)
            thread = new Thread(RunLoop)
            {
                Name = "MZ-1500 emulation",
                IsBackground = true,
            };
        }

        thread.Start();
    }

    /// <summary>
    /// Positions the frame pacer a few frames ahead of wall-clock time so the
    /// audio ring buffer maintains a small cushion and avoids WaveOut startup underruns.
    /// </summary>
    public void ResetAudioLead()
    {
        nextFrameTime = stopwatch.Elapsed.TotalSeconds - AudioLeadFrames * (1.0 / HardwareConstants.FramesPerSecond);
    }

    /// <summary>Stops the emulation thread.</summary>
    public void Pause()
    {
        running = false;
        if ((thread.ThreadState & System.Threading.ThreadState.Unstarted) == 0)
        {
            thread.Join(TimeSpan.FromMilliseconds(500));
        }
    }

    /// <summary>Queues an action to run on the emulation thread between frames.</summary>
    public void Post(Action action)
    {
        lock (gate)
        {
            pendingActions.Enqueue(action);
        }
    }

    /// <summary>Runs an action on the emulation thread and waits for it.</summary>
    public void Invoke(Action action)
    {
        if (!running || Thread.CurrentThread == thread)
        {
            // no emulation thread: safe to run directly
            action();
            return;
        }

        var done = new ManualResetEventSlim();
        Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// Captures the current frame if needed and steps one snapshot backward in rewind history.
    /// Must be called cleanly via the emulation thread synchronization.
    /// </summary>
    public bool RewindStepBackward()
    {
        var moved = false;
        Invoke(() =>
        {
            Rewind.CaptureBeforeRewind(Machine);
            moved = Rewind.StepBackward(Machine);
            if (moved)
            {
                FrameVersion++;
            }
        });
        return moved;
    }

    /// <summary>Steps one snapshot forward in rewind history (undoing an over-rewind).</summary>
    public bool RewindStepForward()
    {
        var moved = false;
        Invoke(() =>
        {
            moved = Rewind.StepForward(Machine);
            if (moved)
            {
                FrameVersion++;
            }
        });
        return moved;
    }

    /// <summary>Executes one single Z80 instruction while paused and refreshes UI frame counter.</summary>
    public void StepInstruction() => Invoke(() =>
    {
        paused = true;
        Machine.StepInstruction();
        FrameVersion++;
    });

    /// <summary>Executes one scanline while paused and refreshes UI frame counter.</summary>
    public void StepScanline() => Invoke(() =>
    {
        paused = true;
        Machine.StepScanline();
        FrameVersion++;
    });

    /// <summary>Executes one full frame while paused and refreshes rewind/UI state.</summary>
    public void StepFrame() => Invoke(() =>
    {
        paused = true;
        Machine.Debugger.PrepareResume(Machine.Cpu.Registers.PC);
        Machine.RunFrame();
        if (!Machine.Debugger.DidBreak)
        {
            Rewind.OnFrameExecuted(Machine);
        }

        FrameVersion++;
    });

    /// <summary>Marks that machine state (e.g. loaded snapshot) changed so the UI refreshes immediately.</summary>
    public void NotifyStateRestored() => FrameVersion++;

    public void Dispose()
    {
        disposed = true;
        Pause();
    }

    private void RunLoop()
    {
        var framePeriod = 1.0 / HardwareConstants.FramesPerSecond;
        var fpsWindowStart = stopwatch.Elapsed.TotalSeconds;
        var fpsWindowFrames = 0;

        while (running && !disposed)
        {
            ProcessPendingActions();

            if (paused)
            {
                // hold the emulation but keep processing queued actions
                Thread.Sleep(10);
                continue;
            }

            var fastForward = FastForwardCondition?.Invoke() == true;
            var now = stopwatch.Elapsed.TotalSeconds;
            if (!fastForward && now < nextFrameTime)
            {
                var sleep = (int)((nextFrameTime - now) * 1000) - 1;
                if (sleep > 0)
                {
                    Thread.Sleep(sleep);
                }

                continue;
            }

            var batchCount = 0;
            lock (gate)
            {
                BeforeFrame?.Invoke(FrameVersion);
                if (fastForward)
                {
                    Machine.Sound.SuppressSynthesis = true;
                    try
                    {
                        var batchStart = stopwatch.Elapsed.TotalSeconds;
                        var startTapePos = Machine.DataRecorder.TapePosition;
                        var tapeWasActive = Machine.DataRecorder.IsRemote && Machine.DataRecorder.IsPlaying;
                        do
                        {
                            Machine.RunFrame();
                            batchCount++;
                            if (Machine.Debugger.DidBreak)
                            {
                                paused = true;
                                break;
                            }
                        }
                        while (batchCount < 64 &&
                               running && !disposed && !paused &&
                               stopwatch.Elapsed.TotalSeconds - batchStart < 0.015 &&
                               FastForwardCondition?.Invoke() == true);

                        var batchDuration = Math.Clamp(stopwatch.Elapsed.TotalSeconds - batchStart, 0.002, 0.030);
                        var endTapePos = Machine.DataRecorder.TapePosition;
                        if (tapeWasActive &&
                            Machine.TapeAudio.LeftGain > 0.0 &&
                            !Machine.TapeAudio.IsMonitorMuted &&
                            endTapePos > startTapePos)
                        {
                            var pairs = (int)Math.Round(Machine.Sound.SampleRate * batchDuration);
                            var tapeGain = (float)Machine.TapeAudio.LeftGain;
                            Machine.Sound.PushTapeTurboMonitorAudio(
                                Machine.DataRecorder.WaveformSpan,
                                startTapePos,
                                endTapePos,
                                pairs,
                                tapeGain);
                            Machine.Sound.PushTurboRecordingFrameAudio(
                                Machine.DataRecorder.WaveformSpan,
                                startTapePos,
                                endTapePos,
                                tapeGain);
                        }
                        else
                        {
                            // Drop fast-forwarded audio samples so subsequent normal sounds (e.g. BEEP) play without buffer lag.
                            Machine.Sound.ClearOutputBuffer();
                            Machine.Sound.PushTurboRecordingFrameAudio(
                                ReadOnlySpan<byte>.Empty,
                                0,
                                0,
                                0f);
                        }
                    }
                    finally
                    {
                        Machine.Sound.SuppressSynthesis = false;
                    }
                }
                else
                {
                    Machine.RunFrame();
                    batchCount = 1;
                    if (Machine.Debugger.DidBreak)
                    {
                        paused = true;
                    }
                }

                if (!paused)
                {
                    Rewind.OnFrameExecuted(Machine);
                }
            }

            FrameExecuted?.Invoke();
            FrameVersion += batchCount;
            fpsWindowFrames += batchCount;
            var elapsed = stopwatch.Elapsed.TotalSeconds - fpsWindowStart;
            if (elapsed >= 0.5)
            {
                FramesPerSecond = fpsWindowFrames / elapsed;
                fpsWindowStart = stopwatch.Elapsed.TotalSeconds;
                fpsWindowFrames = 0;
            }

            nextFrameTime = fastForward ? stopwatch.Elapsed.TotalSeconds : nextFrameTime + framePeriod;
            if (nextFrameTime < now - 0.25)
            {
                // the emulation fell behind (paused debugger, heavy load):
                // resynchronize instead of fast forwarding
                nextFrameTime = now;
            }
        }
    }

    private void ProcessPendingActions()
    {
        while (true)
        {
            Action? action;
            lock (gate)
            {
                if (pendingActions.Count == 0)
                {
                    return;
                }

                action = pendingActions.Dequeue();
            }

            action();
        }
    }
}
