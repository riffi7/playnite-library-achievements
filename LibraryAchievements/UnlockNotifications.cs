using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LibraryAchievements
{
    public static class UnlockNotifications
    {
        static readonly Dictionary<string, CancellationTokenSource> sessions = new Dictionary<string, CancellationTokenSource>();
        static readonly Queue<string[]> pending = new Queue<string[]>();
        static Window popup;

        public static void Start(string id, string title, string module, object api, object game, string[] files)
        {
            lock (sessions)
            {
                Stop(id);
                var source = new CancellationTokenSource();
                sessions[id] = source;
                Task.Run(() => Watch(id, title, module, api, game, files, source));
            }
        }

        public static void Stop(string id)
        {
            lock (sessions)
            {
                CancellationTokenSource previous;
                if (sessions.TryGetValue(id, out previous))
                {
                    sessions.Remove(id);
                    previous.Cancel();
                }
            }
        }

        static async Task Watch(string id, string title, string module, object api, object game,
            string[] files, CancellationTokenSource source)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime[] previous = null;
            try
            {
                while (!source.IsCancellationRequested)
                {
                    try
                    {
                        var current = files.Select(File.GetLastWriteTimeUtc).ToArray();
                        if (previous == null || !previous.SequenceEqual(current))
                        {
                            // A missing file on launch is a valid empty baseline for a first-ever unlock.
                            bool any = files.Any(File.Exists);
                            if (any || previous == null)
                            {
                                var state = InitialSessionState.CreateDefault();
                                state.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
                                using (var ps = PowerShell.Create(state))
                                {
                                    ps.AddScript(@"param($module,$game,$api)
                                        $ErrorActionPreference = 'Stop'
                                        $global:PlayniteApi = $api
                                        Import-Module -Name $module -DisableNameChecking
                                        $record = Sync-GameRecord $game -ReadOnly
                                        $record.rows | Where-Object Achieved").AddArgument(module).AddArgument(game).AddArgument(api);
                                    foreach (var row in ps.Invoke())
                                    {
                                        string key = Convert.ToString(row.Properties["name"].Value);
                                        if (seen.Add(key) && previous != null && !source.IsCancellationRequested)
                                            Show(title, Convert.ToString(row.Properties["displayName"].Value));
                                    }
                                }
                            }
                            previous = current;
                        }
                    }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Achievement notification read: " + ex.Message); }
                    await Task.Delay(900, source.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (sessions)
                {
                    CancellationTokenSource active;
                    if (sessions.TryGetValue(id, out active) && active == source) sessions.Remove(id);
                    source.Dispose();
                }
            }
        }

        public static void Show(string game, string name)
        {
            var application = Application.Current;
            if (application == null || application.Dispatcher.HasShutdownStarted) return;
            application.Dispatcher.BeginInvoke(new Action(delegate {
                pending.Enqueue(new[] { game, name });
                ShowNext();
            }));
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr order, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RectPixels rect);
        [StructLayout(LayoutKind.Sequential)] struct RectPixels { public int Left, Top, Right, Bottom; }

        static TextBlock Label(string value, double size, Brush color)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };
        }

        static void ShowNext()
        {
            if (popup != null || pending.Count == 0) return;
            var entry = pending.Dequeue();
            var area = System.Windows.Forms.Screen.FromHandle(GetForegroundWindow()).WorkingArea;
            var panel = new StackPanel();
            panel.Children.Add(Label("Achievement unlocked", 13, Brushes.LightSkyBlue));
            var name = Label(entry[1], 17, Brushes.White);
            name.FontWeight = FontWeights.SemiBold;
            panel.Children.Add(name);
            panel.Children.Add(Label(entry[0], 13, Brushes.LightGray));
            var window = new Window {
                Title = "Achievement unlocked", Width = 320, SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false,
                Topmost = true, ShowInTaskbar = false, Focusable = false, AllowsTransparency = true,
                Background = Brushes.Transparent, Content = new Border {
                    Background = new SolidColorBrush(Color.FromRgb(24,33,44)), BorderBrush = Brushes.DeepSkyBlue,
                    BorderThickness = new Thickness(3,0,0,0), Padding = new Thickness(15,10,15,10), Child = panel
                }
            };
            popup = window;
            window.SourceInitialized += delegate {
                var hwnd = new WindowInteropHelper(window).Handle;
                const int style = -20, noActivate = 0x08000000, transparent = 0x20, toolWindow = 0x80;
                SetWindowLong(hwnd, style, GetWindowLong(hwnd,style) | noActivate | transparent | toolWindow);
            };
            window.Loaded += delegate {
                var hwnd = new WindowInteropHelper(window).Handle;
                RectPixels rect;
                if (GetWindowRect(hwnd,out rect))
                    SetWindowPos(hwnd, new IntPtr(-1), area.Right - (rect.Right-rect.Left) - 16,
                        area.Bottom - (rect.Bottom-rect.Top) - 16, 0, 0, 0x11);
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += delegate { window.Close(); };
            window.Closed += delegate { timer.Stop(); popup = null; ShowNext(); };
            window.Show();
            timer.Start();
        }
    }
}

