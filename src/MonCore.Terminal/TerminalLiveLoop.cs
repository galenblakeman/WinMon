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
                    var currentSize = (console.Profile.Width, console.Profile.Height);
                    if (size != currentSize)
                    {
                        size = currentSize;
                        dirty = true;
                    }

                    for (var i = 0; i < keyBatchLimit && !isComplete() && console.Input.IsKeyAvailable(); i++)
                        if (onKey(console.Input.ReadKey(true), size)) dirty = true;

                    if (afterInput()) dirty = true;
                    if (isComplete()) break;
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
