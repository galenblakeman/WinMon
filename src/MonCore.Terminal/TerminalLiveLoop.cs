using Spectre.Console;
using Spectre.Console.Rendering;

namespace MonCore.Terminal;

/// <summary>Owns alternate-screen rendering, resize checks, bounded input drains and restoration.</summary>
public static class TerminalLiveLoop
{
    public static void Run(IAnsiConsole console, IRenderable initial, CancellationToken cancellationToken,
        Func<bool> isComplete, Func<(int Width, int Height), bool> beforeInput,
        Func<ConsoleKeyInfo?, (int Width, int Height), bool> onKey, Func<bool> afterInput,
        Func<(int Width, int Height), IRenderable> render, int keyBatchLimit = 32)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(isComplete);
        ArgumentNullException.ThrowIfNull(beforeInput);
        ArgumentNullException.ThrowIfNull(onKey);
        ArgumentNullException.ThrowIfNull(afterInput);
        ArgumentNullException.ThrowIfNull(render);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keyBatchLimit);
        console.AlternateScreen(() => console.Live(initial)
            .AutoClear(true).Overflow(VerticalOverflow.Crop).Cropping(VerticalOverflowCropping.Bottom)
            .Start(context =>
            {
                var size = (Width: 0, Height: 0);
                var dirty = true;
                while (!cancellationToken.IsCancellationRequested && !isComplete())
                {
                    if (beforeInput(size)) dirty = true;
                    if (cancellationToken.IsCancellationRequested) break;
                    var currentSize = (console.Profile.Width, console.Profile.Height);
                    if (size != currentSize)
                    {
                        size = currentSize;
                        dirty = true;
                    }

                    for (var i = 0; i < keyBatchLimit && !cancellationToken.IsCancellationRequested && !isComplete(); i++)
                    {
                        if (!console.Input.IsKeyAvailable() || cancellationToken.IsCancellationRequested) break;
                        var key = console.Input.ReadKey(true);
                        if (cancellationToken.IsCancellationRequested) break;
                        if (onKey(key, size)) dirty = true;
                    }

                    if (cancellationToken.IsCancellationRequested) break;
                    if (afterInput()) dirty = true;
                    if (isComplete() || cancellationToken.IsCancellationRequested) break;
                    if (dirty)
                    {
                        context.UpdateTarget(render(size));
                        dirty = false;
                    }

                    cancellationToken.WaitHandle.WaitOne(50);
                }
            }));
    }
}
