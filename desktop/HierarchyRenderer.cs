using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Tracks user selection and pagination inside the Master-Detail Explorer across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public string? ChatFilterKey { get; set; } // null = all chats in selected block
    public int WeekPage { get; set; }
    public int BlockPage { get; set; }
    public int PromptPage { get; set; }
}

/// <summary>
/// Paginated Master-Detail explorer (zero horizontal scrollbars, zero nested vertical scrollbars):
///   Row 1: Paginated Week cards grid (3 per page).
///   Row 2:
///     - Standard plans: Left (5h blocks, 5/page) + Right (Projects/Chats pills + Paginated Prompts 8/page).
///     - Weekly-only plans: Full-width Projects/Chats pills + Paginated Prompts 8/page directly under the selected week.
/// Supports scoping to a single Project (`projectFilter`) and jumping directly into any Chat (`onOpenChat`).
/// </summary>
internal static class HierarchyRenderer
{
    private const int WeeksPerPage = 3;
    private const int BlocksPerPage = 5;
    private const int PromptsPerPage = 8;

    internal static void Render(
        StackPanel container,
        TextBlock emptyLabel,
        IEnumerable<JsonElement> weeks,
        HierarchySelectionState selection,
        bool showPoolBadge,
        Action onSelectionChanged,
        bool weeklyOnly = false,
        string? projectFilter = null,
        Action<string>? onOpenChat = null)
    {
        container.Children.Clear();
        var rawWeeks = weeks.ToArray();
        var hasProjectFilter = !string.IsNullOrEmpty(projectFilter);

        bool ProjectMatches(JsonElement proj)
        {
            if (!hasProjectFilter) return true;
            var name = proj.Text("project") ?? "Sin proyecto";
            return string.Equals(name, projectFilter, StringComparison.OrdinalIgnoreCase);
        }

        // Filter weeks when scoped to a single project so only weeks with activity in that project appear
        var weekList = hasProjectFilter
            ? rawWeeks.Where(w =>
                w.Rows("blocks5h").Any(b => b.Rows("projects").Any(ProjectMatches))
                || w.Rows("directProjects").Any(ProjectMatches)).ToArray()
            : rawWeeks;

        emptyLabel.Text = hasProjectFilter
            ? $"No hay bloques registrados para el proyecto «{projectFilter}» en este período."
            : "Todavía no hay bloques registrados en este período.";
        emptyLabel.Visibility = weekList.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (weekList.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var surfaceTint = (Brush)Application.Current.Resources["BgSurfaceTint"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var purple = (Brush)Application.Current.Resources["AccentPurple"];
        var warn = (Brush)Application.Current.Resources["AccentAmber"];
        var danger = (Brush)Application.Current.Resources["AccentDanger"];

        // Resolve active selected week
        var selectedWeek = weekList.FirstOrDefault(w => WeekKey(w) == selection.WeekKey);
        if (selectedWeek.ValueKind != JsonValueKind.Object)
        {
            selectedWeek = weekList.FirstOrDefault(w =>
                w.Rows("blocks5h").Any(b => b.Rows("projects").Any(ProjectMatches) && (b.Count("prompts") ?? 0) > 0)
                || w.Rows("directProjects").Any(ProjectMatches));
            if (selectedWeek.ValueKind != JsonValueKind.Object) selectedWeek = weekList[0];
            selection.WeekKey = WeekKey(selectedWeek);
            selection.BlockKey = null;
            selection.ChatFilterKey = null;
            selection.BlockPage = 0;
            selection.PromptPage = 0;
        }

        // Ensure WeekPage is in valid bounds
        var totalWeekPages = Math.Max(1, (int)Math.Ceiling(weekList.Length / (double)WeeksPerPage));
        selection.WeekPage = Math.Clamp(selection.WeekPage, 0, totalWeekPages - 1);
        var pagedWeeks = weekList.Skip(selection.WeekPage * WeeksPerPage).Take(WeeksPerPage).ToArray();

        // =========================================================================
        // 1. PAGINATED WEEK CARDS GRID (3 per row, zero horizontal scrollbar)
        // =========================================================================
        var weekHeader = new DockPanel { Margin = new Thickness(2, 0, 0, 8) };
        if (totalWeekPages > 1)
        {
            var pager = BuildPager(selection.WeekPage, totalWeekPages,
                () => { selection.WeekPage--; onSelectionChanged(); },
                () => { selection.WeekPage++; onSelectionChanged(); },
                surfaceAlt, border, primary, muted);
            DockPanel.SetDock(pager, Dock.Right);
            weekHeader.Children.Add(pager);
        }
        var weekTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        weekTitleRow.Children.Add(UiIcons.Make(UiIcons.Calendar, 13, teal, 1.6, new Thickness(0, 0, 6, 0)));
        weekTitleRow.Children.Add(new TextBlock
        {
            Text = hasProjectFilter
                ? $"1. SEMANAS CON ACTIVIDAD EN «{projectFilter}» ({weekList.Length})"
                : $"1. ELEGÍ UNA SEMANA ({weekList.Length})",
            Foreground = muted,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        weekHeader.Children.Add(weekTitleRow);
        container.Children.Add(weekHeader);

        var weekGrid = new UniformGrid
        {
            Rows = 1,
            Columns = Math.Min(WeeksPerPage, Math.Max(1, pagedWeeks.Length)),
            Margin = new Thickness(-5, 0, -5, 14),
        };

        foreach (var wk in pagedWeeks)
        {
            var wkKey = WeekKey(wk);
            var isSelected = wkKey == selection.WeekKey;
            var active = wk.Get("active").ValueKind == JsonValueKind.True;
            var pool = wk.Text("pool") ?? "codex";
            var used = wk.Number("usedPct");
            var visibleBlocks = wk.Rows("blocks5h").Where(b => !hasProjectFilter || b.Rows("projects").Any(ProjectMatches)).ToArray();
            var blocksCount = visibleBlocks.Length;
            var promptsCount = hasProjectFilter
                ? visibleBlocks.SelectMany(b => b.Rows("projects").Where(ProjectMatches)).Sum(p => p.Count("prompts") ?? 0)
                  + wk.Rows("directProjects").Where(ProjectMatches).Sum(p => p.Count("prompts") ?? 0)
                : (wk.Count("prompts") ?? 0);
            var barColor = PctBrush(used, pool == "claude_gpt" ? purple : teal, warn, danger);

            var card = new Border
            {
                Background = isSelected ? surfaceTint : surfaceAlt,
                BorderBrush = isSelected ? accent : border,
                BorderThickness = new Thickness(isSelected ? 1.8 : 1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(5, 0, 5, 0),
                Cursor = Cursors.Hand,
            };
            var capturedKey = wkKey;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.WeekKey == capturedKey) return;
                selection.WeekKey = capturedKey;
                selection.BlockKey = null;
                selection.ChatFilterKey = null;
                selection.BlockPage = 0;
                selection.PromptPage = 0;
                onSelectionChanged();
            };

            var st = new StackPanel();
            var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (active)
            {
                var pill = new Border
                {
                    Background = accent,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    Child = new TextBlock { Text = "ACTUAL", Foreground = Brushes.White, FontSize = 9, FontWeight = FontWeights.Bold },
                };
                DockPanel.SetDock(pill, Dock.Right);
                topRow.Children.Add(pill);
            }
            else if (showPoolBadge)
            {
                var pLbl = new TextBlock { Text = PoolLabel(pool), Foreground = muted, FontSize = 10, FontWeight = FontWeights.SemiBold };
                DockPanel.SetDock(pLbl, Dock.Right);
                topRow.Children.Add(pLbl);
            }
            topRow.Children.Add(new TextBlock
            {
                Text = FormatShortWeekRange(wk.Date("startsAt"), wk.Date("endsAt")),
                Foreground = primary,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            st.Children.Add(topRow);

            var valRow = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            var subMeta = new TextBlock
            {
                Text = !weeklyOnly && blocksCount > 0 ? $"{blocksCount} bl. · {Number(promptsCount)} pr." : $"{Number(promptsCount)} pr.",
                Foreground = muted,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6, 0, 0, 2),
            };
            DockPanel.SetDock(subMeta, Dock.Right);
            valRow.Children.Add(subMeta);
            valRow.Children.Add(new TextBlock
            {
                Text = used.HasValue ? Percent(used) : "—",
                Foreground = used.HasValue ? barColor : muted,
                FontSize = 21,
                FontWeight = FontWeights.Bold,
            });
            st.Children.Add(valRow);
            st.Children.Add(BuildMiniBar(used ?? 0, barColor, trackBg, height: 6));

            if (active && showPoolBadge)
            {
                st.Children.Add(new TextBlock
                {
                    Text = PoolLabel(pool),
                    Foreground = muted,
                    FontSize = 10,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }

            card.Child = st;
            weekGrid.Children.Add(card);
        }
        container.Children.Add(weekGrid);

        // =========================================================================
        // 2. SELECTED WEEK INSPECTOR (Direct full-width for weekly-only, or Paginated 2-column split)
        // =========================================================================
        var blocks5h = weeklyOnly
            ? []
            : selectedWeek.Rows("blocks5h").Where(b => !hasProjectFilter || b.Rows("projects").Any(ProjectMatches)).ToArray();
        var directProjects = selectedWeek.Rows("directProjects").Where(ProjectMatches).ToArray();
        var weekPool = selectedWeek.Text("pool") ?? "codex";

        if (weeklyOnly && directProjects.Length == 0)
        {
            directProjects = selectedWeek.Rows("blocks5h").SelectMany(b => b.Rows("projects").Where(ProjectMatches)).ToArray();
        }

        if (weeklyOnly || blocks5h.Length == 0)
        {
            var weekInspectorWrap = new StackPanel();
            var wkInsTitle = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 7) };
            wkInsTitle.Children.Add(UiIcons.Make(hasProjectFilter ? UiIcons.Folder : UiIcons.Layers, 13, accent, 1.6, new Thickness(0, 0, 6, 0)));
            wkInsTitle.Children.Add(new TextBlock
            {
                Text = hasProjectFilter
                    ? $"2. CHATS Y PROMPTS DE «{projectFilter}» EN LA SEMANA"
                    : "2. PROYECTOS, CHATS Y PROMPTS DE LA SEMANA",
                Foreground = muted,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            weekInspectorWrap.Children.Add(wkInsTitle);

            var weekCard = new Border
            {
                Background = surfaceAlt,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(15, 13, 15, 14),
            };
            var ws = new StackPanel();
            var wUsed = selectedWeek.Number("usedPct") ?? 0;
            var wAttr = Math.Min(wUsed, selectedWeek.Number("attributedWeekPp") ?? 0);
            var wActive = selectedWeek.Get("active").ValueKind == JsonValueKind.True;
            var wColor = PctBrush(wUsed, weekPool == "claude_gpt" ? purple : teal, warn, danger);

            var hDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var bigPct = new TextBlock
            {
                Text = Percent(wUsed),
                Foreground = wColor,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(bigPct, Dock.Right);
            hDock.Children.Add(bigPct);

            var titleCol = new StackPanel();
            titleCol.Children.Add(new TextBlock
            {
                Text = $"Semana · {FormatShortWeekRange(selectedWeek.Date("startsAt"), selectedWeek.Date("endsAt"))}" + (wActive ? " · En curso" : ""),
                Foreground = primary,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            });
            var unattr = Math.Max(0, wUsed - wAttr);
            titleCol.Children.Add(new TextBlock
            {
                Text = wAttr > 0
                    ? unattr >= 2.0
                        ? $"Atribuido a prompts locales: {Percent(wAttr)} · Otros/compartidos: {Percent(unattr)}"
                        : $"Atribuido a prompts locales: {Percent(wAttr)} de {Percent(wUsed)}"
                    : "Mostrando todos los prompts locales registrados en esta semana.",
                Foreground = muted,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
            hDock.Children.Add(titleCol);
            ws.Children.Add(hDock);
            ws.Children.Add(BuildStackedBlockBar(wAttr, wUsed, wColor, trackBg));
            ws.Children.Add(new Border { Height = 1, Background = border, Margin = new Thickness(0, 12, 0, 11) });

            RenderProjectsAndPrompts(ws, directProjects, preferWeekly: true, selection, onSelectionChanged, onOpenChat,
                surface, surfaceAlt, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

            weekCard.Child = ws;
            weekInspectorWrap.Children.Add(weekCard);
            container.Children.Add(weekInspectorWrap);
            return;
        }

        // Build selectable left-pane entries (5h blocks + optional "Solo semanal" entry)
        var entries = new List<(string Key, bool IsDirectWeek, JsonElement Block)>();
        foreach (var b5 in blocks5h)
            entries.Add((BlockKey(b5), false, b5));
        if (directProjects.Length > 0)
            entries.Add(("__direct_week__", true, selectedWeek));

        var activeEntry = entries.FirstOrDefault(e => e.Key == selection.BlockKey);
        if (string.IsNullOrEmpty(activeEntry.Key))
        {
            activeEntry = entries.FirstOrDefault(e => e.IsDirectWeek || (e.Block.Count("prompts") ?? 0) > 0);
            if (string.IsNullOrEmpty(activeEntry.Key)) activeEntry = entries[0];
            selection.BlockKey = activeEntry.Key;
            selection.ChatFilterKey = null;
            selection.PromptPage = 0;
        }

        var totalBlockPages = Math.Max(1, (int)Math.Ceiling(entries.Count / (double)BlocksPerPage));
        selection.BlockPage = Math.Clamp(selection.BlockPage, 0, totalBlockPages - 1);
        var pagedEntries = entries.Skip(selection.BlockPage * BlocksPerPage).Take(BlocksPerPage).ToArray();

        var splitGrid = new Grid();
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.36, GridUnitType.Star), MinWidth = 265 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.64, GridUnitType.Star) });

        // ----- LEFT PANE: Paginated 5-Hour Blocks (ZERO nested ScrollViewer) -----
        var leftWrap = new StackPanel();
        var leftHeader = new DockPanel { Margin = new Thickness(2, 0, 0, 7) };
        if (totalBlockPages > 1)
        {
            var bPager = BuildPager(selection.BlockPage, totalBlockPages,
                () => { selection.BlockPage--; onSelectionChanged(); },
                () => { selection.BlockPage++; onSelectionChanged(); },
                surfaceAlt, border, primary, muted);
            DockPanel.SetDock(bPager, Dock.Right);
            leftHeader.Children.Add(bPager);
        }
        var leftTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftTitleRow.Children.Add(UiIcons.Make(UiIcons.Clock, 13, accent, 1.6, new Thickness(0, 0, 6, 0)));
        leftTitleRow.Children.Add(new TextBlock
        {
            Text = $"2. BLOQUES DE 5 HORAS ({blocks5h.Length})",
            Foreground = muted,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        leftHeader.Children.Add(leftTitleRow);
        leftWrap.Children.Add(leftHeader);

        foreach (var entry in pagedEntries)
        {
            var isSel = entry.Key == activeEntry.Key;
            var bCard = new Border
            {
                Background = isSel ? surfaceTint : surfaceAlt,
                BorderBrush = isSel ? accent : border,
                BorderThickness = new Thickness(isSel ? 1.7 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand,
            };
            var capturedBlockKey = entry.Key;
            bCard.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.BlockKey == capturedBlockKey) return;
                selection.BlockKey = capturedBlockKey;
                selection.ChatFilterKey = null;
                selection.PromptPage = 0;
                onSelectionChanged();
            };

            var bs = new StackPanel();
            if (entry.IsDirectWeek)
            {
                var dp = entry.Block.Rows("directProjects").Where(ProjectMatches).ToArray();
                var dCount = dp.Sum(p => p.Count("prompts") ?? 0);
                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var tag = new TextBlock { Text = "Solo semanal", Foreground = teal, FontSize = 11, FontWeight = FontWeights.Bold };
                DockPanel.SetDock(tag, Dock.Right);
                topRow.Children.Add(tag);
                topRow.Children.Add(new TextBlock { Text = "Sin ventana de 5 h", Foreground = primary, FontSize = 12, FontWeight = FontWeights.SemiBold });
                bs.Children.Add(topRow);
                bs.Children.Add(new TextBlock
                {
                    Text = $"{dp.Length} {(dp.Length == 1 ? "proyecto" : "proyectos")} · {Number(dCount)} prompts",
                    Foreground = muted,
                    FontSize = 11,
                });
            }
            else
            {
                var b5 = entry.Block;
                var bActive = b5.Get("active").ValueKind == JsonValueKind.True;
                var projs = b5.Rows("projects").Where(ProjectMatches).ToArray();
                var used = hasProjectFilter
                    ? projs.Where(p => p.Number("drop5h").HasValue).Sum(p => p.Number("drop5h")!.Value)
                    : (b5.Number("usedPct") ?? 0);
                var wDrop = hasProjectFilter
                    ? (projs.Any(p => p.Number("dropWeek").HasValue) ? (double?)projs.Sum(p => p.Number("dropWeek") ?? 0) : null)
                    : b5.Number("weekDropPp");
                var pCount = hasProjectFilter ? projs.Sum(p => p.Count("prompts") ?? 0) : (b5.Count("prompts") ?? 0);
                var topProj = projs.FirstOrDefault();
                var topProjName = topProj.ValueKind == JsonValueKind.Object ? topProj.Text("project") : null;
                var bColor = PctBrush(used, weekPool == "claude_gpt" ? purple : accent, warn, danger);

                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var pctLbl = new TextBlock
                {
                    Text = Percent(used),
                    Foreground = bColor,
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(pctLbl, Dock.Right);
                topRow.Children.Add(pctLbl);

                var dateTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                dateTitle.Children.Add(new TextBlock
                {
                    Text = Format5hRange(b5.Date("startsAt"), b5.Date("endsAt")),
                    Foreground = primary,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                });
                if (bActive)
                {
                    dateTitle.Children.Add(new Border
                    {
                        Background = accent,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 0.5, 5, 0.5),
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = "EN CURSO", Foreground = Brushes.White, FontSize = 8.5, FontWeight = FontWeights.Bold },
                    });
                }
                topRow.Children.Add(dateTitle);
                bs.Children.Add(topRow);
                bs.Children.Add(BuildMiniBar(used, bColor, trackBg, height: 5));

                var footRow = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                var rightMeta = new TextBlock
                {
                    Text = (pCount > 0 ? $"{Number(pCount)} pr." : "sin pr. locales") + (wDrop is > 0 ? $" · -{Percent(wDrop)} sem." : ""),
                    Foreground = muted,
                    FontSize = 10.5,
                    Margin = new Thickness(6, 0, 0, 0),
                };
                DockPanel.SetDock(rightMeta, Dock.Right);
                footRow.Children.Add(rightMeta);
                footRow.Children.Add(new TextBlock
                {
                    Text = topProjName is not null
                        ? topProjName + (projs.Length > 1 ? $" (+{projs.Length - 1})" : "")
                        : "Sin actividad local atribuida",
                    Foreground = muted,
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                bs.Children.Add(footRow);
            }

            bCard.Child = bs;
            leftWrap.Children.Add(bCard);
        }

        Grid.SetColumn(leftWrap, 0);
        splitGrid.Children.Add(leftWrap);

        // ----- RIGHT PANE: Selected Block Inspector (Paginated Prompts, ZERO nested ScrollViewer) -----
        var rightWrap = new StackPanel();
        var rightTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 7) };
        rightTitleRow.Children.Add(UiIcons.Make(UiIcons.Chat, 13, accent, 1.6, new Thickness(0, 0, 6, 0)));
        rightTitleRow.Children.Add(new TextBlock
        {
            Text = hasProjectFilter
                ? $"3. CHATS Y PROMPTS DE «{projectFilter}» EN EL BLOQUE"
                : "3. PROYECTOS, CHATS Y PROMPTS DEL BLOQUE",
            Foreground = muted,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        rightWrap.Children.Add(rightTitleRow);

        var detailCard = new Border
        {
            Background = surfaceAlt,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(15, 13, 15, 14),
        };
        var ds = new StackPanel();

        var preferWeekly = activeEntry.IsDirectWeek;
        JsonElement[] projects;

        if (activeEntry.IsDirectWeek)
        {
            projects = activeEntry.Block.Rows("directProjects").Where(ProjectMatches).ToArray();
            ds.Children.Add(new TextBlock
            {
                Text = $"Actividad semanal · {FormatShortWeekRange(activeEntry.Block.Date("startsAt"), activeEntry.Block.Date("endsAt"))}",
                Foreground = primary,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10),
            });
        }
        else
        {
            var b5 = activeEntry.Block;
            projects = b5.Rows("projects").Where(ProjectMatches).ToArray();
            var used = b5.Number("usedPct") ?? 0;
            var attr = Math.Min(used, hasProjectFilter
                ? projects.Sum(p => p.Number("drop5h") ?? 0)
                : (b5.Number("attributedDropPp") ?? 0));
            var wDrop = b5.Number("weekDropPp");
            var bActive = b5.Get("active").ValueKind == JsonValueKind.True;
            var bColor = PctBrush(used, weekPool == "claude_gpt" ? purple : accent, warn, danger);

            var hDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var bigPct = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bigPct.Children.Add(new TextBlock
            {
                Text = Percent(hasProjectFilter ? attr : used),
                Foreground = bColor,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
            });
            if (wDrop is > 0 && !hasProjectFilter)
            {
                bigPct.Children.Add(new TextBlock
                {
                    Text = $"  (sem. -{Percent(wDrop)})",
                    Foreground = muted,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 3),
                });
            }
            DockPanel.SetDock(bigPct, Dock.Right);
            hDock.Children.Add(bigPct);

            var titleCol = new StackPanel();
            titleCol.Children.Add(new TextBlock
            {
                Text = $"Bloque 5 h · {Format5hRange(b5.Date("startsAt"), b5.Date("endsAt"))}" + (bActive ? " · En curso" : ""),
                Foreground = primary,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            });
            var unattr = Math.Max(0, used - attr);
            titleCol.Children.Add(new TextBlock
            {
                Text = hasProjectFilter
                    ? $"Consumo atribuido a «{projectFilter}»: {Percent(attr)} de {Percent(used)} del bloque"
                    : attr > 0
                        ? unattr >= 2.0
                            ? $"Atribuido a prompts locales: {Percent(attr)} · Otros/compartidos: {Percent(unattr)}"
                            : $"Atribuido a prompts locales: {Percent(attr)} de {Percent(used)}"
                        : "Sin prompts locales aislados en este bloque (uso compartido, parcial o en otro dispositivo).",
                Foreground = muted,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
            hDock.Children.Add(titleCol);
            ds.Children.Add(hDock);
            ds.Children.Add(BuildStackedBlockBar(attr, used, bColor, trackBg));
            ds.Children.Add(new Border { Height = 1, Background = border, Margin = new Thickness(0, 12, 0, 11) });
        }

        RenderProjectsAndPrompts(ds, projects, preferWeekly, selection, onSelectionChanged, onOpenChat,
            surface, surfaceAlt, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

        detailCard.Child = ds;
        rightWrap.Children.Add(detailCard);
        Grid.SetColumn(rightWrap, 2);
        splitGrid.Children.Add(rightWrap);

        container.Children.Add(splitGrid);
    }

    private static void RenderProjectsAndPrompts(
        StackPanel ds,
        JsonElement[] projects,
        bool preferWeekly,
        HierarchySelectionState selection,
        Action onSelectionChanged,
        Action<string>? onOpenChat,
        Brush surface,
        Brush surfaceAlt,
        Brush surfaceTint,
        Brush border,
        Brush muted,
        Brush primary,
        Brush accent,
        Brush teal,
        Brush warn,
        Brush trackBg)
    {
        var mergedSlices = new Dictionary<string, (string FilterKey, string? SessionRef, string Project, string ChatTitle, double Drop5h, bool Has5h, double DropWeek, bool HasWeek, long Prompts, List<JsonElement> Items)>();
        foreach (var proj in projects)
        {
            var projName = proj.Text("project") ?? "Sin proyecto";
            foreach (var chat in proj.Rows("chats"))
            {
                var chatTitle = chat.Text("title") ?? "Chat local";
                var sessionRef = chat.Text("session");
                var key = $"{projName}|{sessionRef ?? chatTitle}";
                var d5 = chat.Number("drop5h");
                var dw = chat.Number("dropWeek");
                var prm = chat.Count("prompts") ?? 0;
                var items = chat.Rows("items").ToArray();
                if (mergedSlices.TryGetValue(key, out var existing))
                {
                    existing.Items.AddRange(items);
                    mergedSlices[key] = (key, existing.SessionRef ?? sessionRef, projName, chatTitle,
                        existing.Drop5h + (d5 ?? 0), existing.Has5h || d5.HasValue,
                        existing.DropWeek + (dw ?? 0), existing.HasWeek || dw.HasValue,
                        existing.Prompts + prm, existing.Items);
                }
                else
                {
                    mergedSlices[key] = (key, sessionRef, projName, chatTitle,
                        d5 ?? 0, d5.HasValue, dw ?? 0, dw.HasValue, prm, [.. items]);
                }
            }
        }
        var chatSlices = mergedSlices.Values
            .Select(v => (v.FilterKey, v.SessionRef, v.Project, v.ChatTitle,
                Drop5h: v.Has5h ? (double?)Math.Min(100, v.Drop5h) : null,
                DropWeek: v.HasWeek ? (double?)Math.Min(100, v.DropWeek) : null,
                v.Prompts, Items: v.Items.ToArray()))
            .OrderByDescending(v => (preferWeekly ? v.DropWeek : v.Drop5h) ?? -1)
            .ThenByDescending(v => v.Prompts)
            .ToList();

        if (chatSlices.Count == 0)
        {
            ds.Children.Add(new TextBlock
            {
                Text = "No hay prompts registrados para mostrar en este bloque.",
                Foreground = muted,
                FontSize = 12,
                Margin = new Thickness(2, 4, 0, 4),
            });
            return;
        }

        // Clickable Project + Chat Pills + "Abrir chat" drill-down action
        var pillWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };

        if (chatSlices.Count > 1)
        {
            var allSelected = string.IsNullOrEmpty(selection.ChatFilterKey);
            var allChip = new Border
            {
                Background = allSelected ? accent : surface,
                BorderBrush = allSelected ? accent : border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 7, 7),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = $"Todos ({chatSlices.Count} chats)",
                    Foreground = allSelected ? Brushes.White : primary,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            allChip.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.ChatFilterKey is null) return;
                selection.ChatFilterKey = null;
                selection.PromptPage = 0;
                onSelectionChanged();
            };
            pillWrap.Children.Add(allChip);
        }

        foreach (var slice in chatSlices)
        {
            var isChipSel = chatSlices.Count == 1 || slice.FilterKey == selection.ChatFilterKey;
            var chip = new Border
            {
                Background = isChipSel ? surfaceTint : surface,
                BorderBrush = isChipSel ? accent : border,
                BorderThickness = new Thickness(isChipSel ? 1.5 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 7, 7),
                Cursor = chatSlices.Count > 1 ? Cursors.Hand : Cursors.Arrow,
                MaxWidth = 360,
            };
            if (chatSlices.Count > 1)
            {
                var capturedFilter = slice.FilterKey;
                chip.MouseLeftButtonUp += (_, _) =>
                {
                    selection.ChatFilterKey = selection.ChatFilterKey == capturedFilter ? null : capturedFilter;
                    selection.PromptPage = 0;
                    onSelectionChanged();
                };
            }

            var cs = new StackPanel();
            var line1 = new DockPanel();
            var dText = FormatDropBadge(slice.Drop5h, slice.DropWeek, preferWeekly);
            var dropLbl = new TextBlock
            {
                Text = dText,
                Foreground = preferWeekly ? teal : accent,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(dropLbl, Dock.Right);
            line1.Children.Add(dropLbl);
            line1.Children.Add(new TextBlock
            {
                Text = slice.ChatTitle,
                Foreground = primary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            cs.Children.Add(line1);

            var line2 = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            if (onOpenChat is not null && !string.IsNullOrEmpty(slice.SessionRef))
            {
                var openLink = new TextBlock
                {
                    Text = "Abrir chat →",
                    Foreground = accent,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Ver el detalle completo de este chat y todos sus bloques",
                };
                var capturedSession = slice.SessionRef;
                openLink.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    onOpenChat(capturedSession);
                };
                DockPanel.SetDock(openLink, Dock.Right);
                line2.Children.Add(openLink);
            }
            line2.Children.Add(new TextBlock
            {
                Text = $"{slice.Project} · {Number(slice.Prompts)} {(slice.Prompts == 1 ? "prompt" : "prompts")}",
                Foreground = muted,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            cs.Children.Add(line2);
            chip.Child = cs;
            pillWrap.Children.Add(chip);
        }
        ds.Children.Add(pillWrap);

        // Collect prompts for active filter and paginate cleanly (ZERO nested scrollbars!)
        var visibleSlices = string.IsNullOrEmpty(selection.ChatFilterKey)
            ? chatSlices
            : chatSlices.Where(s => s.FilterKey == selection.ChatFilterKey).ToList();
        if (visibleSlices.Count == 0) visibleSlices = chatSlices;

        var flatPrompts = visibleSlices
            .SelectMany(s => s.Items.Select(item => (Slice: s, Item: item)))
            .OrderByDescending(x => (preferWeekly ? x.Item.Number("dropWeek") : x.Item.Number("drop5h")) ?? -1)
            .ThenByDescending(x => x.Item.Date("at") ?? DateTimeOffset.MinValue)
            .ToArray();

        var totalPromptPages = Math.Max(1, (int)Math.Ceiling(flatPrompts.Length / (double)PromptsPerPage));
        selection.PromptPage = Math.Clamp(selection.PromptPage, 0, totalPromptPages - 1);
        var pagedPrompts = flatPrompts.Skip(selection.PromptPage * PromptsPerPage).Take(PromptsPerPage).ToArray();

        var maxPromptDrop = flatPrompts
            .Select(x => (preferWeekly ? x.Item.Number("dropWeek") : x.Item.Number("drop5h")) ?? 0)
            .DefaultIfEmpty(0)
            .Max();

        foreach (var (slice, item) in pagedPrompts)
        {
            var atStr = item.Date("at") is { } dt ? dt.ToLocalTime().ToString("dd/MM HH:mm", Locale) : "—";
            var rawPreview = item.Text("preview") ?? "Prompt sin vista previa";
            var cleanPreview = CleanPromptPreview(rawPreview);
            var model = item.Text("model") ?? "—";
            var effRaw = item.Text("effort");
            var eff = effRaw is null or "" or "unspecified" ? "" : $" ({EffortLabel(effRaw)})";
            var steps = item.Count("steps") ?? 0;
            var tokens = item.Count("tokens") ?? 0;
            var pd5 = item.Number("drop5h");
            var pdw = item.Number("dropWeek");
            var st5 = item.Text("status5h");

            var mainDrop = preferWeekly ? pdw : pd5;
            var dropText = FormatPromptDrop(pd5, pdw, st5, preferWeekly);
            var isHigh = mainDrop is >= 10;
            var barFill = isHigh ? warn : (preferWeekly ? teal : accent);

            var rowCard = new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 6),
                ToolTip = rawPreview,
            };
            var rowStack = new StackPanel();

            var rTop = new DockPanel();
            var rightGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            if (maxPromptDrop > 0 && mainDrop is > 0)
            {
                var relPct = Math.Clamp(100.0 * mainDrop.Value / maxPromptDrop, 8, 100);
                var mini = BuildMiniBar(relPct, barFill, trackBg, height: 6);
                mini.Width = 58;
                mini.Margin = new Thickness(0, 0, 8, 0);
                mini.VerticalAlignment = VerticalAlignment.Center;
                rightGroup.Children.Add(mini);
            }
            rightGroup.Children.Add(new TextBlock
            {
                Text = dropText,
                Foreground = mainDrop is > 0 ? barFill : muted,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                MinWidth = 72,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });
            DockPanel.SetDock(rightGroup, Dock.Right);
            rTop.Children.Add(rightGroup);

            rTop.Children.Add(new TextBlock
            {
                Text = cleanPreview,
                Foreground = primary,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            rowStack.Children.Add(rTop);

            var metaParts = new List<string> { atStr, $"{model}{eff}", $"{Number(steps)} {(steps == 1 ? "paso" : "pasos")}" };
            if (tokens > 0) metaParts.Add(ShortNumber(tokens) + " tok");
            if (visibleSlices.Count > 1) metaParts.Add(slice.ChatTitle);
            rowStack.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metaParts),
                Foreground = muted,
                FontSize = 10.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            rowCard.Child = rowStack;
            ds.Children.Add(rowCard);
        }

        if (totalPromptPages > 1)
        {
            var foot = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var pPager = BuildPager(selection.PromptPage, totalPromptPages,
                () => { selection.PromptPage--; onSelectionChanged(); },
                () => { selection.PromptPage++; onSelectionChanged(); },
                surface, border, primary, muted);
            DockPanel.SetDock(pPager, Dock.Right);
            foot.Children.Add(pPager);
            var startIdx = selection.PromptPage * PromptsPerPage + 1;
            var endIdx = Math.Min(flatPrompts.Length, startIdx + pagedPrompts.Length - 1);
            foot.Children.Add(new TextBlock
            {
                Text = $"Mostrando {startIdx}–{endIdx} de {Number(flatPrompts.Length)} prompts",
                Foreground = muted,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            });
            ds.Children.Add(foot);
        }
    }

    internal static StackPanel BuildPager(int page, int totalPages, Action onPrev, Action onNext, Brush bg, Brush border, Brush primary, Brush muted)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var prevBtn = MakePagerButton("‹ Anterior", page > 0, bg, border, primary, onPrev);
        var label = new TextBlock
        {
            Text = $"{page + 1} / {totalPages}",
            Foreground = muted,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
        };
        var nextBtn = MakePagerButton("Siguiente ›", page + 1 < totalPages, bg, border, primary, onNext);
        panel.Children.Add(prevBtn);
        panel.Children.Add(label);
        panel.Children.Add(nextBtn);
        return panel;
    }

    private static Border MakePagerButton(string text, bool enabled, Brush bg, Brush border, Brush primary, Action onClick)
    {
        var b = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            Opacity = enabled ? 1.0 : 0.4,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            Child = new TextBlock { Text = text, Foreground = primary, FontSize = 11, FontWeight = FontWeights.SemiBold },
        };
        if (enabled) b.MouseLeftButtonUp += (_, _) => onClick();
        return b;
    }

    internal static string WeekKey(JsonElement wk) => $"wk:{wk.Text("pool")}:{wk.Text("endsAt")}";
    internal static string BlockKey(JsonElement b5) => $"b5:{b5.Text("pool")}:{b5.Text("endsAt")}";

    internal static Grid BuildMiniBar(double pct, Brush fillBrush, Brush trackBg, double height)
    {
        var host = new Grid { Height = height };
        host.Children.Add(new Border { Background = trackBg, CornerRadius = new CornerRadius(height / 2) });
        if (pct > 0)
        {
            var ratio = Math.Clamp(pct / 100.0, 0.03, 1.0);
            var fg = new Grid();
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1 - ratio), GridUnitType.Star) });
            var fill = new Border { Background = fillBrush, CornerRadius = new CornerRadius(height / 2) };
            Grid.SetColumn(fill, 0);
            fg.Children.Add(fill);
            host.Children.Add(fg);
        }
        return host;
    }

    private static Grid BuildStackedBlockBar(double attributedPct, double totalUsedPct, Brush mainBrush, Brush trackBg)
    {
        var host = new Grid { Height = 10, Margin = new Thickness(0, 4, 0, 0) };
        host.Children.Add(new Border { Background = trackBg, CornerRadius = new CornerRadius(5) });
        var total = Math.Clamp(totalUsedPct / 100.0, 0, 1);
        var attr = Math.Clamp(attributedPct / 100.0, 0, total);
        var other = Math.Max(0, total - attr);
        var rem = Math.Max(0, 1 - total);
        if (total > 0)
        {
            var grid = new Grid();
            if (attr > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(attr, GridUnitType.Star) });
            if (other > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(other, GridUnitType.Star) });
            if (rem > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rem, GridUnitType.Star) });
            var col = 0;
            if (attr > 0)
            {
                var b = new Border
                {
                    Background = mainBrush,
                    CornerRadius = other > 0 ? new CornerRadius(5, 0, 0, 5) : new CornerRadius(5),
                    ToolTip = $"Atribuido a prompts locales: {Percent(attributedPct)}",
                };
                Grid.SetColumn(b, col++);
                grid.Children.Add(b);
            }
            if (other > 0)
            {
                var soft = mainBrush.Clone();
                soft.Opacity = 0.32;
                soft.Freeze();
                var b = new Border
                {
                    Background = soft,
                    CornerRadius = attr > 0 ? new CornerRadius(0, 5, 5, 0) : new CornerRadius(5),
                    ToolTip = $"Resto del bloque (turnos compartidos, parciales u otro dispositivo): {Percent(totalUsedPct - attributedPct)}",
                };
                Grid.SetColumn(b, col);
                grid.Children.Add(b);
            }
            host.Children.Add(grid);
        }
        return host;
    }

    private static string PoolLabel(string pool) => pool switch
    {
        "gemini" => "Gemini",
        "claude_gpt" => "Claude/GPT",
        _ => "Codex",
    };

    internal static Brush PctBrush(double? pct, Brush normal, Brush warn, Brush danger) => pct switch
    {
        >= 90 => danger,
        >= 70 => warn,
        _ => normal,
    };

    private static string FormatShortWeekRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Semana";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return $"{s:dd/MM} → {e:dd/MM}";
    }

    private static string Format5hRange(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!start.HasValue || !end.HasValue) return "Bloque";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        return s.Date == e.Date ? $"{s:dd/MM}  {s:HH:mm} → {e:HH:mm}" : $"{s:dd/MM HH:mm} → {e:dd/MM HH:mm}";
    }

    private static string FormatDropBadge(double? d5, double? dw, bool preferWeekly)
    {
        if (preferWeekly) return dw.HasValue ? $"-{Percent(dw)} sem." : "—";
        if (d5 is > 0) return $"-{Percent(d5)}" + (dw is > 0 ? $" · -{Percent(dw)} s." : "");
        if (dw is > 0) return $"-{Percent(dw)} sem.";
        return "0 %";
    }

    private static string FormatPromptDrop(double? d5, double? dw, string? status5h, bool preferWeekly)
    {
        if (preferWeekly)
            return dw is > 0 ? $"-{Percent(dw)} sem." : dw == 0 ? "0 %" : "—";
        if (d5 is > 0)
            return $"-{Percent(d5)}" + (dw is > 0 ? $" ({Percent(dw)} s.)" : "");
        if (d5 == 0) return "0 %";
        return status5h switch
        {
            "shared" => "Compartida",
            "partial" => "Parcial",
            _ => dw is > 0 ? $"-{Percent(dw)} s." : "—",
        };
    }
}
