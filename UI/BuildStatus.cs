using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BimyRevit.Services;

namespace BimyRevit.UI;

/// <summary>
/// "This is happening" for the part of a pull that runs on Revit's own thread:
/// creating the project, building it, saving it and opening it. That is about
/// 25 seconds for a two-storey house, during which Revit paints nothing (its
/// thread is ours) and soon turns "Not Responding": with no window, a pull
/// looked exactly like a hang.
///
/// <see cref="ProgressWindow"/> cannot help there: it keeps itself alive by
/// pumping the dispatcher of the thread it runs on, which is the thread doing
/// the build. This window lives on a thread of its own instead, so it keeps
/// painting whatever Revit's thread is doing. It has no owner on purpose —
/// an owner on another thread would tie the two threads' input together, and
/// Revit's is not listening — so it is a top-most tool window, centred on
/// Revit and never activated.
///
/// Presentation only: a failure to show it is logged and the pull goes on.
/// </summary>
internal sealed class BuildStatus : IDisposable
{
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread? _thread;
    private Dispatcher? _dispatcher;
    private Window? _window;
    private TextBlock? _text;
    private int _disposed;

    private BuildStatus() { }

    /// <summary>Show the window with <paramref name="text"/>; never throws.</summary>
    public static BuildStatus Show(IntPtr revitMainWindow, string title, string text)
    {
        var status = new BuildStatus();
        try
        {
            status._thread = new Thread(() => status.Run(revitMainWindow, title, text))
            {
                IsBackground = true,
                Name = "BIMy build status",
            };
            status._thread.SetApartmentState(ApartmentState.STA);
            status._thread.Start();
            // Long enough for the window to exist, so the first report lands.
            status._ready.Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not show the build status window: {ex.Message}");
        }
        return status;
    }

    /// <summary>Replace the line of text; safe from any thread, and after Dispose.</summary>
    public void Report(string text)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _dispatcher?.BeginInvoke(() => { if (_text is not null) _text.Text = text; });
        }
        catch { /* the window is going away */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            var d = _dispatcher;
            if (d is not null && !d.HasShutdownStarted)
            {
                d.Invoke(() => _window?.Close());
                d.InvokeShutdown();
            }
            _thread?.Join(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Log.Warn($"Build status window did not close cleanly: {ex.Message}");
        }
    }

    private void Run(IntPtr revit, string title, string text)
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _text = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12),
            };
            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(_text);
            panel.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Height = 6,
                Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x7A, 0xE5)),
            });

            _window = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                Content = panel,
                // Off-screen until it knows its size; then centred on Revit.
                Left = -32000,
                Top = -32000,
            };
            // Not dismissable while the work runs: it would only hide that it does.
            _window.Closing += (_, e) => { if (Volatile.Read(ref _disposed) == 0) e.Cancel = true; };
            _window.ContentRendered += (_, _) =>
            {
                CentreOn(new WindowInteropHelper(_window).Handle, revit);
                _ready.Set();
            };
            _window.Show();
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            Log.Warn($"Build status window failed: {ex.Message}");
        }
        finally
        {
            _ready.Set();
        }
    }

    private static void CentreOn(IntPtr window, IntPtr revit)
    {
        if (window == IntPtr.Zero || !GetWindowRect(window, out var me)) return;
        RECT over;
        if (revit == IntPtr.Zero || !GetWindowRect(revit, out over))
        {
            over = new RECT { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
        }
        var w = me.Right - me.Left;
        var h = me.Bottom - me.Top;
        var x = over.Left + (over.Right - over.Left - w) / 2;
        var y = over.Top + (over.Bottom - over.Top - h) / 2;
        SetWindowPos(window, new IntPtr(-1) /* HWND_TOPMOST */, x, y, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
