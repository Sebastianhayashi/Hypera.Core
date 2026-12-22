using System.Diagnostics;
using Hypera.Rendering;
using Hypera.Runtime;
using SkiaSharp;
using Xunit;

namespace Hypera.Tests.Runtime;

[CollectionDefinition(nameof(ProcessMemory), DisableParallelization = true)]
public sealed class ProcessMemory;

/// <summary>What an engine gives back when it ends, measured on the whole process, so nothing runs beside it.</summary>
[Collection(nameof(ProcessMemory))]
public sealed class EngineLifetimeTests
{
    private const string Game = """
        @SYSTEM_TITLE
        GCREATE 0, 64, 64
        GCLEAR 0, 0xFF336699
        CBGSETG 0, 0, 0, 1
        PRINTL こんにちは、世界。The quick brown fox jumps over the lazy dog.
        INPUT
        """;

    private static EmueraEngine Start()
    {
        var vfs = new MemoryTestVfs();
        vfs.AddFile("ERB/SYSTEM.ERB", Game);
        EmueraEngine engine = EmueraEngine.LoadFromVfs(vfs, new HyperaGameLoadOptions { AutoStartSystemFlow = true });
        engine.Step();
        Assert.Equal(EngineStepStatus.WaitingInput, engine.Status);
        return engine;
    }

    private static void Render(SkiaFrameCompositor compositor, EmueraEngine engine, ConsoleScene scene, SKBitmap bitmap)
    {
        using var canvas = new SKCanvas(bitmap);
        compositor.RenderScene(canvas, bitmap.Width, bitmap.Height, scene, engine.Graphics, engine.Sprites);
    }

    [Fact]
    public void DisposedEngines_KeepNoNativeMemory()
    {
        // Held until the end, so that no finalizer frees what Dispose left behind.
        var ended = new List<EmueraEngine>();
        using var bitmap = new SKBitmap(320, 200);

        long RunRound()
        {
            for (int i = 0; i < 20; i++)
            {
                EmueraEngine engine = Start();
                using (var compositor = new SkiaFrameCompositor(engine.Fonts, engine.Glyphs))
                {
                    Render(compositor, engine, engine.ConsoleBuffer.CaptureScene(), bitmap);
                }

                engine.Dispose();
                ended.Add(engine);
            }

            // Returns the managed heap's free pages, which would hide the native memory in the noise.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            using Process process = Process.GetCurrentProcess();
            return process.PrivateMemorySize64;
        }

        RunRound();
        long first = RunRound();
        long second = RunRound();

        // With the copy of one CJK font kept by each engine, a round adds more than 150 MB.
        Assert.InRange(second - first, long.MinValue, 60L * 1024 * 1024);
        GC.KeepAlive(ended);
    }

    [Fact]
    public async Task HostThatDrawsWhileTheEngineEnds_FinishesItsFrameAndThenDrawsNothing()
    {
        for (int round = 0; round < 20; round++)
        {
            EmueraEngine engine = Start();
            using var compositor = new SkiaFrameCompositor(engine.Fonts, engine.Glyphs);
            using var bitmap = new SKBitmap(320, 200);
            ConsoleScene scene = engine.ConsoleBuffer.CaptureScene();
            using var drawing = new ManualResetEventSlim();
            using var ended = new ManualResetEventSlim();

            Task host = Task.Run(() =>
            {
                while (!ended.IsSet)
                {
                    Render(compositor, engine, scene, bitmap);
                    drawing.Set();
                }
            });

            drawing.Wait();
            engine.Dispose();
            ended.Set();
            await host;

            foreach (ConsoleScene late in new[] { scene, engine.ConsoleBuffer.CaptureScene() })
            {
                Render(compositor, engine, late, bitmap);
                Assert.All(bitmap.Pixels, pixel => Assert.Equal(SKColors.Black, pixel));
            }
        }
    }
}
