using System.IO;
using System.Windows;

namespace Qinglan;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--worker") return DecoderWorker.Run();
        if (args.FirstOrDefault() == "--preview-worker") return NativePreviewDecoder.Run();
        if (args.FirstOrDefault() == "--animation-worker") return AnimationWorker.Run();
        if (args.Length >= 2 && args[0] == "--thumbnail-test") return ThumbnailTests.Run(args[1]).GetAwaiter().GetResult();
        if (args.Length >= 3 && args[0] == "--benchmark-thumbnails") return ThumbnailTests.Benchmark(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--make-memory-samples") return MemoryTests.MakeSamples(args[1]);
        if (args.Length >= 3 && args[0] == "--memory-test") return MemoryTests.Run(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--animation-test") return AnimationTests.Run(args[1]).GetAwaiter().GetResult();
        if (args.Length >= 3 && args[0] == "--animation-compat") return AnimationTests.Compatibility(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--make-animation-samples") return AnimationTests.MakeSamples(args[1]);
        if (args.Length >= 2 && args[0] == "--layout-test") return LayoutTests.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--presentation-test") return PresentationTests.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--association-test") return AssociationTests.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--library-test") return LibraryTests.Run(args[1]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--preview-test") return PreviewTests.Run(args[1]).GetAwaiter().GetResult();
        if (args.Length >= 3 && args[0] == "--benchmark-preview") return PreviewTests.Benchmark(args[1], args[2]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--self-test") return SelfTest.Run(args[1]).GetAwaiter().GetResult();
        if (args.Length >= 2 && args[0] == "--make-samples") return SelfTest.MakeSamples(args[1]);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            try { File.AppendAllText(Path.Combine(AppPaths.Root, "error.log"), $"{DateTime.Now:O} {e.Exception}\n"); } catch { }
            MessageBox.Show("这次操作没有完成。你可以换一张图片或重新打开文件夹。\n\n" + e.Exception.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information);
            e.Handled = true;
        };
        string? initial;
        try { initial = StartupArguments.InitialPath(args); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); return 1; }
        _ = Task.Run(ArchiveLibrary.CleanupStaleSessions);
        SingleInstanceHost? instanceHost = null;
        if (!StartupArguments.ForceNewWindow(args) && UserSettings.Load().SingleInstance)
        {
            string pipe = SingleInstanceHost.PipeNameFor(AppPaths.Root);
            instanceHost = SingleInstanceHost.TryAcquirePrimary(pipe);
            if (instanceHost == null && SingleInstanceHost.TryForward(pipe, initial)) return 0;
        }
        try
        {
            app.Run(new MainWindow(initial, instanceHost));
            return 0;
        }
        finally { instanceHost?.Dispose(); }
    }
}
