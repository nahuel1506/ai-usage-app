using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Tracks user selection inside the Master-Detail Analytics Explorer across live refreshes.
/// </summary>
internal sealed class HierarchySelectionState
{
    public string? WeekKey { get; set; }
    public string? BlockKey { get; set; }
    public string? ChatFilterKey { get; set; } // null = all chats in selected block
}

/// <summary>
/// Visual Master-Detail explorer for Analytics:
///   Row 1: Horizontal clickable Week cards (0-100% bar + big %).
///   Row 2 (2-column split):
///     Left  (35%): Clickable 5-hour blocks inside the selected week (or Projects for weekly-only plans).
///     Right (65%): Selected block summary (visual attributed/total bar) -> Project/Chat filter pills -> Visual 2-line Prompt list with mini impact bars.
/// Zero deep Russian-doll nested accordions, zero wide horizontal eye-darting.
/// </summary>
internal static class HierarchyRenderer
{
    private static readonly Regex CodexBoilerplate = new(
        @"^#\s*Files mentioned by the user:\s*(?:##\s*[^\n]+)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static void Render(
        StackPanel container,
        TextBlock emptyLabel,
        IEnumerable<JsonElement> weeks,
        HierarchySelectionState selection,
        bool showPoolBadge,
        Action onSelectionChanged,
        bool weeklyOnly = false)
    {
        container.Children.Clear();
        var weekList = weeks.ToArray();
        emptyLabel.Visibility = weekList.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (weekList.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var surfaceTint = (Brush)Application.Current.Resources["BgSurfaceTint"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var borderTint = (Brush)Application.Current.Resources["BorderTint"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var purple = (Brush)Application.Current.Resources["AccentPurple"];
        var warn = (Brush)Application.Current.Resources["AccentAmber"];
        var danger = (Brush)Application.Current.Resources["AccentDanger"];

        // Resolve active selected week (default to most recent week with blocks/prompts, else first)
        var selectedWeek = weekList.FirstOrDefault(w => WeekKey(w) == selection.WeekKey);
        if (selectedWeek.ValueKind != JsonValueKind.Object)
        {
            selectedWeek = weekList.FirstOrDefault(w => w.Rows("blocks5h").Any(b => (b.Count("prompts") ?? 0) > 0) || w.Rows("directProjects").Any());
            if (selectedWeek.ValueKind != JsonValueKind.Object) selectedWeek = weekList[0];
            selection.WeekKey = WeekKey(selectedWeek);
            selection.BlockKey = null;
            selection.ChatFilterKey = null;
        }

        // =========================================================================
        // 1. HORIZONTAL CLICKABLE WEEK CARDS STRIP
        // =========================================================================
        container.Children.Add(new TextBlock
        {
            Text = "1. ELEGÍ UNA SEMANA",
            Foreground = muted,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 0, 6),
        });

        var weekStripScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 14),
        };
        var weekStrip = new StackPanel { Orientation = Orientation.Horizontal };

        foreach (var wk in weekList)
        {
            var wkKey = WeekKey(wk);
            var isSelected = wkKey == selection.WeekKey;
            var active = wk.Get("active").ValueKind == JsonValueKind.True;
            var pool = wk.Text("pool") ?? "codex";
            var used = wk.Number("usedPct");
            var blocksCount = wk.Rows("blocks5h").Count();
            var promptsCount = wk.Count("prompts") ?? 0;
            var barColor = PctBrush(used, pool == "claude_gpt" ? purple : teal, warn, danger);

            var card = new Border
            {
                Width = 218,
                Background = isSelected ? surfaceTint : surfaceAlt,
                BorderBrush = isSelected ? accent : border,
                BorderThickness = new Thickness(isSelected ? 1.8 : 1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 9, 2),
                Cursor = Cursors.Hand,
            };
            var capturedKey = wkKey;
            card.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.WeekKey == capturedKey) return;
                selection.WeekKey = capturedKey;
                selection.BlockKey = null;
                selection.ChatFilterKey = null;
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
                    Padding = new Thickness(6, 1, 6, 1),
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
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            st.Children.Add(topRow);

            var valRow = new DockPanel { Margin = new Thickness(0, 2, 0, 5) };
            var subMeta = new TextBlock
            {
                Text = !weeklyOnly && blocksCount > 0 ? $"{blocksCount} bl. · {Number(promptsCount)} pr." : $"{Number(promptsCount)} pr.",
                Foreground = muted,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6, 0, 0, 2),
            };
            DockPanel.SetDock(subMeta, Dock.Right);
            valRow.Children.Add(subMeta);
            valRow.Children.Add(new TextBlock
            {
                Text = used.HasValue ? Percent(used) : "—",
                Foreground = used.HasValue ? barColor : muted,
                FontSize = 20,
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
            weekStrip.Children.Add(card);
        }
        weekStripScroll.Content = weekStrip;
        container.Children.Add(weekStripScroll);

        // =========================================================================
        // 2. MASTER-DETAIL SPLIT FOR THE SELECTED WEEK (or direct full-width week inspector for weekly-only plans)
        // =========================================================================
        var blocks5h = weeklyOnly ? [] : selectedWeek.Rows("blocks5h").ToArray();
        var directProjects = selectedWeek.Rows("directProjects").ToArray();
        var weekPool = selectedWeek.Text("pool") ?? "codex";

        // When weeklyOnly is active and older history still had blocks5h, merge all projects from the week cleanly
        if (weeklyOnly && directProjects.Length == 0)
        {
            directProjects = selectedWeek.Rows("blocks5h").SelectMany(b => b.Rows("projects")).ToArray();
        }

        // If weekly-only OR this week has no 5h blocks at all, skip the intermediate 5h column completely!
        if (weeklyOnly || blocks5h.Length == 0)
        {
            var weekInspectorWrap = new StackPanel();
            weekInspectorWrap.Children.Add(new TextBlock
            {
                Text = "2. PROYECTOS, CHATS Y PROMPTS DE LA SEMANA",
                Foreground = muted,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(2, 0, 0, 6),
            });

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

            RenderProjectsAndPrompts(ws, directProjects, preferWeekly: true, selection, onSelectionChanged,
                surface, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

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

        if (entries.Count == 0)
        {
            container.Children.Add(new Border
            {
                Background = surfaceAlt,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14),
                Child = new TextBlock
                {
                    Text = "Esta semana no tiene bloques de 5 h ni prompts locales registrados en el período seleccionado.",
                    Foreground = muted,
                    FontSize = 12,
                },
            });
            return;
        }

        var activeEntry = entries.FirstOrDefault(e => e.Key == selection.BlockKey);
        if (string.IsNullOrEmpty(activeEntry.Key))
        {
            // Prefer the most recent block that has local prompts/chats so the right pane opens immediately populated
            activeEntry = entries.FirstOrDefault(e => e.IsDirectWeek || (e.Block.Count("prompts") ?? 0) > 0);
            if (string.IsNullOrEmpty(activeEntry.Key)) activeEntry = entries[0];
            selection.BlockKey = activeEntry.Key;
            selection.ChatFilterKey = null;
        }

        var splitGrid = new Grid();
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.37, GridUnitType.Star), MinWidth = 260 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.63, GridUnitType.Star) });

        // ----- LEFT PANE: 5-Hour Blocks List -----
        var leftWrap = new StackPanel();
        leftWrap.Children.Add(new TextBlock
        {
            Text = blocks5h.Length > 0 ? $"2. BLOQUES DE 5 HORAS ({blocks5h.Length})" : "2. ACTIVIDAD SEMANAL",
            Foreground = muted,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 0, 6),
        });

        var blocksListPanel = new StackPanel();
        foreach (var entry in entries)
        {
            var isSel = entry.Key == activeEntry.Key;
            var bCard = new Border
            {
                Background = isSel ? surfaceTint : surfaceAlt,
                BorderBrush = isSel ? accent : border,
                BorderThickness = new Thickness(isSel ? 1.6 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = Cursors.Hand,
            };
            var capturedBlockKey = entry.Key;
            bCard.MouseLeftButtonUp += (_, _) =>
            {
                if (selection.BlockKey == capturedBlockKey) return;
                selection.BlockKey = capturedBlockKey;
                selection.ChatFilterKey = null;
                onSelectionChanged();
            };

            var bs = new StackPanel();
            if (entry.IsDirectWeek)
            {
                var dp = entry.Block.Rows("directProjects").ToArray();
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
                var used = b5.Number("usedPct") ?? 0;
                var wDrop = b5.Number("weekDropPp");
                var pCount = b5.Count("prompts") ?? 0;
                var projs = b5.Rows("projects").ToArray();
                var topProj = projs.FirstOrDefault();
                var topProjName = topProj.ValueKind == JsonValueKind.Object ? topProj.Text("project") : null;
                var bColor = PctBrush(used, weekPool == "claude_gpt" ? purple : accent, warn, danger);

                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var pctLbl = new TextBlock
                {
                    Text = Percent(used),
                    Foreground = bColor,
                    FontSize = 14,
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
            blocksListPanel.Children.Add(bCard);
        }

        var blocksScroll = new ScrollViewer
        {
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = blocksListPanel,
        };
        leftWrap.Children.Add(blocksScroll);
        Grid.SetColumn(leftWrap, 0);
        splitGrid.Children.Add(leftWrap);

        // ----- RIGHT PANE: Selected Block Inspector (Projects/Chats + Visual Prompts) -----
        var rightWrap = new StackPanel();
        rightWrap.Children.Add(new TextBlock
        {
            Text = "3. PROYECTOS, CHATS Y PROMPTS DEL BLOQUE",
            Foreground = muted,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 0, 6),
        });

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
            projects = activeEntry.Block.Rows("directProjects").ToArray();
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
            projects = b5.Rows("projects").ToArray();
            var used = b5.Number("usedPct") ?? 0;
            var attr = Math.Min(used, b5.Number("attributedDropPp") ?? 0);
            var wDrop = b5.Number("weekDropPp");
            var bActive = b5.Get("active").ValueKind == JsonValueKind.True;
            var bColor = PctBrush(used, weekPool == "claude_gpt" ? purple : accent, warn, danger);

            // Hero header of selected 5h block
            var hDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var bigPct = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bigPct.Children.Add(new TextBlock
            {
                Text = Percent(used),
                Foreground = bColor,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
            });
            if (wDrop is > 0)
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
                Text = attr > 0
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

            // Stacked 0..100% progress bar: Bright attributed slice + Soft other slice
            ds.Children.Add(BuildStackedBlockBar(attr, used, bColor, trackBg));
            ds.Children.Add(new Border { Height = 1, Background = border, Margin = new Thickness(0, 12, 0, 11) });
        }

        RenderProjectsAndPrompts(ds, projects, preferWeekly, selection, onSelectionChanged,
            surface, surfaceTint, border, muted, primary, accent, teal, warn, trackBg);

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
        // Flatten (Project -> Chat) entries for clean clickable filter pills (merge duplicate chat keys if flattened across blocks)
        var mergedSlices = new Dictionary<string, (string FilterKey, string Project, string ChatTitle, double Drop5h, bool Has5h, double DropWeek, bool HasWeek, long Prompts, List<JsonElement> Items)>();
        foreach (var proj in projects)
        {
            var projName = proj.Text("project") ?? "Sin proyecto";
            foreach (var chat in proj.Rows("chats"))
            {
                var chatTitle = chat.Text("title") ?? "Chat local";
                var key = $"{projName}|{chat.Text("session") ?? chatTitle}";
                var d5 = chat.Number("drop5h");
                var dw = chat.Number("dropWeek");
                var prm = chat.Count("prompts") ?? 0;
                var items = chat.Rows("items").ToArray();
                if (mergedSlices.TryGetValue(key, out var existing))
                {
                    existing.Items.AddRange(items);
                    mergedSlices[key] = (key, projName, chatTitle,
                        existing.Drop5h + (d5 ?? 0), existing.Has5h || d5.HasValue,
                        existing.DropWeek + (dw ?? 0), existing.HasWeek || dw.HasValue,
                        existing.Prompts + prm, existing.Items);
                }
                else
                {
                    mergedSlices[key] = (key, projName, chatTitle,
                        d5 ?? 0, d5.HasValue, dw ?? 0, dw.HasValue, prm, [.. items]);
                }
            }
        }
        var chatSlices = mergedSlices.Values
            .Select(v => (v.FilterKey, v.Project, v.ChatTitle,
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

        // Clickable Project + Chat Cards / Pills (if > 1 chat, include "Todos" chip!)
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
                MaxWidth = 340,
            };
            if (chatSlices.Count > 1)
            {
                var capturedFilter = slice.FilterKey;
                chip.MouseLeftButtonUp += (_, _) =>
                {
                    selection.ChatFilterKey = selection.ChatFilterKey == capturedFilter ? null : capturedFilter;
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
            cs.Children.Add(new TextBlock
            {
                Text = $"{slice.Project} · {Number(slice.Prompts)} {(slice.Prompts == 1 ? "prompt" : "prompts")}",
                Foreground = muted,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            });
            chip.Child = cs;
            pillWrap.Children.Add(chip);
        }
        ds.Children.Add(pillWrap);

        // Collect prompts for active filter
        var visibleSlices = string.IsNullOrEmpty(selection.ChatFilterKey)
            ? chatSlices
            : chatSlices.Where(s => s.FilterKey == selection.ChatFilterKey).ToList();
        if (visibleSlices.Count == 0) visibleSlices = chatSlices;

        var flatPrompts = visibleSlices
            .SelectMany(s => s.Items.Select(item => (Slice: s, Item: item)))
            .OrderByDescending(x => (preferWeekly ? x.Item.Number("dropWeek") : x.Item.Number("drop5h")) ?? -1)
            .ThenByDescending(x => x.Item.Date("at") ?? DateTimeOffset.MinValue)
            .ToArray();

        var maxPromptDrop = flatPrompts
            .Select(x => (preferWeekly ? x.Item.Number("dropWeek") : x.Item.Number("drop5h")) ?? 0)
            .DefaultIfEmpty(0)
            .Max();

        var promptsStack = new StackPanel();
        foreach (var (slice, item) in flatPrompts)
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
            promptsStack.Children.Add(rowCard);
        }

        ds.Children.Add(new ScrollViewer
        {
            MaxHeight = 330,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = promptsStack,
        });
    }

    internal static string WeekKey(JsonElement wk) => $"wk:{wk.Text("pool")}:{wk.Text("endsAt")}";
    internal static string BlockKey(JsonElement b5) => $"b5:{b5.Text("pool")}:{b5.Text("endsAt")}";

    private static string CleanPromptPreview(string raw)
    {
        var trimmed = raw.Trim();
        if (CodexBoilerplate.IsMatch(trimmed))
        {
            var rest = CodexBoilerplate.Replace(trimmed, "").Trim();
            return string.IsNullOrWhiteSpace(rest) ? "Prompt con archivo / captura adjunta" : $"[Adjunto] {rest}";
        }
        return trimmed;
    }

    private static Grid BuildMiniBar(double pct, Brush fillBrush, Brush trackBg, double height)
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

    private static Brush PctBrush(double? pct, Brush normal, Brush warn, Brush danger) => pct switch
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
