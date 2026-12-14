using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Unverum.UI
{
    /// <summary>
    /// The Characters tab.
    /// Slots: one card per colour slot and part of a character, showing the enabled mod, a dropdown of installed
    /// alternates, and any GameBanana files planned for it.
    /// Marketplace: the GameBanana catalogue grouped by mod; tick files into a plan, see the plan on the slot cards,
    /// then download only the ticked files. Slots come from the paks' own file lists, not from mod names.
    /// </summary>
    public partial class CharacterView : UserControl
    {
        /// <summary>The game whose paks follow the RED/Content/Chara layout this view understands.</summary>
        public const string StriveName = "Guilty Gear -Strive-";

        private sealed record CharacterItem(string Name, string Detail);

        /// <summary>One line of a cell's dropdown.</summary>
        private sealed class CellOption
        {
            public string Text { get; init; }
            public Mod Mod { get; init; }
            public bool Vanilla { get; init; }
            public bool Browse { get; init; }
            public CatalogFile Unplan { get; init; }
            public override string ToString() => Text;
        }

        private sealed record CellFilter(string Text, SlotKey? Cell)
        {
            public override string ToString() => Text;
        }

        /// <summary>True when the manager is idle and mods may be switched.</summary>
        public Func<bool> CanEdit { get; set; } = () => true;
        /// <summary>Called after this view changed which mods are enabled.</summary>
        public Action ModsChanged { get; set; }

        private CharacterBoard board;
        private bool stale = true;
        private bool loading;
        private bool populating;
        private string selected;
        private bool installing;
        // Files ticked in the marketplace, across characters, in the order they were ticked
        private readonly List<CatalogFile> plan = new();

        public CharacterView()
        {
            InitializeComponent();
        }

        private static string ModsDirectory => Path.Combine(Global.assemblyLocation, "Mods", Global.config.CurrentGame);
        private static GameConfig Game => Global.config.Configs[Global.config.CurrentGame];
        private bool MarketVisible => MarketMode.IsChecked == true;

        /// <summary>The mod list or game changed; rebuild the next time the view is shown.</summary>
        public void MarkStale()
        {
            stale = true;
            if (IsVisible)
                _ = ReloadAsync();
        }

        /// <summary>Rebuilds if anything changed since the last build (call when the tab is selected).</summary>
        public Task ShowAsync() => stale ? ReloadAsync() : Task.CompletedTask;

        private async Task ReloadAsync()
        {
            if (loading)
                return;
            loading = true;
            stale = false;
            try
            {
                var mods = Global.ModList?.ToList() ?? new();
                var game = Global.config.CurrentGame;
                StatusText.Text = mods.Count > 0 ? "Reading paks…" : "";
                var built = await Task.Run(() =>
                {
                    var catalog = game == StriveName ? LoadCatalog() : new List<CatalogEntry>();
                    var dir = Path.Combine(Global.assemblyLocation, "Mods", game);
                    return new CharacterBoard(mods, FootprintReader.Read, catalog, m => GameBananaId(dir, m));
                });
                board = built;
                // Planned files that are now installed (or gone from the catalogue) leave the plan
                var fresh = board.MarketFiles.ToDictionary(f => f.FileId);
                plan.RemoveAll(f => !fresh.ContainsKey(f.FileId));
                for (var i = 0; i < plan.Count; i++)
                    plan[i] = fresh[plan[i].FileId];
                StatusText.Text = "";
                FillCharacterList();
            }
            catch (Exception e)
            {
                StatusText.Text = $"Couldn't read the mods: {e.Message}";
                Global.logger.WriteLine($"Characters view: {e.Message}", LoggerType.Error);
            }
            finally
            {
                loading = false;
            }
        }

        private static List<CatalogEntry> LoadCatalog()
        {
            var path = CatalogStore.ActivePath;
            if (path == null)
                return new();
            try
            {
                return CatalogEntry.Load(path);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Global.logger.WriteLine($"Couldn't read {path} ({e.Message})", LoggerType.Warning);
                return new();
            }
        }

        private static readonly Regex ModIdPattern = new(@"gamebanana\.com/mods/(\d+)", RegexOptions.IgnoreCase);

        /// <summary>The GameBanana mod id from a mod's mod.json homepage, if it has one.</summary>
        private static int? GameBananaId(string modsDirectory, Mod mod)
        {
            var metadata = ReadMetadata(Path.Combine(modsDirectory, mod.name));
            var m = metadata?.homepage == null ? null : ModIdPattern.Match(metadata.homepage.ToString());
            return m != null && m.Success ? int.Parse(m.Groups[1].Value) : null;
        }

        private static Metadata ReadMetadata(string folder)
        {
            try
            {
                var path = Path.Combine(folder, "mod.json");
                return File.Exists(path) ? JsonSerializer.Deserialize<Metadata>(File.ReadAllText(path)) : null;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- characters

        private void FillCharacterList()
        {
            var filter = CharacterFilter.Text?.Trim() ?? "";
            var items = board.Characters
                .Where(c => filter.Length == 0 || c.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(c =>
                {
                    var (colors, body, head) = board.Summary(c);
                    var market = board.MarketFor(c).Count;
                    return new CharacterItem(c, $"{colors}/{SlotMap.ColorSlots} colors{(body ? " · body" : "")}{(head ? " · head" : "")}" +
                        (market > 0 ? $" · {market} online" : ""));
                }).ToList();
            populating = true;
            CharacterList.ItemsSource = items;
            CharacterList.SelectedItem = items.FirstOrDefault(i => i.Name == selected) ?? items.FirstOrDefault();
            populating = false;
            UpdatePlanBar();
            if (items.Count == 0)
            {
                CellPanel.Children.Clear();
                MarketPanel.Children.Clear();
                CharacterTitle.Text = "";
                StatusText.Text = Global.config.CurrentGame == StriveName
                    ? "No character mods found."
                    : "No character mods found. This view reads paks laid out like Guilty Gear -Strive- (RED/Content/Chara/...).";
                return;
            }
            ShowCharacter(((CharacterItem)CharacterList.SelectedItem).Name);
        }

        private void CharacterFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (board != null)
                FillCharacterList();
        }

        private void CharacterList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!populating && CharacterList.SelectedItem is CharacterItem item)
                ShowCharacter(item.Name);
        }

        private void ShowCharacter(string character)
        {
            var changed = selected != character;
            selected = character;
            CharacterTitle.Text = character;
            FillPresets();
            FillMarketCells(changed ? null : (MarketCellBox.SelectedItem as CellFilter)?.Cell);
            RenderSlots();
            if (MarketVisible)
                RenderMarket();
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded)
                return;
            SlotsScroll.Visibility = MarketVisible ? Visibility.Collapsed : Visibility.Visible;
            MarketGrid.Visibility = MarketVisible ? Visibility.Visible : Visibility.Collapsed;
            if (board == null || selected == null)
                return;
            if (MarketVisible)
                RenderMarket();
            else
                RenderSlots();
        }

        // ---------------------------------------------------------------- slots

        private static readonly SlotKind[] AlwaysShown = { SlotKind.Color, SlotKind.Body, SlotKind.Head };

        private void RenderSlots()
        {
            if (board == null || selected == null)
                return;
            CellPanel.Children.Clear();
            foreach (var cell in SlotMap.CellsOf(selected))
            {
                var installed = board.InstalledIn(cell);
                var online = board.FilesIn(cell);
                var planned = plan.Where(f => f.Footprint.Cells.Contains(cell)).ToList();
                if (!AlwaysShown.Contains(cell.Kind) && installed.Count == 0 && online.Count == 0)
                    continue;
                CellPanel.Children.Add(BuildCard(cell, installed, online, planned));
            }
        }

        private static readonly Brush CardBackground = Frozen(0x18, 0x18, 0x18);
        private static readonly Brush ActiveBorder = Frozen(0x00, 0x6a, 0xc1);
        private static readonly Brush PlannedBorder = Frozen(0x3c, 0xb3, 0x71);
        private static readonly Brush IdleBorder = Frozen(0x35, 0x35, 0x35);
        private static readonly Brush TextBrush = Frozen(0xf2, 0xf2, 0xf2);
        private static readonly Brush Dim = Frozen(0xa2, 0xa2, 0xa2);
        private static readonly Brush Warn = Frozen(0xe0, 0xa0, 0x40);
        private static readonly Brush Good = Frozen(0x5c, 0xd6, 0x8c);
        private static readonly Brush RowBackground = Frozen(0x1d, 0x1d, 0x1d);

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private Border BuildCard(SlotKey cell, IReadOnlyList<Mod> installed, IReadOnlyList<CatalogFile> online, IReadOnlyList<CatalogFile> planned)
        {
            var enabled = installed.Where(m => m.enabled).ToList();
            var panel = new StackPanel { Margin = new Thickness(8) };
            var header = new DockPanel();
            var counts = new TextBlock
            {
                Text = $"{installed.Count} installed" + (online.Count > 0 ? $" · {online.Count} online" : ""),
                FontSize = 12, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(counts, Dock.Right);
            header.Children.Add(counts);
            header.Children.Add(new TextBlock { Text = cell.Label, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = TextBrush });
            panel.Children.Add(header);

            var image = new Image { Height = 120, Stretch = Stretch.UniformToFill };
            panel.Children.Add(new Border { Height = 120, Background = Brushes.Black, Margin = new Thickness(0, 6, 0, 6), Child = image, ClipToBounds = true });
            if (planned.Count > 0)
                _ = LoadPreview(image, ToUri(planned[0].Mod.Preview));
            else if (enabled.Count > 0)
                _ = LoadPreview(image, ReadMetadata(Path.Combine(ModsDirectory, enabled[0].name))?.preview);

            var current = enabled.Count == 0 ? "Vanilla" : string.Join("\n", enabled.Select(m => m.name));
            panel.Children.Add(new TextBlock
            {
                Text = current, Foreground = enabled.Count == 0 ? Dim : TextBrush, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 52, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = current,
                TextDecorations = planned.Count > 0 && enabled.Count > 0 ? TextDecorations.Strikethrough : null
            });
            if (enabled.Count > 1)
                panel.Children.Add(new TextBlock { Text = $"{enabled.Count} enabled mods share this cell", Foreground = Warn, FontSize = 12 });
            foreach (var file in planned)
                panel.Children.Add(new TextBlock
                {
                    Text = $"Planned: {file.Mod.Name} · {file.FileName}", Foreground = Good, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 36, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{file.Mod.Name}\n{file.FileName}"
                });
            if (planned.Count > 1)
                panel.Children.Add(new TextBlock { Text = $"{planned.Count} planned files share this cell", Foreground = Warn, FontSize = 12 });

            var options = new List<CellOption>();
            if (enabled.Count > 0)
                options.Add(new CellOption { Text = "Vanilla (disable the mods here)", Vanilla = true });
            foreach (var mod in installed)
                options.Add(new CellOption { Text = $"{(mod.enabled ? "●" : "○")} {mod.name}{AlsoTouches(board.FootprintOf(mod), cell)}", Mod = mod });
            foreach (var file in planned)
                options.Add(new CellOption { Text = $"✕ Remove planned {file.Mod.Name} · {file.FileName}", Unplan = file });
            if (online.Count > 0)
                options.Add(new CellOption { Text = $"☁ {online.Count} GameBanana file{(online.Count == 1 ? "" : "s")} for {cell.Label}: browse…", Browse = true });
            var box = new ComboBox { ItemsSource = options, FontSize = 13, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Switch what this slot uses" };
            box.SelectionChanged += (_, _) =>
            {
                if (populating || box.SelectedItem is not CellOption option)
                    return;
                box.SelectedItem = null;
                Choose(cell, option);
            };
            panel.Children.Add(box);

            return new Border
            {
                Width = 260, Margin = new Thickness(5), CornerRadius = new CornerRadius(5), Background = CardBackground, BorderThickness = new Thickness(2),
                BorderBrush = planned.Count > 0 ? PlannedBorder : enabled.Count > 0 ? ActiveBorder : IdleBorder, Child = panel
            };
        }

        /// <summary>" (+Body, Color 03)" for a mod that replaces more than this cell.</summary>
        private static string AlsoTouches(ModFootprint footprint, SlotKey cell)
        {
            var others = footprint.Cells.Where(c => c != cell).OrderBy(c => c.Character).ThenBy(c => c.Kind).ThenBy(c => c.Color)
                .Select(c => c.Character == cell.Character ? c.Label : $"{c.Character} {c.Label}").ToList();
            if (others.Count == 0)
                return "";
            return others.Count <= 4 ? $" (+{string.Join(", ", others)})" : $" (+{others.Count} more)";
        }

        private static Uri ToUri(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri : null;

        private static async Task LoadPreview(Image image, Uri uri)
        {
            if (uri == null)
                return;
            try
            {
                image.Source = await ImageCache.GetAsync(uri, 240);
            }
            catch (Exception)
            {
                // No preview; the card still works
            }
        }

        private bool Confirm(string text, string title = "Characters") =>
            MessageBox.Show(Window.GetWindow(this), text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        private bool EnsureCanEdit()
        {
            if (CanEdit() && !installing)
                return true;
            MessageBox.Show(Window.GetWindow(this), "Wait until the current Setup, Build, update check or download has finished.", "Characters");
            return false;
        }

        private void Choose(SlotKey cell, CellOption option)
        {
            if (option.Browse)
            {
                FillMarketCells(cell);
                MarketMode.IsChecked = true;
                return;
            }
            if (option.Unplan != null)
            {
                plan.Remove(option.Unplan);
                PlanChanged();
                return;
            }
            if (!EnsureCanEdit())
                return;
            if (option.Vanilla)
                ClearCell(cell);
            else if (option.Mod != null)
                EnableInstalled(option.Mod);
        }

        private static string Bullets(IEnumerable<string> lines) => string.Join("\n", lines.Select(l => "  • " + l));

        private void ClearCell(SlotKey cell)
        {
            var enabled = board.EnabledIn(cell);
            var wider = enabled.Select(m => (m, AlsoTouches(board.FootprintOf(m), cell))).Where(x => x.Item2.Length > 0).ToList();
            if (wider.Count > 0 && !Confirm($"These mods replace more than {cell.Label}, and all of it will be switched off:\n\n" +
                Bullets(wider.Select(x => x.m.name + x.Item2)) + "\n\nDisable them?"))
                return;
            foreach (var mod in enabled)
                mod.enabled = false;
            Commit($"Disabled {string.Join(", ", enabled.Select(m => m.name))}");
        }

        private void EnableInstalled(Mod mod)
        {
            if (mod.enabled)
                return;
            var clashes = board.ConflictsOf(mod);
            if (clashes.Count > 0 && !Confirm($"{mod.name} replaces files that these enabled mods also replace:\n\n{Bullets(clashes.Select(m => m.name))}\n\n" +
                "Disable them and enable it? They stay installed as disabled alternates."))
                return;
            foreach (var clash in clashes)
                clash.enabled = false;
            mod.enabled = true;
            Commit($"Enabled {mod.name}" + (clashes.Count > 0 ? $", disabled {string.Join(", ", clashes.Select(m => m.name))}" : ""));
        }

        private void Commit(string message)
        {
            Global.logger.WriteLine(message, LoggerType.Info);
            Global.UpdateConfig();
            ModsChanged?.Invoke();
            var offset = SlotsScroll.VerticalOffset;
            FillCharacterList();
            SlotsScroll.ScrollToVerticalOffset(offset);
        }

        // ---------------------------------------------------------------- marketplace

        private void FillMarketCells(SlotKey? keep)
        {
            var items = new List<CellFilter> { new("Any slot", null) };
            if (board != null && selected != null)
                foreach (var cell in SlotMap.CellsOf(selected))
                {
                    var n = board.FilesIn(cell).Count;
                    if (n > 0)
                        items.Add(new CellFilter($"{cell.Label} ({n})", cell));
                }
            populating = true;
            MarketCellBox.ItemsSource = items;
            MarketCellBox.SelectedItem = items.FirstOrDefault(i => i.Cell == keep) ?? items[0];
            populating = false;
        }

        private void MarketFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (!populating && IsLoaded && MarketVisible)
                RenderMarket();
        }

        /// <summary>A cell is a gap when no enabled mod fills it (colour slots 01-16 and parts).</summary>
        private bool IsGap(SlotKey cell) =>
            (cell.Kind != SlotKind.Color || cell.Color <= SlotMap.ColorSlots) && board.EnabledIn(cell).Count == 0;

        private bool Passes(CatalogFile file, SlotKey? cell, string search)
        {
            if (cell is SlotKey c && !file.Footprint.Cells.Contains(c))
                return false;
            if (GapsOnlyBox.IsChecked == true && !file.CellsOf(selected).Any(IsGap))
                return false;
            if (NoConflictBox.IsChecked == true && board.ConflictsOf(file.Footprint).Count > 0)
                return false;
            if (search.Length > 0 && !(file.FileName ?? "").Contains(search, StringComparison.OrdinalIgnoreCase)
                && !(file.Mod.Name ?? "").Contains(search, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private void RenderMarket()
        {
            if (board == null || selected == null)
                return;
            var offset = MarketScroll.VerticalOffset;
            MarketPanel.Children.Clear();
            var cell = (MarketCellBox.SelectedItem as CellFilter)?.Cell;
            var search = MarketSearch.Text?.Trim() ?? "";
            var shown = 0;
            foreach (var mod in board.MarketFor(selected))
            {
                var files = mod.Files.Where(f => Passes(f, cell, search)).ToList();
                if (files.Count == 0)
                    continue;
                MarketPanel.Children.Add(BuildMarketMod(mod, files));
                shown++;
            }
            StatusText.Text = shown > 0 ? "" : board.MarketFor(selected).Count == 0
                ? $"No indexed GameBanana mods for {selected} yet.\nIndex them with Tools/gbcache, or press Update catalog."
                : "Nothing matches these filters.";
            MarketScroll.ScrollToVerticalOffset(offset);
        }

        private Border BuildMarketMod(CatalogMod mod, IReadOnlyList<CatalogFile> files)
        {
            var root = new DockPanel { Margin = new Thickness(8) };

            var image = new Image { Width = 170, Height = 96, Stretch = Stretch.UniformToFill };
            var imageHost = new Border { Width = 170, Height = 96, Background = Brushes.Black, ClipToBounds = true, Child = image, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(imageHost, Dock.Left);
            root.Children.Add(imageHost);
            _ = LoadPreview(image, ToUri(mod.Preview));

            var body = new StackPanel();
            var title = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            var allPlanned = files.All(plan.Contains);
            var toggleAll = new Button { Content = allPlanned ? "Remove shown" : files.Count == 1 ? "Add to plan" : $"Add all {files.Count}", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), Background = CardBackground, Foreground = TextBrush, BorderBrush = IdleBorder };
            toggleAll.Click += (_, _) =>
            {
                if (allPlanned)
                    plan.RemoveAll(files.Contains);
                else
                    plan.AddRange(files.Where(f => !plan.Contains(f)));
                PlanChanged();
            };
            var open = new Button { Content = "GameBanana ↗", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), Background = CardBackground, Foreground = TextBrush, BorderBrush = IdleBorder };
            open.Click += (_, _) => OpenUrl(mod.Url);
            buttons.Children.Add(toggleAll);
            buttons.Children.Add(open);
            title.Children.Add(buttons);
            var name = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = TextBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(new Run(mod.Name));
            name.Inlines.Add(new Run($"  by {mod.Submitter}") { Foreground = Dim, FontWeight = FontWeights.Normal, FontSize = 13 });
            if (mod.Nsfw)
                name.Inlines.Add(new Run("  NSFW") { Foreground = Warn, FontSize = 12 });
            title.Children.Add(name);
            body.Children.Add(title);

            var offers = new TextBlock { FontSize = 13, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            offers.Inlines.Add(new Run($"{mod.Files.Count} file{(mod.Files.Count == 1 ? "" : "s")} · offers "));
            AddCellRuns(offers, mod.CellsOf(selected));
            body.Children.Add(offers);
            if (mod.Needs != null)
                body.Children.Add(new TextBlock { Text = "⚠ May need another mod: " + mod.Needs, Foreground = Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap });

            foreach (var file in files)
                body.Children.Add(BuildFileRow(file));
            root.Children.Add(body);

            return new Border
            {
                Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(5), Background = CardBackground, BorderThickness = new Thickness(1),
                BorderBrush = files.Any(plan.Contains) ? PlannedBorder : IdleBorder, Child = root
            };
        }

        private FrameworkElement BuildFileRow(CatalogFile file)
        {
            var check = new CheckBox { IsChecked = plan.Contains(file), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 8, 0) };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true && !plan.Contains(file))
                    plan.Add(file);
                else if (check.IsChecked != true)
                    plan.Remove(file);
                PlanChanged();
            };
            var text = new StackPanel();
            var line = new TextBlock { FontSize = 13, Foreground = TextBrush, TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Run(file.FileName) { FontWeight = FontWeights.SemiBold });
            if (file.Size is long size)
                line.Inlines.Add(new Run($"  {StringConverters.FormatSize(size)}") { Foreground = Dim });
            line.Inlines.Add(new Run("   "));
            AddCellRuns(line, file.CellsOf(selected));
            var others = file.Footprint.Cells.Where(c => c.Character != selected).Select(c => c.Character).Distinct().ToList();
            if (others.Count > 0)
                line.Inlines.Add(new Run($"  (+{string.Join(", ", others)})") { Foreground = Dim });
            text.Children.Add(line);
            var clashes = board.ConflictsOf(file.Footprint);
            if (clashes.Count > 0)
                text.Children.Add(new TextBlock
                {
                    Text = "Overwrites: " + string.Join(", ", clashes.Select(m => m.name)), Foreground = Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap
                });
            if (!string.IsNullOrWhiteSpace(file.Description))
                text.Children.Add(new TextBlock { Text = file.Description, Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);
            row.Children.Add(text);
            return new Border { Background = plan.Contains(file) ? RowBackground : Brushes.Transparent, Padding = new Thickness(4, 2, 4, 2), Child = row };
        }

        /// <summary>"Color 03, 06, 11 · Body" with empty slots in green and slots you've filled in amber.</summary>
        private void AddCellRuns(TextBlock block, IReadOnlyList<SlotKey> cells)
        {
            if (cells.Count == 0)
            {
                block.Inlines.Add(new Run("nothing for " + selected));
                return;
            }
            var first = true;
            void Add(string text, SlotKey cell)
            {
                if (!first)
                    block.Inlines.Add(new Run(", ") { Foreground = Dim });
                first = false;
                block.Inlines.Add(new Run(text) { Foreground = IsGap(cell) ? Good : Warn });
            }
            var colors = cells.Where(c => c.Kind == SlotKind.Color).ToList();
            if (colors.Count > 0)
            {
                block.Inlines.Add(new Run(colors.Count == 1 ? "Color " : "Colors ") { Foreground = Dim });
                foreach (var c in colors)
                    Add($"{c.Color:00}", c);
            }
            foreach (var c in cells.Where(c => c.Kind != SlotKind.Color))
            {
                if (!first)
                    block.Inlines.Add(new Run(" ·") { Foreground = Dim });
                first = true;
                block.Inlines.Add(new Run(" "));
                Add(c.Label, c);
            }
        }

        private static void OpenUrl(string url)
        {
            if (ToUri(url) is Uri uri && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }

        // ---------------------------------------------------------------- plan

        private void PlanChanged()
        {
            UpdatePlanBar();
            if (MarketVisible)
                RenderMarket();
            else
                RenderSlots();
        }

        private void UpdatePlanBar()
        {
            PlanBar.Visibility = plan.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (plan.Count == 0 || board == null)
                return;
            var mods = plan.Select(f => f.ModId).Distinct().Count();
            var size = plan.Sum(f => f.Size ?? 0);
            PlanText.Text = $"Plan: {plan.Count} file{(plan.Count == 1 ? "" : "s")} from {mods} mod{(mods == 1 ? "" : "s")} · {StringConverters.FormatSize(size)}";
            var gaps = plan.SelectMany(f => f.Footprint.Cells).Distinct().Where(IsGap).ToList();
            var overwrites = plan.SelectMany(f => board.ConflictsOf(f.Footprint)).Distinct().Count();
            var clashes = CharacterBoard.PlanClashes(plan).Count;
            var parts = new List<string>();
            if (gaps.Count > 0)
                parts.Add("fills " + string.Join(", ", gaps.GroupBy(c => c.Character).Select(g => $"{g.Key} {string.Join(" ", g.OrderBy(c => c.Kind).ThenBy(c => c.Color).Select(c => c.Kind == SlotKind.Color ? c.Color.ToString("00") : c.Label))}")));
            if (overwrites > 0)
                parts.Add($"⚠ overlaps {overwrites} enabled mod{(overwrites == 1 ? "" : "s")}");
            if (clashes > 0)
                parts.Add($"⚠ {clashes} planned pair{(clashes == 1 ? "" : "s")} replace the same files");
            PlanDetail.Text = parts.Count > 0 ? string.Join(" · ", parts) : "replaces only slots you already fill";
        }

        private void ClearPlan_Click(object sender, RoutedEventArgs e)
        {
            plan.Clear();
            PlanChanged();
        }

        private async void DownloadPlan_Click(object sender, RoutedEventArgs e)
        {
            if (plan.Count == 0 || !EnsureCanEdit())
                return;
            var groups = plan.GroupBy(f => f.Mod).ToList();
            var text = $"Download {plan.Count} file{(plan.Count == 1 ? "" : "s")} ({StringConverters.FormatSize(plan.Sum(f => f.Size ?? 0))}) from GameBanana?\n\n";
            foreach (var g in groups)
                text += $"{g.Key.Name}\n{Bullets(g.Select(f => f.FileName))}\n";
            var clashes = CharacterBoard.PlanClashes(plan);
            if (clashes.Count > 0)
                text += $"\nThese planned files replace the same game files:\n{Bullets(clashes.Select(c => $"{c.A.FileName} and {c.B.FileName}"))}\n";
            var overwrites = plan.SelectMany(f => board.ConflictsOf(f.Footprint)).Distinct().ToList();
            if (overwrites.Count > 0)
                text += $"\nThey overlap these enabled mods:\n{Bullets(overwrites.Select(m => m.name))}\n";
            text += "\nFiles from the same GameBanana mod go into one mod folder. Everything is installed switched off; " +
                "pick it in its slot afterwards to enable it.";
            if (!Confirm(text, "Download plan"))
                return;

            installing = true;
            DownloadPlanButton.IsEnabled = false;
            var installed = 0;
            try
            {
                var downloader = new ModDownloader();
                foreach (var g in groups)
                {
                    Global.logger.WriteLine($"Installing {g.Count()} file(s) of {g.Key.Name} from the Characters view", LoggerType.Info);
                    installed += await downloader.InstallFiles(g.Key.ModId, g.Select(f => f.FileId).ToList());
                }
            }
            finally
            {
                installing = false;
                DownloadPlanButton.IsEnabled = true;
            }
            Global.logger.WriteLine($"Installed {installed} of {plan.Count} planned file(s); they are switched off until you pick them in their slots", LoggerType.Info);
            // The Mods folder watcher refreshes the list; installed mods then drop out of the plan on reload
            MarkStale();
        }

        // ---------------------------------------------------------------- catalogue

        private async void UpdateCatalog_Click(object sender, RoutedEventArgs e)
        {
            CatalogButton.IsEnabled = false;
            var label = CatalogButton.Content;
            CatalogButton.Content = "Updating…";
            try
            {
                var result = await CatalogStore.RefreshAsync();
                var message = result.Outcome switch
                {
                    CatalogRefreshOutcome.Updated => $"GameBanana catalogue updated ({result.Entries:N0} indexed paks).",
                    CatalogRefreshOutcome.AlreadyCurrent => "The GameBanana catalogue is already up to date.",
                    CatalogRefreshOutcome.NotPublished => "No GameBanana catalogue has been published yet.",
                    _ => $"Couldn't update the GameBanana catalogue: {Net.Describe(result.Error)}",
                };
                Global.logger.WriteLine(message, result.Outcome == CatalogRefreshOutcome.Failed ? LoggerType.Error : LoggerType.Info);
                if (result.Outcome == CatalogRefreshOutcome.Updated)
                    await ReloadAsync();
            }
            finally
            {
                CatalogButton.Content = label;
                CatalogButton.IsEnabled = true;
            }
        }

        private void Rescan_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

        // ---------------------------------------------------------------- presets
        // Per character, a named list of mod names, stored in Config.json with the game

        private Dictionary<string, List<string>> PresetsOf(string character, bool create = false)
        {
            var game = Game;
            if (game.CharacterPresets == null)
            {
                if (!create)
                    return null;
                game.CharacterPresets = new();
            }
            if (!game.CharacterPresets.TryGetValue(character, out var presets) && create)
                game.CharacterPresets[character] = presets = new();
            return presets;
        }

        private void FillPresets()
        {
            var presets = PresetsOf(selected);
            var current = PresetBox.Text;
            PresetBox.ItemsSource = presets?.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>();
            PresetBox.Text = presets != null && presets.ContainsKey(current ?? "") ? current : "";
        }

        private void ApplyPreset_Click(object sender, RoutedEventArgs e)
        {
            var name = PresetBox.Text?.Trim();
            var presets = PresetsOf(selected);
            if (string.IsNullOrEmpty(name) || presets == null || !presets.TryGetValue(name, out var modNames))
            {
                MessageBox.Show(Window.GetWindow(this), "Pick a saved preset first.", "Characters");
                return;
            }
            if (!EnsureCanEdit())
                return;
            var planned = board.PlanPreset(selected, modNames);
            if (planned.Enable.Count == 0 && planned.Disable.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), $"{selected} already matches {name}." + MissingNote(planned), "Characters");
                return;
            }
            var text = $"Apply {selected} preset \"{name}\"?\n";
            if (planned.Enable.Count > 0)
                text += $"\nEnable:\n{Bullets(planned.Enable.Select(m => m.name))}\n";
            if (planned.Disable.Count > 0)
                text += $"\nDisable:\n{Bullets(planned.Disable.Select(m => m.name))}\n";
            if (!Confirm(text + MissingNote(planned)))
                return;
            foreach (var mod in planned.Disable)
                mod.enabled = false;
            foreach (var mod in planned.Enable)
                mod.enabled = true;
            Commit($"Applied {selected} preset {name}");
        }

        private static string MissingNote(PresetPlan plan) =>
            plan.Missing.Count == 0 ? "" : $"\n\nNo longer installed (skipped):\n{Bullets(plan.Missing)}";

        private void SavePreset_Click(object sender, RoutedEventArgs e)
        {
            var name = PresetBox.Text?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show(Window.GetWindow(this), "Type a name for the preset in the box first.", "Characters");
                return;
            }
            var mods = board.CurrentPreset(selected);
            var presets = PresetsOf(selected, create: true);
            if (presets.ContainsKey(name) && !Confirm($"Replace the {selected} preset \"{name}\"?"))
                return;
            presets[name] = mods.ToList();
            Global.UpdateConfig();
            Global.logger.WriteLine($"Saved {selected} preset {name} ({mods.Count} mods)", LoggerType.Info);
            FillPresets();
            PresetBox.Text = name;
        }

        private void DeletePreset_Click(object sender, RoutedEventArgs e)
        {
            var name = PresetBox.Text?.Trim();
            var presets = PresetsOf(selected);
            if (string.IsNullOrEmpty(name) || presets == null || !presets.ContainsKey(name) || !Confirm($"Delete the {selected} preset \"{name}\"?"))
                return;
            presets.Remove(name);
            if (presets.Count == 0)
                Game.CharacterPresets.Remove(selected);
            Global.UpdateConfig();
            FillPresets();
        }
    }
}
