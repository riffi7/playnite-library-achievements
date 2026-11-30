using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Collections;
using System.Text.RegularExpressions;
using System.Windows.Markup;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Web.Script.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LibraryAchievements
{
    public sealed class AchievementPanel : StackPanel
    {
        static string module;
        static object api;
        static Type overview;
        static Type statisticsView;
        static DispatcherTimer statisticsDiscoveryTimer;
        int version;
        string progressFile;
        DateTime progressStamp;
        readonly DispatcherTimer progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        ScrollViewer animatedViewer;
        readonly System.Diagnostics.Stopwatch scrollClock = new System.Diagnostics.Stopwatch();
        double startOffset, targetOffset;
        readonly TextBox search = new TextBox();
        readonly Grid searchBox = new Grid { Margin = new Thickness(14, 8, 14, 8) };
        readonly TextBlock noMatches = new TextBlock { Text = "No matching achievements", Foreground = Brushes.WhiteSmoke,
            Margin = new Thickness(14, 6, 14, 15), Visibility = Visibility.Collapsed };
        AchievementRow[] allRows = new AchievementRow[0];
        readonly TextBlock status = new TextBlock { Foreground = Brushes.WhiteSmoke, FontSize = 14 };
        readonly ListBox list = new ListBox();
        readonly Border fill = new Border { Background = ColorBrush("#65C4EC"), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Border track = new Border { Height = 3, Background = ColorBrush("#334453") };
        double fraction;

        static SolidColorBrush ColorBrush(string value)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value);
            brush.Freeze();
            return brush;
        }

        public static void Install(Type overviewType, string modulePath, object playniteApi)
        {
            if (overview != null) return;
            overview = overviewType;
            module = modulePath;
            api = playniteApi;
            EventManager.RegisterClassHandler(overview, LoadedEvent, new RoutedEventHandler(OnOverviewLoaded));
            EventManager.RegisterClassHandler(overview, Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnOverviewWheel));
            Application.Current.Dispatcher.BeginInvoke(new Action(delegate {
                var window = Application.Current.MainWindow;
                if (window != null) Discover(window);
            }));
        }

        public static void InstallStatistics(Type statisticsType, string modulePath, object playniteApi)
        {
            if (statisticsView != null) return;
            statisticsView = statisticsType;
            module = modulePath;
            api = playniteApi;
            statisticsDiscoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            statisticsDiscoveryTimer.Tick += delegate {
                var window = Application.Current == null ? null : Application.Current.MainWindow;
                var view = window == null ? null : FindStatisticsView(window);
                if (view == null) return;
                statisticsDiscoveryTimer.Stop();
                statisticsDiscoveryTimer = null;
                view.Loaded += OnStatisticsLoaded;
                PopulateStatistics(view);
            };
            statisticsDiscoveryTimer.Start();
        }

        static FrameworkElement FindStatisticsView(DependencyObject node)
        {
            if (statisticsView.IsInstanceOfType(node)) return node as FrameworkElement;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var match = FindStatisticsView(VisualTreeHelper.GetChild(node, i));
                if (match != null) return match;
            }
            return null;
        }

        static void OnStatisticsLoaded(object sender, RoutedEventArgs e)
        {
            var view = sender as FrameworkElement;
            if (view != null) PopulateStatistics(view);
        }

        static async void PopulateStatistics(FrameworkElement view)
        {
            if (view == null || !view.IsLoaded) return;
            var expanders = Descendants<Expander>(view).ToArray();
            if (expanders.Length == 0) return;
            var wrap = expanders[0].Content as WrapPanel;
            if (wrap == null) wrap = Descendants<WrapPanel>(expanders[0]).FirstOrDefault();
            if (wrap == null) return;
            var cards = wrap.Children.OfType<GroupBox>().Where(item =>
                (item.Tag as string ?? "").StartsWith("LibraryAchievementsStatistics", StringComparison.Ordinal)).ToArray();
            if (cards.Length == 1 && string.Equals(cards[0].Tag as string, "LibraryAchievementsStatistics", StringComparison.Ordinal))
            {
                wrap.Children.Remove(cards[0]);
                cards = new GroupBox[0];
            }
            if (cards.Length == 0)
            {
                cards = CreateStatisticsCards();
                foreach (var item in cards) wrap.Children.Add(item);
            }
            foreach (var card in cards) card.IsEnabled = false;
            try
            {
                var data = await Task.Run(new Func<object>(ReadStatistics));
                if (!view.IsLoaded || !wrap.IsLoaded || cards.Any(card => card.Parent != wrap)) return;
                UpdateStatisticsCards(cards, data);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Achievement statistics failed: " + ex);
                UpdateStatisticsCards(cards, ex.Message);
            }
            finally
            {
                foreach (var card in cards) if (card.Parent == wrap) card.IsEnabled = true;
            }
        }

        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var match = child as T;
                if (match != null) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        static GroupBox[] CreateStatisticsCards()
        {
            var summary = new TextBlock { Foreground = ColorBrush("#E7EDF6"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8, 10, 10), FontSize = 13 };
            var perfect = new ItemsControl();
            var top = new ItemsControl();
            perfect.ItemTemplate = StatisticsTextTemplate();
            top.ItemTemplate = StatisticsTextTemplate();
            return new[] {
                CreateStatisticsBox("Library Achievements Overview", "LibraryAchievementsStatisticsOverview", 300, 190, summary),
                CreateStatisticsListBox("Perfect Games", "LibraryAchievementsStatisticsPerfect", 330, perfect),
                CreateStatisticsListBox("Closest to 100%", "LibraryAchievementsStatisticsTop", 390, top)
            };
        }

        static GroupBox CreateStatisticsBox(string header, string tag, double width, double height, UIElement content)
        {
            return new GroupBox {
                Tag = tag, Header = header, Margin = new Thickness(10), Width = width, MaxHeight = height,
                Foreground = ColorBrush("#FFFFFF"), Background = ColorBrush("#111827"), BorderBrush = ColorBrush("#34465C"),
                Content = content
            };
        }

        static GroupBox CreateStatisticsListBox(string header, string tag, double width, ItemsControl items)
        {
            var scroll = new ScrollViewer {
                Content = items, MaxHeight = 210, Margin = new Thickness(2, 4, 2, 4),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            return CreateStatisticsBox(header, tag, width, 260, scroll);
        }

        static DataTemplate StatisticsTextTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("."));
            text.SetValue(TextBlock.ForegroundProperty, ColorBrush("#B9D8EA"));
            text.SetValue(TextBlock.MarginProperty, new Thickness(8, 2, 8, 2));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            return new DataTemplate { VisualTree = text };
        }

        static object ReadStatistics()
        {
            var pathsProperty = api.GetType().GetProperty("Paths");
            var paths = pathsProperty.GetValue(api, null);
            var root = Convert.ToString(paths.GetType().GetProperty("ExtensionsDataPath").GetValue(paths, null));
            var file = Path.Combine(root, "LibraryAchievements_94e64071-d90d-4227-975a-967cccf5c311", "history.json");
            var serializer = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };
            var records = new Dictionary<string, StatsRecord>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(file))
            {
                var document = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                object rawGames;
                if (document != null && document.TryGetValue("games", out rawGames) && rawGames is IEnumerable)
                    foreach (var item in (IEnumerable)rawGames)
                    {
                        var game = item as Dictionary<string, object>;
                        if (game == null) continue;
                        object rawRows;
                        if (!game.TryGetValue("rows", out rawRows) || !(rawRows is IEnumerable)) continue;
                        string id = StringValue(game, "appId");
                        if (string.IsNullOrEmpty(id)) id = StringValue(game, "id");
                        var record = new StatsRecord { Title = StringValue(game, "title") };
                        foreach (var rowItem in (IEnumerable)rawRows)
                        {
                            var row = rowItem as Dictionary<string, object>;
                            if (row == null) continue;
                            string name = StringValue(row, "name");
                            if (string.IsNullOrEmpty(name)) continue;
                            record.Rows[name] = ReadAchievement(row);
                        }
                        if (record.Rows.Count > 0) records[id] = record;
                    }
            }

            int libraryGames = 0;
            int achievementGames = 0;
            int total = 0;
            int unlocked = 0;
            var progress = new List<PSObject>();
            var perfect = new List<string>();
            foreach (var game in GetLibraryGames())
            {
                libraryGames++;
                string appId = GetGameAppId(game, root);
                if (string.IsNullOrEmpty(appId)) continue;
                var cache = ReadCachedAchievements(appId) ?? ReadCatalogAchievements(appId);
                StatsRecord existing;
                if (!records.TryGetValue(appId, out existing))
                {
                    string gameId = GameProperty(game, "Id");
                    if (records.TryGetValue(gameId, out existing)) records.Remove(gameId);
                }
                if (cache != null)
                {
                    if (existing == null) existing = new StatsRecord();
                    if (string.IsNullOrWhiteSpace(existing.Title)) existing.Title = GameProperty(game, "Name");
                    foreach (var row in cache.Rows)
                    {
                        AchievementRecord previous;
                        if (existing.Rows.TryGetValue(row.Key, out previous)) row.Value.Achieved |= previous.Achieved;
                        existing.Rows[row.Key] = row.Value;
                    }
                    records[appId] = existing;
                }
                else if (existing != null)
                {
                    if (string.IsNullOrWhiteSpace(existing.Title)) existing.Title = GameProperty(game, "Name");
                    records[appId] = existing;
                }
            }

            foreach (var record in records.Values)
            {
                int rowCount = record.Rows.Count;
                int earned = record.Rows.Values.Count(row => row.Achieved);
                if (rowCount == 0) continue;
                achievementGames++;
                total += rowCount;
                unlocked += earned;
                double percent = Math.Round(100.0 * earned / rowCount, 1);
                if (earned == rowCount) perfect.Add(record.Title);
                var entry = new PSObject();
                entry.Properties.Add(new PSNoteProperty("title", record.Title));
                entry.Properties.Add(new PSNoteProperty("unlocked", earned));
                entry.Properties.Add(new PSNoteProperty("total", rowCount));
                entry.Properties.Add(new PSNoteProperty("percent", percent));
                progress.Add(entry);
            }
            var top = progress.OrderByDescending(item => Convert.ToDouble(item.Properties["percent"].Value))
                .ThenByDescending(item => Convert.ToInt32(item.Properties["unlocked"].Value)).Take(5).ToArray();
            double average = progress.Count == 0 ? 0 : Math.Round(progress.Average(item => Convert.ToDouble(item.Properties["percent"].Value)), 1);
            return CreateStatisticsObject(progress.Count, total, unlocked, average, perfect.OrderBy(name => name).ToArray(), top, libraryGames);
        }

        sealed class StatsRecord { public string Title = ""; public readonly Dictionary<string, AchievementRecord> Rows = new Dictionary<string, AchievementRecord>(StringComparer.OrdinalIgnoreCase); }
        sealed class AchievementRecord { public bool Achieved; }

        static AchievementRecord ReadAchievement(Dictionary<string, object> row)
        {
            object achieved;
            return new AchievementRecord { Achieved = row.TryGetValue("Achieved", out achieved) && Convert.ToBoolean(achieved) };
        }

        static string StringValue(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? Convert.ToString(value) : "";
        }

        static string GameProperty(object game, string name)
        {
            var property = game.GetType().GetProperty(name);
            return property == null ? "" : Convert.ToString(property.GetValue(game, null));
        }

        static IEnumerable GetLibraryGames()
        {
            var database = api.GetType().GetProperty("Database").GetValue(api, null);
            var games = database.GetType().GetProperty("Games").GetValue(database, null);
            return games as IEnumerable ?? new object[0];
        }

        static string GetGameAppId(object game, string extensionsPath)
        {
            string plugin = GameProperty(game, "PluginId");
            string id = plugin == "cb91dfc9-b977-43bf-8e70-55f46e410fab" ? GameProperty(game, "GameId") : "";
            string localId = GameProperty(game, "Id");
            var link = Path.Combine(extensionsPath, "LibraryAchievements_94e64071-d90d-4227-975a-967cccf5c311", localId + ".txt");
            if (File.Exists(link)) id = File.ReadAllText(link).Trim();
            if (id == "" || !Regex.IsMatch(id, "^[1-9][0-9]{0,9}$"))
            {
                string install = GameProperty(game, "InstallDirectory");
                string appIdFile = string.IsNullOrEmpty(install) ? "" : Path.Combine(install, "steam_appid.txt");
                if (File.Exists(appIdFile)) id = File.ReadAllText(appIdFile).Trim();
            }
            if (id == "" || !Regex.IsMatch(id, "^[1-9][0-9]{0,9}$"))
            {
                var linksProperty = game.GetType().GetProperty("Links");
                object links = linksProperty == null ? null : linksProperty.GetValue(game, null);
                var urls = links as IEnumerable;
                if (urls != null) foreach (var item in urls)
                {
                    string url = GameProperty(item, "Url");
                    var match = Regex.Match(url, @"^https?://store\.steampowered\.com/app/([1-9][0-9]{0,9})(?:/|$)");
                    if (match.Success) { id = match.Groups[1].Value; break; }
                }
            }
            return Regex.IsMatch(id ?? "", "^[1-9][0-9]{0,9}$") ? id : "";
        }

        static StatsRecord ReadCachedAchievements(string appId)
        {
            string steamRoot = null;
            try { using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) steamRoot = Convert.ToString(key == null ? null : key.GetValue("SteamPath")); } catch { }
            if (string.IsNullOrEmpty(steamRoot)) steamRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            string folder = Path.Combine(steamRoot, "appcache", "stats");
            string schemaFile = Path.Combine(folder, "UserGameStatsSchema_" + appId + ".bin");
            if (!File.Exists(schemaFile)) return null;
            var states = new List<string>();
            try { states.AddRange(Directory.GetFiles(folder, "UserGameStats_*_" + appId + ".bin")); } catch { }
            Dictionary<string, object> stateRoot = null;
            try
            {
                string active = null;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess"))
                    active = Convert.ToString(key == null ? null : key.GetValue("ActiveUser"));
                if (states.Count > 0)
                {
                    var stateFile = !string.IsNullOrEmpty(active) ? states.FirstOrDefault(path => Path.GetFileName(path).StartsWith("UserGameStats_" + active + "_", StringComparison.OrdinalIgnoreCase)) : null;
                    if (stateFile == null) stateFile = states.OrderByDescending(path => File.GetLastWriteTimeUtc(path)).First();
                    stateRoot = SteamCache.Read(stateFile);
                }
                var schemaRoot = SteamCache.Read(schemaFile);
                object rawApp;
                if (!schemaRoot.TryGetValue(appId, out rawApp)) return null;
                var app = rawApp as Dictionary<string, object>;
                object rawGroups;
                if (app == null || !app.TryGetValue("stats", out rawGroups)) return null;
                var groups = rawGroups as Dictionary<string, object>;
                if (groups == null) return null;
                object rawStates = null;
                if (stateRoot != null) stateRoot.TryGetValue("cache", out rawStates);
                var stateGroups = rawStates as Dictionary<string, object>;
                var record = new StatsRecord();
                foreach (var groupPair in groups)
                {
                    var group = groupPair.Value as Dictionary<string, object>;
                    object rawBits;
                    if (group == null || !group.TryGetValue("bits", out rawBits)) continue;
                    var bits = rawBits as Dictionary<string, object>;
                    if (bits == null) continue;
                    Dictionary<string, object> groupState = null;
                    object rawGroupState;
                    if (stateGroups != null && stateGroups.TryGetValue(groupPair.Key, out rawGroupState)) groupState = rawGroupState as Dictionary<string, object>;
                    ulong mask = ReadUInt64(groupState, "data");
                    Dictionary<string, object> times = null;
                    object rawTimes;
                    if (groupState != null && groupState.TryGetValue("AchievementTimes", out rawTimes)) times = rawTimes as Dictionary<string, object>;
                    foreach (var bitPair in bits)
                    {
                        int bit;
                        if (!int.TryParse(bitPair.Key, out bit) || bit < 0 || bit > 31) continue;
                        var definition = bitPair.Value as Dictionary<string, object>;
                        string name = StringValue(definition, "name");
                        if (string.IsNullOrEmpty(name)) continue;
                        bool achieved = (mask & (1UL << bit)) != 0;
                        var row = new AchievementRecord { Achieved = achieved };
                        record.Rows[name] = row;
                    }
                }
                return record.Rows.Count == 0 ? null : record;
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Could not read Steam achievement cache for " + appId + ": " + ex.Message); return null; }
        }

        static StatsRecord ReadCatalogAchievements(string appId)
        {
            try
            {
                string directory = Path.Combine(Path.GetDirectoryName(module), "Catalog");
                string file = Path.Combine(directory, appId + ".json");
                if (!File.Exists(file)) return null;
                var serializer = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };
                var rows = serializer.Deserialize<object[]>(File.ReadAllText(file));
                if (rows == null) return null;
                var result = new StatsRecord();
                foreach (var item in rows)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null) continue;
                    string name = StringValue(row, "name");
                    if (!string.IsNullOrEmpty(name)) result.Rows[name] = ReadAchievement(row);
                }
                return result.Rows.Count == 0 ? null : result;
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Could not read achievement catalog for " + appId + ": " + ex.Message); return null; }
        }

        static ulong ReadUInt64(Dictionary<string, object> map, string key)
        {
            object value;
            ulong result;
            return map != null && map.TryGetValue(key, out value) && ulong.TryParse(Convert.ToString(value), out result) ? result : 0;
        }

        static PSObject CreateStatisticsObject(int games, int total, int unlocked, double average, string[] perfect, PSObject[] top, int libraryGames)
        {
            var result = new PSObject();
            result.Properties.Add(new PSNoteProperty("games", games));
            result.Properties.Add(new PSNoteProperty("total", total));
            result.Properties.Add(new PSNoteProperty("unlocked", unlocked));
            result.Properties.Add(new PSNoteProperty("average", average));
            result.Properties.Add(new PSNoteProperty("perfect", perfect));
            result.Properties.Add(new PSNoteProperty("top", top));
            result.Properties.Add(new PSNoteProperty("libraryGames", libraryGames));
            return result;
        }

        static string Value(PSObject item, string property)
        {
            var member = item.Properties[property];
            return member == null ? "" : Convert.ToString(member.Value);
        }

        static void UpdateStatisticsCards(GroupBox[] cards, object value)
        {
            var summary = cards.FirstOrDefault(card => string.Equals(card.Tag as string, "LibraryAchievementsStatisticsOverview", StringComparison.Ordinal));
            var perfectCard = cards.FirstOrDefault(card => string.Equals(card.Tag as string, "LibraryAchievementsStatisticsPerfect", StringComparison.Ordinal));
            var topCard = cards.FirstOrDefault(card => string.Equals(card.Tag as string, "LibraryAchievementsStatisticsTop", StringComparison.Ordinal));
            var summaryText = summary == null ? null : summary.Content as TextBlock;
            var perfect = perfectCard == null ? null : ((ScrollViewer)perfectCard.Content).Content as ItemsControl;
            var top = topCard == null ? null : ((ScrollViewer)topCard.Content).Content as ItemsControl;
            if (summaryText == null || perfect == null || top == null) return;
            perfect.Items.Clear();
            top.Items.Clear();
            if (value == null || value is string)
            {
                summaryText.Text = "Achievement statistics could not be loaded.";
                perfectCard.Visibility = topCard.Visibility = Visibility.Collapsed;
                return;
            }

            var data = PSObject.AsPSObject(value);
            if (data == null || data.Properties["games"] == null)
            {
                summaryText.Text = "Achievement statistics could not be loaded.";
                perfectCard.Visibility = topCard.Visibility = Visibility.Collapsed;
                return;
            }
            int count;
            int games = int.TryParse(Value(data, "games"), out count) ? count : 0;
            int unlocked = int.TryParse(Value(data, "unlocked"), out count) ? count : 0;
            int total = int.TryParse(Value(data, "total"), out count) ? count : 0;
            string average = Value(data, "average");
            var perfectProperty = data.Properties["perfect"];
            var perfectValue = perfectProperty == null ? null : perfectProperty.Value;
            summaryText.Text = games == 0 ? "Play games with achievements to start building your statistics." :
                string.Format("{0} of {1} unlocked across {2} games with achievement data\nAverage completion  {3}%\nPerfect games  {4}\nLibrary games  {5}",
                    unlocked, total, games, average, CountOf(perfectValue), Value(data, "libraryGames"));
            var perfectRows = perfectValue as System.Collections.IEnumerable;
            if (perfectRows != null)
                foreach (var name in perfectRows) perfect.Items.Add(Convert.ToString(name));
            var topProperty = data.Properties["top"];
            var topRows = topProperty == null ? null : topProperty.Value as System.Collections.IEnumerable;
            if (topRows != null)
                foreach (var entry in topRows)
                {
                    var row = PSObject.AsPSObject(entry);
                    top.Items.Add(string.Format("{0}   {1}/{2}  ({3}%)", Value(row,"title"), Value(row,"unlocked"), Value(row,"total"), Value(row,"percent")));
                }
            perfectCard.Header = string.Format("Perfect Games ({0})", perfect.Items.Count);
            perfectCard.Visibility = perfect.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            topCard.Visibility = top.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static int CountOf(object value)
        {
            var items = value as System.Collections.ICollection;
            if (items != null) return items.Count;
            var enumerable = value as System.Collections.IEnumerable;
            if (enumerable == null) return 0;
            int count = 0;
            foreach (var item in enumerable) count++;
            return count;
        }

        public static void RefreshLinkedGame(string id)
        {
            if (overview == null) return;
            Application.Current.Dispatcher.BeginInvoke(new Action(delegate {
                var window = Application.Current.MainWindow;
                if (window != null) RefreshLinkedGame(window, id);
            }));
        }

        static void RefreshLinkedGame(DependencyObject node, string id)
        {
            var panel = node as AchievementPanel;
            if (panel != null)
            {
                if (panel.Tag != null && string.Equals(Convert.ToString(PSObject.AsPSObject(panel.Tag).Properties["Id"].Value),
                    id, StringComparison.OrdinalIgnoreCase)) panel.Refresh();
                return;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                RefreshLinkedGame(VisualTreeHelper.GetChild(node, i), id);
        }

        static void Discover(DependencyObject element)
        {
            if (overview.IsInstanceOfType(element)) { Attach((Control)element); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                Discover(VisualTreeHelper.GetChild(element, i));
        }

        static void OnOverviewLoaded(object sender, RoutedEventArgs e) { Attach((Control)sender); }

        static void OnOverviewWheel(object sender, MouseWheelEventArgs e)
        {
            // The overview's outer ScrollViewer consumes preview events before the list receives them.
            // Route wheel input to the nested list before the page handles it.
            var source = e.OriginalSource as DependencyObject;
            ScrollViewer viewer = null;
            for (var node = source; node != null; node = ParentOf(node))
            {
                if (viewer == null) viewer = node as ScrollViewer;
                var panel = node as AchievementPanel;
                if (panel != null)
                {
                    if (viewer != null && panel.list.IsAncestorOf(viewer))
                        panel.ScrollAchievements(viewer, e);
                    return;
                }
                if (node == sender) return;
            }
        }

        void ScrollAchievements(ScrollViewer viewer, MouseWheelEventArgs e)
        {
            if (e.Delta == 0) return;
            double current = viewer.VerticalOffset;
            double distance = -48.0 * e.Delta / Mouse.MouseWheelDeltaForOneLine;
            // Continue from the pending destination on successive ticks. Reverse from the visible position.
            bool continuing = animatedViewer == viewer && (targetOffset - current) * distance > 0;
            double next = Math.Max(0, Math.Min(viewer.ScrollableHeight, (continuing ? targetOffset : current) + distance));
            e.Handled = true;
            if (Math.Abs(next - current) < 0.01) { StopScroll(); return; }
            startOffset = current;
            targetOffset = next;
            if (animatedViewer == null) CompositionTarget.Rendering += AnimateScroll;
            animatedViewer = viewer;
            scrollClock.Restart();
        }

        void AnimateScroll(object sender, EventArgs e)
        {
            double t = Math.Min(1, scrollClock.Elapsed.TotalMilliseconds / 145);
            double remaining = 1 - t;
            animatedViewer.ScrollToVerticalOffset(targetOffset + (startOffset - targetOffset) * remaining * remaining);
            if (t >= 1) StopScroll();
        }

        void StopScroll()
        {
            if (animatedViewer == null) return;
            CompositionTarget.Rendering -= AnimateScroll;
            animatedViewer = null;
            scrollClock.Reset();
        }

        static DependencyObject ParentOf(DependencyObject node)
        {
            var content = node as FrameworkContentElement;
            return content != null ? content.Parent :
                node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null;
        }

        static void Attach(Control host)
        {
            host.ApplyTemplate();
            if (host.Template == null) return;
            var anchor = host.Template.FindName("PART_ElemDescription", host) as FrameworkElement;
            var parent = anchor == null ? null : VisualTreeHelper.GetParent(anchor) as Panel;
            if (parent == null || parent.Children.OfType<AchievementPanel>().Any()) return;
            var panel = new AchievementPanel();
            DockPanel.SetDock(panel, Dock.Top);
            parent.Children.Insert(parent.Children.IndexOf(anchor), panel);
        }

        AchievementPanel() : this(true) { }

        AchievementPanel(bool inline)
        {
            Margin = inline ? new Thickness(0, 15, 0, 0) : new Thickness(12);
            Background = ColorBrush("#141A21");
            var header = new DockPanel { Margin = new Thickness(14, 10, 14, 9) };
            var title = new TextBlock { Text = "Achievements", Foreground = Brushes.White, FontSize = 18,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,15,0) };
            header.Children.Add(title);
            status.VerticalAlignment = VerticalAlignment.Center;
            status.HorizontalAlignment = HorizontalAlignment.Right;
            status.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(status);
            Children.Add(header);
            track.Child = fill;
            track.SizeChanged += delegate { fill.Width = track.ActualWidth * fraction; };
            Children.Add(track);
            search.Padding = new Thickness(8,4,8,4);
            search.Foreground = Brushes.White;
            search.Background = ColorBrush("#202832");
            search.BorderBrush = ColorBrush("#475564");
            System.Windows.Automation.AutomationProperties.SetName(search, "Search achievements");
            searchBox.Children.Add(search);
            var hint = new TextBlock { Text = "Search achievements", Margin = new Thickness(10,0,0,0),
                VerticalAlignment = VerticalAlignment.Center, Foreground = ColorBrush("#B9CADA"), IsHitTestVisible = false };
            searchBox.Children.Add(hint);
            search.TextChanged += delegate {
                hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ApplySearch();
            };
            search.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; }
            };
            Children.Add(searchBox);
            Children.Add(noMatches);
            Unloaded += delegate { StopScroll(); };
            list.PreviewMouseDown += delegate { StopScroll(); };
            list.PreviewKeyDown += delegate { StopScroll(); };
            list.Background = Background;
            list.BorderThickness = new Thickness(0);
            list.Padding = new Thickness(0);
            list.MaxHeight = inline ? 335 : 440;
            list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            list.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            list.SetValue(ScrollViewer.CanContentScrollProperty, true);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            var panelFactory = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
            list.ItemsPanel = new ItemsPanelTemplate(panelFactory);
            var container = new Style(typeof(ListBoxItem));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            container.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = presenter }));
            container.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            list.ItemContainerStyle = container;
            using (var stream = typeof(AchievementPanel).Assembly.GetManifestResourceStream("AchievementRow.xaml"))
                list.ItemTemplate = (DataTemplate)XamlReader.Load(stream);
            list.SizeChanged += delegate { list.Tag = list.ActualWidth < 610; };
            Children.Add(list);
            if (!inline)
            {
                PreviewMouseWheel += OnOverviewWheel;
                return;
            }
            SetBinding(TagProperty, new Binding("Game.Game"));
            Loaded += delegate { Refresh(); };
            progressTimer.Tick += delegate {
                if (!string.IsNullOrEmpty(progressFile) && File.GetLastWriteTimeUtc(progressFile) != progressStamp)
                    Refresh(true);
            };
            Unloaded += delegate { version++; progressTimer.Stop(); };
        }

        public static AchievementPanel ForRecord(PSObject record)
        {
            var panel = new AchievementPanel(false);
            panel.Display(AchievementRow.From(record, module));
            return panel;
        }

        void Display(AchievementRow[] rows, bool preserveSearch = false)
        {
            allRows = rows;
            int unlocked = rows.Count(r => r.Unlocked);
            status.Text = rows.Length == 0 ? "No achievement records available for this game." :
                string.Format("{0} of {1} unlocked", unlocked, rows.Length);
            fraction = rows.Length == 0 ? 0 : unlocked / (double)rows.Length;
            fill.Width = track.ActualWidth * fraction;
            searchBox.Visibility = track.Visibility = rows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!preserveSearch && search.Text.Length > 0) search.Clear();
            else ApplySearch();
        }

        void ApplySearch()
        {
            StopScroll();
            string query = search.Text.Trim();
            var matches = allRows.Where(row => row.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                row.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
            list.ItemsSource = null;
            AchievementRow.SetSections(matches);
            list.ItemsSource = matches;
            list.Visibility = matches.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            noMatches.Visibility = matches.Length == 0 && allRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (matches.Length > 0) list.ScrollIntoView(matches[0]);
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == TagProperty && IsLoaded) Refresh();
        }

        async void Refresh(bool progressChanged = false)
        {
            var game = Tag;
            var request = ++version;
            Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
            progressTimer.Stop();
            if (!progressChanged)
            {
                progressFile = null;
                Display(new AchievementRow[0]);
            }
            if (game == null) return;
            if (!progressChanged) status.Text = "Loading achievements…";
            try
            {
                await Task.Delay(150);
                if (request != version) return;
                var result = await Task.Run(() => Read(game));
                if (request != version) return;
                progressFile = result.File;
                progressStamp = result.Stamp;
                Display(result.Rows, progressChanged);
            }
            catch (Exception)
            {
                if (request == version && !progressChanged) status.Text = "Achievement records could not be loaded.";
            }
            finally
            {
                if (request == version && !string.IsNullOrEmpty(progressFile) && IsLoaded) progressTimer.Start();
            }
        }

        sealed class ProgressSnapshot
        {
            public AchievementRow[] Rows;
            public string File;
            public DateTime Stamp;
        }

        static ProgressSnapshot Read(object game)
        {
            var session = System.Management.Automation.Runspaces.InitialSessionState.CreateDefault();
            session.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
            using (var ps = PowerShell.Create(session))
            {
                ps.AddScript(@"param($module,$game,$api)
                    $ErrorActionPreference = 'Stop'
                    $global:PlayniteApi = $api
                    Import-Module -Name $module -DisableNameChecking
                    $file = $null
                    $stamp = [datetime]::MinValue
                    $id = Get-AppId $game
                    if ($id -and $game.PluginId -ne 'cb91dfc9-b977-43bf-8e70-55f46e410fab') {
                        $file = Join-Path $env:PUBLIC ""Documents/OnlineFix/$id/Stats/Achievements.ini""
                        $stamp = [IO.File]::GetLastWriteTimeUtc($file)
                    }
                    [pscustomobject]@{Record=(Sync-GameRecord $game -ReadOnly);File=$file;Stamp=$stamp}").AddArgument(module).AddArgument(game).AddArgument(api);
                var snapshot = ps.Invoke().Single();
                var record = snapshot.Properties["Record"].Value;
                return new ProgressSnapshot {
                    Rows = AchievementRow.From(record == null ? null : PSObject.AsPSObject(record), module),
                    File = Convert.ToString(snapshot.Properties["File"].Value),
                    Stamp = (DateTime)snapshot.Properties["Stamp"].Value
                };
            }
        }
    }
}






