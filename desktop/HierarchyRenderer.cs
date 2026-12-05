using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Tracks user selection and coherent pagination inside the Timeline Windows Explorer across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public string? ChatFilterKey { get; set; } // null = all chats in selected window
    public PaginatorState WeekPager { get; } = new(6);
    public PaginatorState BlockPager { get; } = new(8);
    public PaginatorState PromptPager { get; } = new(15);

    public void ResetAll()
    {
        WeekKey = null;
        BlockKey = null;
        ChatFilterKey = null;
        WeekPager.Reset();
        BlockPager.Reset();
        PromptPager.Reset();
    }
}

/// <summary>
/// Clean, compact Master-Detail explorer for quota windows (zero horizontal/nested scrollbars):
/// - Compact week strip (1-line summary when only 1 week exists; compact pills up to 6/page when multiple).
/// - Standard plans: Left (5 h windows, 8/16/32 per page) + Right (Selected window detail, chat chips, paginated prompts 15/30/50).
/// - Weekly-only plans: Full-width detail directly under the selected week (5 h layer omitted completely).
/// </summary>
internal static class HierarchyRenderer
{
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

        var weekList = hasProjectFilter
            ? rawWeeks.Where(w =>
                w.Rows("blocks5h").Any(b => b.Rows("projects").Any(ProjectMatches))
                || w.Rows("directProjects").Any(ProjectMatches)).ToArray()
            : rawWeeks;

        emptyLabel.Text = hasProjectFilter
            ? $"No hay ventanas registradas para el proyecto «{projectFilter}» en este período."
            : "Todavía no hay ventanas registradas en este período.";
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
        var selectedWeekIndex = Array.FindIndex(weekList, w => WeekKey(w) == selection.WeekKey);
        if (selectedWeekIndex < 0)
        {
            selectedWeekIndex = Array.FindIndex(weekList, w =>
                w.Rows("blocks5h").Any(b => b.Rows("projects").Any(ProjectMatches) && (b.Count("prompts") ?? 0) > 0)
                || w.Rows("directProjects").Any(ProjectMatches));
            if (selectedWeekIndex < 0) selectedWeekIndex = 0;
            selection.WeekKey = WeekKey(weekList[selectedWeekIndex]);
            selection.BlockKey = null;
            selection.ChatFilterKey = null;
            selection.BlockPager.Reset();
            selection.PromptPager.Reset();
        }
        var selectedWeek = weekList[selectedWeekIndex];

        // =========================================================================
        // 1. COMPACT WEEK SELECTOR BAR (1-line banner if 1 week; compact pills up to 6/page)
        // =========================================================================
        if (weekList.Length == 1)
        {
            container.Children.Add(BuildSingleWeekCompactBar(
                selectedWeek, weeklyOnly, hasProjectFilter, projectFilter, ProjectMatches,
                showPoolBadge, surfaceAlt, border, primary, muted, accent, teal, purple, warn, danger, trackBg));
        }
        else
        {
            var (pagedWeeks, totalWeekPages, _, _) = selection.WeekPager.Slice(weekList);
            var weekHeader = new DockPanel { Margin = new Thickness(2, 0, 0, 7) };
            if (totalWeekPages > 1)
            {
                var wp = Paginator.BuildCompact(selection.WeekPager.Page, totalWeekPages, p =>
                {
                    selection.WeekPager.Page = p;
                    onSelectionChanged();
                });
                DockPanel.SetDock(wp, Dock.Right);
                weekHeader.Children.Add(wp);
            }
            var weekTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            weekTitleRow.Children.Add(UiIcons.Make(UiIcons.Calendar, 13, teal, 1.6, new Thickness(0, 0, 6, 0)));
            weekTitleRow.Children.Add(new TextBlock
            {
                Text = hasProjectFilter
                    ? $"SEMANAS CON ACTIVIDAD EN «{projectFilter}» ({weekList.Length})"
                    : $"SEMANAS DEL PERÍODO ({weekList.Length})",
                Foreground = muted,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            weekHeader.Children.Add(weekTitleRow);
            container.Children.Add(weekHeader);

            var weekWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (var wk in pagedWeeks)
            {
                var wkKey = WeekKey(wk);
                var isSelected = wkKey == selection.WeekKey;
                var active = wk.Get("active").ValueKind == JsonValueKind.True;
                var pool = wk.Text("pool") ?? "codex";
                var used = wk.Number("usedPct");
                var visibleBlocks = wk.Rows("blocks5h").Where(b => !hasProjectFilter || b.Rows("projects").Any(ProjectMatches)).ToArray();
                var promptsCount = hasProjectFilter
                    ? visibleBlocks.SelectMany(b => b.Rows("projects").Where(ProjectMatches)).Sum(p => p.Count("prompts") ?? 0)
                      + wk.Rows("directProjects").Where(ProjectMatches).Sum(p => p.Count("prompts") ?? 0)
                    : (wk.Count("prompts") ?? 0);
                var barColor = PctBrush(used, pool == "claude_gpt" ? purple : teal, warn, danger);

                var pill = new Border
                {
                    Background = isSelected ? surfaceTint : surfaceAlt,
                    BorderBrush = isSelected ? accent : border,
                    BorderThickness = new Thickness(isSelected ? 1.6 : 1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 8, 6),
                    MinWidth = 175,
                    Cursor = Cursors.Hand,
                };
                var capturedKey = wkKey;
                pill.MouseLeftButtonUp += (_, _) =>
                {
                    if (selection.WeekKey == capturedKey) return;
                    selection.WeekKey = capturedKey;
                    selection.BlockKey = null;
                    selection.ChatFilterKey = null;
                    selection.BlockPager.Reset();
                    selection.PromptPager.Reset();
                    onSelectionChanged();
                };

                var st = new StackPanel();
                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                if (active)
                {
                    var badge = new Border
                    {
                        Background = accent,
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(6, 0, 0, 0),
                        Child = new TextBlock { Text = "ACTUAL", Foreground = Brushes.White, FontSize = 8.5, FontWeight = FontWeights.Bold },
                    };
                    DockPanel.SetDock(badge, Dock.Right);
                    topRow.Children.Add(badge);
                }
                else if (showPoolBadge)
                {
                    var pl = new TextBlock { Text = PoolLabel(pool), Foreground = muted, FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
                    DockPanel.SetDock(pl, Dock.Right);
                    topRow.Children.Add(pl);
                }
                topRow.Children.Add(new TextBlock
                {
                    Text = FormatShortWeekRange(wk.Date("startsAt"), wk.Date("endsAt")),
                    Foreground = primary,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                });
                st.Children.Add(topRow);

                var botRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var meta = new TextBlock
                {
                    Text = !weeklyOnly && visibleBlocks.Length > 0
                        ? $"{visibleBlocks.Length} vent. · {Number(promptsCount)} pr."
                        : $"{Number(promptsCount)} pr.",
                    Foreground = muted,
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(8, 0, 0, 1),
                };
                DockPanel.SetDock(meta, Dock.Right);
                botRow.Children.Add(meta);
                botRow.Children.Add(new TextBlock
                {
                    Text = used.HasValue ? Percent(used) : "—",
                    Foreground = used.HasValue ? barColor : muted,
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                });
                st.Children.Add(botRow);
                st.Children.Add(BuildMiniBar(used ?? 0, barColor, trackBg, height: 4));

                pill.Child = st;
                weekWrap.Children.Add(pill);
            }
            container.Children.Add(weekWrap);
        }

        // =========================================================================
        // 2. SELECTED WEEK INSPECTOR (Direct full-width for weekly-only, or clean 2-col split)
        // =========================================================================
        var blocks5h = weeklyOnly
            ? []
            : selectedWeek.Rows("blocks5h").Where(b => !hasProjectFilter || b.Rows("projects").Any(ProjectMatches)).ToArray();
        var directProjects = selectedWeek.Rows("directProjects").Where(ProjectMatches).ToArray();
        var weekPool = selectedWeek.Text("pool") ?? "codex";

        if (weeklyOnly && directProjects.Length == 0)
            directProjects = selectedWeek.Rows("blocks5h").SelectMany(b => b.Rows("projects").Where(ProjectMatches)).ToArray();

        if (weeklyOnly || blocks5h.Length == 0)
        {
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
                FontSize = 21,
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
                        ? $"Prompts locales medidos: {Percent(wAttr)} · Sin aislar / otros: {Percent(unattr)}"
                        : $"Prompts locales medidos: {Percent(wAttr)} de {Percent(wUsed)}"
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
                surface, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

            weekCard.Child = ws;
            container.Children.Add(weekCard);
            return;
        }

        // Build selectable left-pane entries (5h windows + optional "Solo semanal" entry)
        var entries = new List<(string Key, bool IsDirectWeek, JsonElement Block)>();
        foreach (var b5 in blocks5h)
            entries.Add((BlockKey(b5), false, b5));
        if (directProjects.Length > 0)
            entries.Add(("__direct_week__", true, selectedWeek));

        var activeIndex = entries.FindIndex(e => e.Key == selection.BlockKey);
        if (activeIndex < 0)
        {
            activeIndex = entries.FindIndex(e => e.IsDirectWeek || (e.Block.Count("prompts") ?? 0) > 0);
            if (activeIndex < 0) activeIndex = 0;
            selection.BlockKey = entries[activeIndex].Key;
            selection.ChatFilterKey = null;
            selection.PromptPager.Reset();
        }
        var activeEntry = entries[activeIndex];

        var (pagedEntries, totalBlockPages, bStart, bEnd) = selection.BlockPager.Slice(entries);

        var splitGrid = new Grid();
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.35, GridUnitType.Star), MinWidth = 260 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.65, GridUnitType.Star) });

        // ----- LEFT PANE: Coherently Paginated 5-Hour Windows (8/16/32 per page) -----
        var leftWrap = new StackPanel();
        var leftTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 7) };
        leftTitleRow.Children.Add(UiIcons.Make(UiIcons.Clock, 13, accent, 1.6, new Thickness(0, 0, 6, 0)));
        leftTitleRow.Children.Add(new TextBlock
        {
            Text = $"VENTANAS DE 5 HORAS ({blocks5h.Length})",
            Foreground = muted,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        leftWrap.Children.Add(leftTitleRow);

        foreach (var entry in pagedEntries)
        {
            var isSel = entry.Key == activeEntry.Key;
            var bCard = new Border
            {
                Background = isSel ? surfaceTint : surfaceAlt,
                BorderBrush = isSel ? accent : border,
                BorderThickness = new Thickness(isSel ? 1.7 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = Cursors.Hand,
            };
            var capturedBlockKey = entry.Key;
            bCard.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.BlockKey == capturedBlockKey) return;
                selection.BlockKey = capturedBlockKey;
                selection.ChatFilterKey = null;
                selection.PromptPager.Reset();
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
                    FontSize = 14.5,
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
                bs.Children.Add(BuildMiniBar(used, bColor, trackBg, height: 4.5));

                var footRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                var rightMeta = new TextBlock
                {
                    Text = (pCount > 0 ? $"{Number(pCount)} pr." : "sin pr.") + (wDrop is > 0 ? $" · -{Percent(wDrop)} sem." : ""),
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

        if (entries.Count > Paginator.BlockListSizes[0])
        {
            var leftPagerBar = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var leftControls = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(leftControls, Dock.Right);
            leftPagerBar.Children.Add(leftControls);
            var leftInfo = new TextBlock { Foreground = muted, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
            leftPagerBar.Children.Add(leftInfo);
            Paginator.RenderBar(leftPagerBar, leftControls, leftInfo, entries.Count, selection.BlockPager,
                totalBlockPages > 1 ? Paginator.BlockListSizes : [selection.BlockPager.PageSize], onSelectionChanged);
            leftWrap.Children.Add(leftPagerBar);
        }

        Grid.SetColumn(leftWrap, 0);
        splitGrid.Children.Add(leftWrap);

        // ----- RIGHT PANE: Selected Window Inspector (Paginated Prompts 15/30/50) -----
        var rightWrap = new StackPanel();
        var rightTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 7) };
        rightTitleRow.Children.Add(UiIcons.Make(UiIcons.Chat, 13, accent, 1.6, new Thickness(0, 0, 6, 0)));
        rightTitleRow.Children.Add(new TextBlock
        {
            Text = hasProjectFilter
                ? $"DETALLE EN «{projectFilter}»"
                : "DETALLE DE LA VENTANA SELECCIONADA",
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
                FontSize = 21,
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
                Text = $"Ventana 5 h · {Format5hRange(b5.Date("startsAt"), b5.Date("endsAt"))}" + (bActive ? " · En curso" : ""),
                Foreground = primary,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            });
            var unattr = Math.Max(0, used - attr);
            titleCol.Children.Add(new TextBlock
            {
                Text = hasProjectFilter
                    ? $"Consumo atribuido a «{projectFilter}»: {Percent(attr)} de {Percent(used)} de esta ventana"
                    : attr > 0
                        ? unattr >= 2.0
                            ? $"Prompts locales medidos: {Percent(attr)} · Sin aislar / otros dispositivos: {Percent(unattr)}"
                            : $"Prompts locales medidos: {Percent(attr)} de {Percent(used)}"
                        : "Sin prompts locales aislados en esta ventana (actividad simultánea, parcial o desde otro dispositivo).",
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
            surface, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

        detailCard.Child = ds;
        rightWrap.Children.Add(detailCard);
        Grid.SetColumn(rightWrap, 2);
        splitGrid.Children.Add(rightWrap);

        container.Children.Add(splitGrid);
    }

    private static Border BuildSingleWeekCompactBar(
        JsonElement wk,
        bool weeklyOnly,
        bool hasProjectFilter,
        string? projectFilter,
        Func<JsonElement, bool> projectMatches,
        bool showPoolBadge,
        Brush surfaceAlt,
        Brush border,
        Brush primary,
        Brush muted,
        Brush accent,
        Brush teal,
        Brush purple,
        Brush warn,
        Brush danger,
        Brush trackBg)
    {
        var active = wk.Get("active").ValueKind == JsonValueKind.True;
        var pool = wk.Text("pool") ?? "codex";
        var used = wk.Number("usedPct");
        var visibleBlocks = wk.Rows("blocks5h").Where(b => !hasProjectFilter || b.Rows("projects").Any(projectMatches)).ToArray();
        var promptsCount = hasProjectFilter
            ? visibleBlocks.SelectMany(b => b.Rows("projects").Where(projectMatches)).Sum(p => p.Count("prompts") ?? 0)
              + wk.Rows("directProjects").Where(projectMatches).Sum(p => p.Count("prompts") ?? 0)
            : (wk.Count("prompts") ?? 0);
        var barColor = PctBrush(used, pool == "claude_gpt" ? purple : teal, warn, danger);

        var bar = new Border
        {
            Background = surfaceAlt,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(13, 9, 13, 9),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var dock = new DockPanel();

        var rightGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (used.HasValue)
        {
            var mini = BuildMiniBar(used.Value, barColor, trackBg, height: 6);
            mini.Width = 110;
            mini.Margin = new Thickness(0, 0, 10, 0);
            mini.VerticalAlignment = VerticalAlignment.Center;
            rightGroup.Children.Add(mini);
            rightGroup.Children.Add(new TextBlock
            {
                Text = $"{Percent(used)} semanal",
                Foreground = barColor,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        DockPanel.SetDock(rightGroup, Dock.Right);
        dock.Children.Add(rightGroup);

        var leftGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftGroup.Children.Add(UiIcons.Make(UiIcons.Calendar, 14, teal, 1.6, new Thickness(0, 0, 8, 0)));
        leftGroup.Children.Add(new TextBlock
        {
            Text = $"Semana {FormatShortWeekRange(wk.Date("startsAt"), wk.Date("endsAt"))}",
            Foreground = primary,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (active)
        {
            leftGroup.Children.Add(new Border
            {
                Background = accent,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "EN CURSO", Foreground = Brushes.White, FontSize = 8.5, FontWeight = FontWeights.Bold },
            });
        }
        var metaParts = new List<string>();
        if (showPoolBadge) metaParts.Add(PoolLabel(pool));
        if (!weeklyOnly && visibleBlocks.Length > 0) metaParts.Add($"{visibleBlocks.Length} {(visibleBlocks.Length == 1 ? "ventana 5 h" : "ventanas 5 h")}");
        metaParts.Add($"{Number(promptsCount)} prompts");
        if (hasProjectFilter) metaParts.Add($"Proyecto: {projectFilter}");
        leftGroup.Children.Add(new TextBlock
        {
            Text = " · " + string.Join(" · ", metaParts),
            Foreground = muted,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        });
        dock.Children.Add(leftGroup);

        bar.Child = dock;
        return bar;
    }

    private static void RenderProjectsAndPrompts(
        StackPanel ds,
        JsonElement[] projects,
        bool preferWeekly,
        HierarchySelectionState selection,
        Action onSelectionChanged,
        Action<string>? onOpenChat,
        Brush surface,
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
                Text = "No hay prompts registrados para mostrar en esta ventana.",
                Foreground = muted,
                FontSize = 12,
                Margin = new Thickness(2, 4, 0, 4),
            });
            return;
        }

        // Clean Chat Filter Chips with explicit "Abrir chat →" drill-down action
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
                selection.PromptPager.Reset();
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
                MaxWidth = 380,
            };
            if (chatSlices.Count > 1)
            {
                var capturedFilter = slice.FilterKey;
                chip.MouseLeftButtonUp += (_, _) =>
                {
                    selection.ChatFilterKey = selection.ChatFilterKey == capturedFilter ? null : capturedFilter;
                    selection.PromptPager.Reset();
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
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(10, 0, 0, 0),
                    ToolTip = "Ver el detalle completo de este chat y todos sus prompts",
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
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            cs.Children.Add(line2);
            chip.Child = cs;
            pillWrap.Children.Add(chip);
        }
        ds.Children.Add(pillWrap);

        // Prompts for selected chat filter with coherent 15/30/50 pagination
        var visibleSlices = string.IsNullOrEmpty(selection.ChatFilterKey)
            ? chatSlices
            : chatSlices.Where(s => s.FilterKey == selection.ChatFilterKey).ToList();
        if (visibleSlices.Count == 0) visibleSlices = chatSlices;

        var flatPrompts = visibleSlices
            .SelectMany(s => s.Items.Select(item => (Slice: s, Item: item)))
            .OrderByDescending(x => (preferWeekly ? x.Item.Number("dropWeek") : x.Item.Number("drop5h")) ?? -1)
            .ThenByDescending(x => x.Item.Date("at") ?? DateTimeOffset.MinValue)
            .ToArray();

        var (pagedPrompts, _, _, _) = selection.PromptPager.Slice(flatPrompts);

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

            var canJump = onOpenChat is not null && !string.IsNullOrEmpty(slice.SessionRef);
            var rowCard = new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = canJump ? Cursors.Hand : Cursors.Arrow,
                ToolTip = canJump ? $"{rawPreview}\n\nHacé clic para abrir el chat completo." : rawPreview,
            };
            if (canJump)
            {
                var capturedSession = slice.SessionRef!;
                rowCard.MouseLeftButtonUp += (_, _) => onOpenChat!(capturedSession);
            }
            var rowStack = new StackPanel();

            var rTop = new DockPanel();
            var rightGroup = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            if (maxPromptDrop > 0 && mainDrop is > 0)
            {
                var relPct = Math.Clamp(100.0 * mainDrop.Value / maxPromptDrop, 8, 100);
                var mini = BuildMiniBar(relPct, barFill, trackBg, height: 5.5);
                mini.Width = 54;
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
                Margin = new Thickness(0, 2.5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            rowCard.Child = rowStack;
            ds.Children.Add(rowCard);
        }

        if (flatPrompts.Length > Paginator.TableSizes[0])
        {
            var foot = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(controls, Dock.Right);
            foot.Children.Add(controls);
            var info = new TextBlock { Foreground = muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            foot.Children.Add(info);
            Paginator.RenderBar(foot, controls, info, flatPrompts.Length, selection.PromptPager, Paginator.TableSizes, onSelectionChanged);
            ds.Children.Add(foot);
        }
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
        var host = new Grid { Height = 9, Margin = new Thickness(0, 4, 0, 0) };
        host.Children.Add(new Border { Background = trackBg, CornerRadius = new CornerRadius(4.5) });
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
                    CornerRadius = other > 0 ? new CornerRadius(4.5, 0, 0, 4.5) : new CornerRadius(4.5),
                    ToolTip = $"Prompts locales medidos: {Percent(attributedPct)}",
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
                    CornerRadius = attr > 0 ? new CornerRadius(0, 4.5, 4.5, 0) : new CornerRadius(4.5),
                    ToolTip = $"Resto de la ventana (actividad simultánea, parcial u otro dispositivo): {Percent(totalUsedPct - attributedPct)}",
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
        if (!start.HasValue || !end.HasValue) return "Ventana";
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
