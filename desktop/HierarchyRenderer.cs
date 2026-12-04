using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static AIUsage.Formatters;

namespace AIUsage;

/// <summary>
/// Renders a progressive-disclosure drill-down tree for Analytics:
/// Weekly Block -> 5-Hour Block -> Project -> Chat -> Prompt.
/// Preserves user-expanded node keys across live 30-second collector refreshes.
/// </summary>
internal static class HierarchyRenderer
{
    private static readonly HashSet<string> AutoSeededScopes = new(StringComparer.Ordinal);

    internal static void Render(
        StackPanel container,
        TextBlock emptyLabel,
        IEnumerable<JsonElement> weeks,
        HashSet<string> expandedKeys,
        bool showPoolBadge)
    {
        container.Children.Clear();
        var list = weeks.ToArray();
        emptyLabel.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (list.Length == 0) return;

        var surface = (Brush)Application.Current.Resources["BgSurface"];
        var surfaceAlt = (Brush)Application.Current.Resources["BgSurfaceAlt"];
        var trackBg = (Brush)Application.Current.Resources["TrackBg"];
        var border = (Brush)Application.Current.Resources["BorderSubtle"];
        var muted = (Brush)Application.Current.Resources["TextMuted"];
        var primary = (Brush)Application.Current.Resources["TextPrimary"];
        var accent = (Brush)Application.Current.Resources["AccentPrimary"];
        var teal = (Brush)Application.Current.Resources["AccentSecondary"];
        var purple = (Brush)Application.Current.Resources["AccentPurple"];
        var warn = (Brush)Application.Current.Resources["AccentAmber"];
        var danger = (Brush)Application.Current.Resources["AccentDanger"];

        // On first visit to each provider scope, auto-expand the most recent week so 5h blocks are immediately visible
        var scopeTag = showPoolBadge ? "antigravity" : "codex";
        if (AutoSeededScopes.Add(scopeTag) && list.Length > 0)
        {
            expandedKeys.Add(WeekKey(list[0]));
        }

        foreach (var wk in list)
        {
            var wkKey = WeekKey(wk);
            var pool = wk.Text("pool") ?? "codex";
            var active = wk.Get("active").ValueKind == JsonValueKind.True;
            var hasOfficial = wk.Get("hasOfficialWeek").ValueKind != JsonValueKind.False;
            var usedPct = wk.Number("usedPct");
            var blocks5h = wk.Rows("blocks5h").ToArray();
            var directProjects = wk.Rows("directProjects").ToArray();
            var promptsCount = wk.Count("prompts") ?? 0;

            var rangeLabel = FormatRange(wk.Date("startsAt"), wk.Date("endsAt"), isWeek: true, active);
            var barColor = PctBrush(usedPct, pool == "claude_gpt" ? purple : teal, warn, danger);
            var metaParts = new List<string>();
            if (blocks5h.Length > 0) metaParts.Add($"{blocks5h.Length} {(blocks5h.Length == 1 ? "bloque 5 h" : "bloques 5 h")}");
            if (promptsCount > 0) metaParts.Add($"{Number(promptsCount)} {(promptsCount == 1 ? "prompt" : "prompts")}");
            if (!hasOfficial) metaParts.Add("sin lectura semanal oficial");

            var wkCard = new Border
            {
                Background = surfaceAlt,
                BorderBrush = active ? accent : border,
                BorderThickness = new Thickness(active ? 1.2 : 1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
            };

            var wkHeader = BuildBarHeader(
                badgeText: active ? "SEMANA ACTUAL" : "SEMANA",
                badgeBrush: active ? accent : teal,
                title: rangeLabel,
                poolBadge: showPoolBadge ? PoolLabel(pool) : null,
                pctValue: usedPct,
                pctText: usedPct.HasValue ? Percent(usedPct) : "—",
                barBrush: barColor,
                rightMeta: string.Join(" · ", metaParts),
                trackBg: trackBg,
                primary: primary,
                muted: muted,
                surface: surface,
                border: border);

            var hasChildren = blocks5h.Length > 0 || directProjects.Length > 0;
            if (!hasChildren)
            {
                wkCard.Child = wkHeader;
                container.Children.Add(wkCard);
                continue;
            }

            var wkExp = new Expander
            {
                Header = wkHeader,
                IsExpanded = expandedKeys.Contains(wkKey),
                Foreground = primary,
            };
            wkExp.Expanded += (_, _) => expandedKeys.Add(wkKey);
            wkExp.Collapsed += (_, _) => expandedKeys.Remove(wkKey);

            var wkBody = new StackPanel { Margin = new Thickness(14, 8, 0, 2) };

            // Level 2: 5-Hour Blocks inside this Weekly Block
            foreach (var b5 in blocks5h)
            {
                var b5Key = $"{wkKey}|b5:{b5.Text("endsAt")}:{b5.Text("pool")}";
                var b5Active = b5.Get("active").ValueKind == JsonValueKind.True;
                var b5Used = b5.Number("usedPct");
                var b5Attr = b5.Number("attributedDropPp");
                var b5WeekDrop = b5.Number("weekDropPp");
                var b5Prompts = b5.Count("prompts") ?? 0;
                var projects = b5.Rows("projects").ToArray();

                var b5Range = FormatRange(b5.Date("startsAt"), b5.Date("endsAt"), isWeek: false, b5Active);
                var b5Color = PctBrush(b5Used, pool == "claude_gpt" ? purple : accent, warn, danger);

                var b5Meta = new List<string>();
                if (b5WeekDrop is > 0) b5Meta.Add($"sem. -{Percent(b5WeekDrop)}");
                if (projects.Length > 0) b5Meta.Add($"{projects.Length} {(projects.Length == 1 ? "proyecto" : "proyectos")}");
                if (b5Prompts > 0) b5Meta.Add($"{Number(b5Prompts)} pr.");
                else b5Meta.Add("sin prompts locales aislados");

                var b5Box = new Border
                {
                    Background = surface,
                    BorderBrush = border,
                    BorderThickness = new Thickness(3, 1, 1, 1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                // Subtle colored left bar via inner grid border look
                var b5Header = BuildBarHeader(
                    badgeText: b5Active ? "5 h · EN CURSO" : "5 h",
                    badgeBrush: b5Color,
                    title: b5Range,
                    poolBadge: null,
                    pctValue: b5Used,
                    pctText: b5Used.HasValue ? Percent(b5Used) : "—",
                    barBrush: b5Color,
                    rightMeta: string.Join(" · ", b5Meta),
                    trackBg: trackBg,
                    primary: primary,
                    muted: muted,
                    surface: surfaceAlt,
                    border: border,
                    compact: true);

                if (projects.Length == 0)
                {
                    b5Box.Child = b5Header;
                    wkBody.Children.Add(b5Box);
                    continue;
                }

                var b5Exp = new Expander
                {
                    Header = b5Header,
                    IsExpanded = expandedKeys.Contains(b5Key),
                    Foreground = primary,
                };
                b5Exp.Expanded += (_, _) => expandedKeys.Add(b5Key);
                b5Exp.Collapsed += (_, _) => expandedKeys.Remove(b5Key);

                var b5Body = new StackPanel { Margin = new Thickness(14, 6, 0, 2) };
                if (b5Used.HasValue && b5Attr.HasValue && b5Used.Value - b5Attr.Value >= 2.0)
                {
                    b5Body.Children.Add(new TextBlock
                    {
                        Text = $"Atribuido a prompts aislados locales: {Percent(b5Attr)} de {Percent(b5Used)} total del bloque (el resto corresponde a turnos compartidos, parciales u otro dispositivo).",
                        Foreground = muted,
                        FontSize = 10.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 6),
                    });
                }

                RenderProjects(b5Body, projects, b5Key, expandedKeys, preferWeekly: false, surfaceAlt, border, primary, muted, accent, teal);
                b5Exp.Content = b5Body;
                b5Box.Child = b5Exp;
                wkBody.Children.Add(b5Box);
            }

            // Direct projects (weekly-only plans or turns without 5h window)
            if (directProjects.Length > 0)
            {
                if (blocks5h.Length > 0)
                {
                    wkBody.Children.Add(new TextBlock
                    {
                        Text = "Actividad registrada solo en ventana semanal",
                        Foreground = muted,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(2, 4, 0, 4),
                    });
                }
                RenderProjects(wkBody, directProjects, wkKey + "|direct", expandedKeys, preferWeekly: true, surface, border, primary, muted, accent, teal);
            }

            wkExp.Content = wkBody;
            wkCard.Child = wkExp;
            container.Children.Add(wkCard);
        }
    }

    private static void RenderProjects(
        StackPanel parent,
        JsonElement[] projects,
        string parentKey,
        HashSet<string> expandedKeys,
        bool preferWeekly,
        Brush cardBg,
        Brush border,
        Brush primary,
        Brush muted,
        Brush accent,
        Brush teal)
    {
        foreach (var proj in projects)
        {
            var projName = proj.Text("project") ?? "Sin proyecto";
            var projKey = $"{parentKey}|p:{projName}";
            var d5 = proj.Number("drop5h");
            var dw = proj.Number("dropWeek");
            var pCount = proj.Count("prompts") ?? 0;
            var chats = proj.Rows("chats").ToArray();

            var projBorder = new Border
            {
                Background = cardBg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 5),
            };

            var projHeader = BuildSimpleNodeHeader(
                tag: "PROYECTO",
                title: projName,
                dropText: FormatDropSummary(d5, dw, preferWeekly),
                metaText: $"{chats.Length} {(chats.Length == 1 ? "chat" : "chats")} · {Number(pCount)} pr.",
                primary: primary,
                muted: muted,
                valueBrush: preferWeekly ? teal : accent);

            var projExp = new Expander
            {
                Header = projHeader,
                IsExpanded = expandedKeys.Contains(projKey),
                Foreground = primary,
            };
            projExp.Expanded += (_, _) => expandedKeys.Add(projKey);
            projExp.Collapsed += (_, _) => expandedKeys.Remove(projKey);

            var projBody = new StackPanel { Margin = new Thickness(14, 5, 0, 2) };

            // Level 4: Chats inside this Project
            foreach (var chat in chats)
            {
                var chatTitle = chat.Text("title") ?? "Chat local";
                var chatKey = $"{projKey}|c:{chat.Text("session") ?? chatTitle}";
                var cd5 = chat.Number("drop5h");
                var cdw = chat.Number("dropWeek");
                var cCount = chat.Count("prompts") ?? 0;
                var items = chat.Rows("items").ToArray();

                var chatHeader = BuildSimpleNodeHeader(
                    tag: "CHAT",
                    title: chatTitle,
                    dropText: FormatDropSummary(cd5, cdw, preferWeekly),
                    metaText: $"{Number(cCount)} {(cCount == 1 ? "prompt" : "prompts")}",
                    primary: primary,
                    muted: muted,
                    valueBrush: preferWeekly ? teal : accent);

                var chatExp = new Expander
                {
                    Header = chatHeader,
                    IsExpanded = expandedKeys.Contains(chatKey),
                    Foreground = primary,
                    Margin = new Thickness(0, 0, 0, 4),
                };
                chatExp.Expanded += (_, _) => expandedKeys.Add(chatKey);
                chatExp.Collapsed += (_, _) => expandedKeys.Remove(chatKey);

                // Level 5: Prompts inside this Chat
                var promptsPanel = new StackPanel { Margin = new Thickness(14, 4, 0, 4) };
                foreach (var item in items)
                {
                    var atStr = item.Date("at") is { } dt ? dt.ToLocalTime().ToString("dd/MM HH:mm", Locale) : "—";
                    var preview = item.Text("preview") ?? "Prompt sin vista previa";
                    var model = item.Text("model") ?? "—";
                    var effRaw = item.Text("effort");
                    var eff = effRaw is null or "" or "unspecified" ? "" : $" · {EffortLabel(effRaw)}";
                    var steps = item.Count("steps") ?? 0;
                    var tokens = item.Count("tokens") ?? 0;
                    var pd5 = item.Number("drop5h");
                    var pdw = item.Number("dropWeek");
                    var st5 = item.Text("status5h");

                    var dropLabel = FormatPromptDrop(pd5, pdw, st5, preferWeekly);
                    var row = new Border
                    {
                        BorderBrush = border,
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        Padding = new Thickness(4, 4, 4, 5),
                    };
                    var dock = new DockPanel();
                    var rightBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                    rightBox.Children.Add(new TextBlock
                    {
                        Text = $"{model}{eff} · {Number(steps)} p." + (tokens > 0 ? $" · {ShortNumber(tokens)}" : ""),
                        Foreground = muted,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    rightBox.Children.Add(new TextBlock
                    {
                        Text = dropLabel,
                        Foreground = (pd5 is > 0 || pdw is > 0) ? (preferWeekly ? teal : accent) : muted,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        MinWidth = 76,
                        TextAlignment = TextAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    DockPanel.SetDock(rightBox, Dock.Right);
                    dock.Children.Add(rightBox);

                    var leftBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    leftBox.Children.Add(new TextBlock
                    {
                        Text = atStr,
                        Foreground = muted,
                        FontSize = 10.5,
                        Width = 76,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    leftBox.Children.Add(new TextBlock
                    {
                        Text = preview,
                        Foreground = primary,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 420,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = preview,
                    });
                    dock.Children.Add(leftBox);
                    row.Child = dock;
                    promptsPanel.Children.Add(row);
                }

                chatExp.Content = promptsPanel;
                projBody.Children.Add(chatExp);
            }

            projExp.Content = projBody;
            projBorder.Child = projExp;
            parent.Children.Add(projBorder);
        }
    }

    private static Grid BuildBarHeader(
        string badgeText,
        Brush badgeBrush,
        string title,
        string? poolBadge,
        double? pctValue,
        string pctText,
        Brush barBrush,
        string rightMeta,
        Brush trackBg,
        Brush primary,
        Brush muted,
        Brush surface,
        Brush border,
        bool compact = false)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 110 : 140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Background = badgeBrush,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badgeText, Foreground = Brushes.White, FontSize = 9.5, FontWeight = FontWeights.Bold },
        };
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = primary,
            FontSize = compact ? 12 : 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(poolBadge))
        {
            titleStack.Children.Add(new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = poolBadge, Foreground = muted, FontSize = 10, FontWeight = FontWeights.SemiBold },
            });
        }
        Grid.SetColumn(titleStack, 1);
        grid.Children.Add(titleStack);

        // Mini 0..100% progress bar
        var barHost = new Grid { Height = 7, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        barHost.Children.Add(new Border { Background = trackBg, CornerRadius = new CornerRadius(3.5) });
        if (pctValue is > 0)
        {
            var ratio = Math.Clamp(pctValue.Value / 100.0, 0.02, 1.0);
            var fg = new Grid();
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1 - ratio), GridUnitType.Star) });
            var fill = new Border { Background = barBrush, CornerRadius = new CornerRadius(3.5) };
            Grid.SetColumn(fill, 0);
            fg.Children.Add(fill);
            barHost.Children.Add(fg);
        }
        Grid.SetColumn(barHost, 2);
        grid.Children.Add(barHost);

        var pctLbl = new TextBlock
        {
            Text = pctText,
            Foreground = pctValue.HasValue ? barBrush : muted,
            FontSize = compact ? 12 : 13,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(pctLbl, 3);
        grid.Children.Add(pctLbl);

        var metaLbl = new TextBlock
        {
            Text = rightMeta,
            Foreground = muted,
            FontSize = 11,
            Margin = new Thickness(12, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(metaLbl, 4);
        grid.Children.Add(metaLbl);

        return grid;
    }

    private static DockPanel BuildSimpleNodeHeader(
        string tag,
        string title,
        string dropText,
        string metaText,
        Brush primary,
        Brush muted,
        Brush valueBrush)
    {
        var dock = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
        right.Children.Add(new TextBlock { Text = metaText, Foreground = muted, FontSize = 11, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        right.Children.Add(new TextBlock { Text = dropText, Foreground = valueBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = tag, Foreground = muted, FontSize = 9.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(new TextBlock { Text = title, Foreground = primary, FontSize = 12, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        dock.Children.Add(left);
        return dock;
    }

    private static string WeekKey(JsonElement wk) => $"wk:{wk.Text("pool")}:{wk.Text("endsAt")}";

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

    private static string FormatRange(DateTimeOffset? start, DateTimeOffset? end, bool isWeek, bool active)
    {
        if (!start.HasValue || !end.HasValue) return "—";
        var s = start.Value.ToLocalTime();
        var e = end.Value.ToLocalTime();
        var core = isWeek
            ? $"{s:dd/MM} → {e:dd/MM HH:mm}"
            : s.Date == e.Date
                ? $"{s:dd/MM HH:mm} → {e:HH:mm}"
                : $"{s:dd/MM HH:mm} → {e:dd/MM HH:mm}";
        return active ? core + " · En curso" : core;
    }

    private static string FormatDropSummary(double? d5, double? dw, bool preferWeekly)
    {
        if (preferWeekly)
            return dw.HasValue ? $"sem. -{Percent(dw)}" : d5.HasValue ? $"5 h -{Percent(d5)}" : "sin baja aislada";
        var parts = new List<string>();
        if (d5.HasValue) parts.Add($"5 h -{Percent(d5)}");
        if (dw is > 0) parts.Add($"sem. -{Percent(dw)}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "sin baja aislada";
    }

    private static string FormatPromptDrop(double? d5, double? dw, string? status5h, bool preferWeekly)
    {
        if (preferWeekly)
            return dw is > 0 ? $"-{Percent(dw)} sem." : dw == 0 ? "0 % sem." : "—";
        if (d5 is > 0)
            return $"-{Percent(d5)}" + (dw is > 0 ? $" (sem. -{Percent(dw)})" : "");
        if (d5 == 0) return "0 %";
        return status5h switch
        {
            "shared" => "Compartida",
            "partial" => "Parcial",
            _ => dw is > 0 ? $"sem. -{Percent(dw)}" : "—",
        };
    }
}
