using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using LazyLoot.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using PunishLib.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LazyLoot;

public class ConfigUi : Window, IDisposable
{
    private static List<CustomRestriction> _importedRestrictions;
    private static int _debugValue;
    private readonly WindowSystem _windowSystem = new();

    private enum Page
    {
        Rolling,
        Fulf,
        Output,
        Restrictions,
        ItemRules,
        DutyRules,
        Diagnostics,
        About,
        Debug,
    }

    private Page _page = Page.Rolling;

    [StructLayout(LayoutKind.Explicit, Size = 0x40)]
    private struct DebugLootItem
    {
        [FieldOffset(0x00)] public uint ChestObjectId;
        [FieldOffset(0x04)] public uint ChestItemIndex; // This loot item's index in the chest it came from
        [FieldOffset(0x08)] public uint ItemId;
        [FieldOffset(0x0C)] public ushort ItemCount;

        [FieldOffset(0x1C)] public uint GlamourItemId;
        [FieldOffset(0x20)] public RollState RollState;
        [FieldOffset(0x24)] public RollResult RollResult;
        [FieldOffset(0x28)] public byte RollValue;
        [FieldOffset(0x34)] public byte Unk1;
        [FieldOffset(0x38)] public byte Unk2;
        [FieldOffset(0x2C)] public float Time;
        [FieldOffset(0x30)] public float MaxTime;

        [FieldOffset(0x38)] public LootMode LootMode;
    }

    public ConfigUi() : base("LazyLoot###LazyLootConfig")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 380),
            MaximumSize = new Vector2(99999, 99999)
        };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        _windowSystem.AddWindow(this);
        Svc.PluginInterface.UiBuilder.Draw += _windowSystem.Draw;
    }

    public void Dispose()
    {
        Svc.PluginInterface.UiBuilder.Draw -= _windowSystem.Draw;
        GC.SuppressFinalize(this);
    }

    public override void PreDraw()
    {
        Theme.PushForWindow();
        base.PreDraw();
    }

    public override void PostDraw()
    {
        Theme.PopForWindow();
        base.PostDraw();
    }

    public override void OnClose()
    {
        LazyLoot.Config.Save();
        base.OnClose();
    }

    #region Sidebar

    /// <summary>The sidebar pages in display order. Debug only shows in debug builds.</summary>
    private static IEnumerable<Page> NavEntries()
    {
        foreach (var page in Enum.GetValues<Page>())
        {
#if !DEBUG
            if (page == Page.Debug) continue;
#endif
            yield return page;
        }
    }

    private static string NameOf(Page page) => page switch
    {
        Page.Rolling => "Rolling",
        Page.Fulf => "FULF",
        Page.Output => "Output",
        Page.Restrictions => "Restrictions",
        Page.ItemRules => "Item Rules",
        Page.DutyRules => "Duty Rules",
        Page.Diagnostics => "Diagnostics",
        Page.About => "About",
        Page.Debug => "Debug",
        _ => page.ToString(),
    };

    private static FontAwesomeIcon IconFor(Page page) => page switch
    {
        Page.Rolling => FontAwesomeIcon.Dice,
        Page.Fulf => FontAwesomeIcon.Magic,
        Page.Output => FontAwesomeIcon.Comments,
        Page.Restrictions => FontAwesomeIcon.Filter,
        Page.ItemRules => FontAwesomeIcon.Box,
        Page.DutyRules => FontAwesomeIcon.Dungeon,
        Page.Diagnostics => FontAwesomeIcon.Stethoscope,
        Page.About => FontAwesomeIcon.InfoCircle,
        Page.Debug => FontAwesomeIcon.Bug,
        _ => FontAwesomeIcon.Circle,
    };

    /// <summary>A fixed width that fits the longest page name, so nothing is cut off and the column never needs resizing.</summary>
    private static float SidebarWidth()
    {
        var longest = 0f;
        foreach (var page in NavEntries())
            longest = MathF.Max(longest, ImGui.CalcTextSize(NameOf(page)).X);

        // panel padding + row padding + icon slot + gap + label
        var width = Theme.Px(Theme.Space.Sm) * 2f + Theme.Px(Theme.Space.Md) * 2f + Theme.Px(22f) +
                    Theme.Px(Theme.Space.Sm) + longest;
        return Math.Clamp(width, Theme.Px(170f), Theme.Px(300f));
    }

    /// <summary>The sidebar's own surface: a darker rounded panel with a border, a faint top highlight and an accent wash.</summary>
    private static void DrawSidebarPanel()
    {
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var rounding = Theme.Px(Theme.Radius.Lg);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, Theme.U32(Theme.Sidebar), rounding);

        // A soft wash of the accent behind the header, fading in from nothing and back out, so there is no hard line
        var washPeak = min.Y + MathF.Min(Theme.Px(56f), (max.Y - min.Y) / 3f);
        var washEnd = min.Y + MathF.Min(Theme.Px(170f), max.Y - min.Y);
        var washClear = Theme.U32(Theme.Accent with { W = 0f });
        var washFull = Theme.U32(Theme.Accent with { W = 0.08f });
        draw.AddRectFilledMultiColor(
            new Vector2(min.X + 1f, min.Y + 1f), new Vector2(max.X - 1f, washPeak),
            washClear, washClear, washFull, washFull);
        draw.AddRectFilledMultiColor(
            new Vector2(min.X + 1f, washPeak), new Vector2(max.X - 1f, washEnd),
            washFull, washFull, washClear, washClear);

        draw.AddRect(min, max, Theme.U32(Theme.Border), rounding, ImDrawFlags.None, 1f);
        Widgets.TopHighlight(draw, min, max, rounding);
    }

    private static bool _logoHovered;

    /// <summary>
    ///     The logo on a soft accent halo, with the plugin name and version beneath it. The logo is recoloured
    ///     to the chosen accent.
    /// </summary>
    private static void DrawSidebarHeader()
    {
        var size = Theme.Row(92f) * Theme.RowScale; // shrinks faster than rows: it is only decoration
        var avail = ImGui.GetContentRegionAvail().X;
        // Room above the logo for the halo, which would otherwise be clipped by the top of the panel
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xl)));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - size) / 2f));

        var pos = ImGui.GetCursorScreenPos();
        var centre = pos + new Vector2(size / 2f);
        var glow = Anim.Ease(ImGui.GetID("###LazyLootLogoGlow"), _logoHovered ? 1f : 0f, 10f);

        // Halo: two offset stacks of translucent discs, one per gradient end, growing on hover
        var draw = ImGui.GetWindowDrawList();
        const int layers = 10;
        var offset = size * 0.10f;
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        // Never let a disc reach the panel's edges: a clipped halo shows as a hard line
        var room = MathF.Min(centre.Y - offset - winPos.Y,
            MathF.Min(centre.X - offset - winPos.X, winPos.X + winSize.X - centre.X - offset)) - Theme.Px(2f);
        var baseRadius = size * 0.18f;
        var reach = MathF.Max(0f, MathF.Min(size * (0.34f + 0.08f * glow), room - baseRadius));
        for (var i = layers; i >= 1; i--)
        {
            var radius = reach * i / layers + baseRadius;
            var alpha = (0.022f + 0.014f * glow) * (1f - (i - 1f) / layers * 0.5f);
            draw.AddCircleFilled(centre + new Vector2(-offset, -offset), radius,
                Theme.U32(Theme.AccentFrom with { W = alpha }), 48);
            draw.AddCircleFilled(centre + new Vector2(offset, offset), radius,
                Theme.U32(Theme.AccentTo with { W = alpha }), 48);
        }

        var iconPath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "Images", "lazyloot-icon.png");
        // Dalamud's shared texture cache loads the file in the background and owns the texture, so nothing
        // of ours is left running when the plugin unloads (ECommons' ThreadLoadImageHandler was).
        IDalamudTextureWrap? logo = null;
        try
        {
            logo = Svc.Texture.GetFromFile(iconPath).GetWrapOrDefault();
        }
        catch (ObjectDisposedException)
        {
            // The plugin is unloading; skip the logo for this last frame
        }
        if (logo != null)
            ImGui.Image(AccentLogo.Get(logo).Handle, new Vector2(size));
        else
            ImGui.Dummy(new Vector2(size));
        _logoHovered = ImGui.IsItemHovered();

        // Name, then the version as a badge, both centred
        const string name = "LazyLoot";
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - ImGui.CalcTextSize(name).X) / 2f));
        ImGui.TextUnformatted(name);

        var version = $"v{typeof(LazyLoot).Assembly.GetName().Version}";
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - Widgets.BadgeWidth(version)) / 2f));
        Widgets.Badge(version);
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
    }

    /// <summary>A row of preset accent colours, then the light/dark toggle and the UI spacing button.</summary>
    private static void DrawAccentSwatches()
    {
        var config = LazyLoot.Config;
        var size = Theme.Px(14f);
        var gap = Theme.Px(Theme.Space.Xs);
        var modeGap = Theme.Px(Theme.Space.Sm);
        var total = Theme.AccentPresets.Length * size + (Theme.AccentPresets.Length - 1) * gap + (modeGap + size) * 2f;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - total) / 2f));
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < Theme.AccentPresets.Length; i++)
        {
            var colour = Theme.AccentPresets[i];
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"###accent{i}", new Vector2(size, size)))
            {
                config.AccentColor = colour;
                config.Save();
            }

            var hovered = ImGui.IsItemHovered();
            var focused = Widgets.HasNavFocus();
            if (hovered || focused) ImGui.SetTooltip(i == 0 ? "Accent: Coral (default)" : "Accent colour");
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var c = hovered ? Vector4.Lerp(colour, Vector4.One, 0.17f) : colour;
            dl.AddCircleFilled(pos + new Vector2(size / 2f), size / 2f, Theme.U32(c));
            if (config.AccentColor == colour)
                dl.AddCircle(pos + new Vector2(size / 2f), size / 2f + Theme.Px(2f), Theme.U32(Theme.Text), 0,
                    Theme.Px(1.5f));
            if (focused)
                Widgets.FocusRing(pos, pos + new Vector2(size), size / 2f);
            if (i < Theme.AccentPresets.Length - 1) ImGui.SameLine(0, gap);
        }

        ImGui.SameLine(0, modeGap);
        if (IconToggle("###themeMode", config.LightMode ? FontAwesomeIcon.Moon : FontAwesomeIcon.Sun, size,
                config.LightMode ? "Switch to the dark theme" : "Switch to the light theme"))
        {
            config.LightMode = !config.LightMode;
            config.Save();
        }

        ImGui.SameLine(0, modeGap);
        if (IconToggle("###uiSpacing", FontAwesomeIcon.TextHeight, size, $"UI spacing: {config.UiSpacing}"))
            ImGui.OpenPopup("###uiSpacingPopup");
        DrawSpacingPopup();

        ImGui.Spacing();
    }

    /// <summary>A small icon button in muted text colour that turns to full text colour on hover.</summary>
    private static bool IconToggle(string id, FontAwesomeIcon icon, float size, string tooltip)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var focused = Widgets.HasNavFocus();
        if (hovered || focused)
            ImGui.SetTooltip(tooltip);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var glyph = icon.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var fontSize = ImGui.GetFontSize() * 0.85f;
            var glyphSize = ImGui.CalcTextSize(glyph) * 0.85f;
            var colour = hovered || focused ? Theme.Text : Theme.TextMuted;
            ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, fontSize, pos + (new Vector2(size) - glyphSize) / 2f,
                Theme.U32(colour), glyph);
        }

        if (focused)
            Widgets.FocusRing(pos, pos + new Vector2(size), Theme.Px(Theme.Radius.Sm));
        return clicked;
    }

    private static void DrawSpacingPopup()
    {
        var config = LazyLoot.Config;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Md)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        if (ImGui.BeginPopup("###uiSpacingPopup"))
        {
            Widgets.GroupLabel("UI spacing");
            foreach (var spacing in Enum.GetValues<UiSpacing>())
            {
                if (Widgets.Chip($"###spacing{spacing}", $"{spacing}", config.UiSpacing == spacing))
                {
                    config.UiSpacing = spacing;
                    config.Save();
                }

                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            }

            ImGui.NewLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(
                "How tightly the window is laid out. Compact and Dense\nshrink gaps, padding and rows to fit more on screen.");
            ImGui.PopStyleColor();
            ImGui.EndPopup();
        }

        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    #endregion

    public override void Draw()
    {
        // Every table, child and push below is a scope, so if anything throws they all still close as the
        // exception unwinds. Left open, they would corrupt ImGui's table state and crash the game a frame later.
        try
        {
            DrawContents();
        }
        catch (Exception e)
        {
            e.Log();
        }
    }

    private void DrawContents()
    {
        Theme.TitleBarAccent();

        var height = ImGui.GetContentRegionAvail().Y;

        // The layout table's cell padding is read when the table begins, so it's popped straight away:
        // left pushed, every table on the pages would inherit zero vertical padding.
        ImRaii.TableDisposable layout;
        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(5f), 0)))
            layout = ImRaii.Table("###LazyLootLayout", 2, ImGuiTableFlags.NoSavedSettings);

        using (layout)
        {
            if (!layout) return;

            ImGui.TableSetupColumn("###LeftColumn", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize,
                SidebarWidth());
            ImGui.TableSetupColumn("###RightColumn", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextColumn();

            var regionSize = ImGui.GetContentRegionAvail();
            using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Sm))))
            using (var left = ImRaii.Child("###LazyLootLeft", regionSize with { Y = height }, false,
                       ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoScrollWithMouse |
                       ImGuiWindowFlags.AlwaysUseWindowPadding))
            {
                if (left)
                    DrawSidebar();
            }

            ImGui.TableNextColumn();
            using (var right = ImRaii.Child("###LazyLootRight", Vector2.Zero, false))
            {
                if (right)
                    DrawPage();
            }
        }
    }

    private void DrawSidebar()
    {
        DrawSidebarPanel();
        DrawSidebarHeader();
        Theme.GradientDivider();

        // The nav list scrolls on its own, so the accent swatches stay pinned to the bottom
        var footerHeight = Theme.Px(14f) + ImGui.GetStyle().ItemSpacing.Y * 4f + Theme.Px(1f);
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, Theme.Px(2f))))
        using (ImRaii.Child("###LazyLootNav", new Vector2(0, -footerHeight), false))
        {
            var navWidth = ImGui.GetContentRegionAvail().X;
            foreach (var page in NavEntries())
            {
                if (Widgets.NavItem($"###nav{page}", IconFor(page), NameOf(page), _page == page, navWidth))
                    _page = page;
            }

            Widgets.DrawNavIndicator();
        }

        // A hairline above the swatches, fading out towards both edges
        {
            var p = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X;
            var edge = Theme.U32(Theme.BorderStrong with { W = 0f });
            var mid = Theme.U32(Theme.BorderStrong);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilledMultiColor(p, p + new Vector2(w / 2f, Theme.Px(1f)), edge, mid, mid, edge);
            dl.AddRectFilledMultiColor(p + new Vector2(w / 2f, 0), p + new Vector2(w, Theme.Px(1f)), mid, edge,
                edge, mid);
            ImGui.Dummy(new Vector2(w, Theme.Px(1f)));
        }

        DrawAccentSwatches();
    }

    private void DrawPage()
    {
        Widgets.PageHeader(IconFor(_page), NameOf(_page), IntroFor(_page));
        switch (_page)
        {
            case Page.Rolling:
                DrawRolling();
                break;
            case Page.Fulf:
                DrawFulf();
                break;
            case Page.Output:
                DrawOutput();
                break;
            case Page.Restrictions:
                DrawUserRestrictionEverywhere();
                break;
            case Page.ItemRules:
                DrawUserRestrictionItems();
                break;
            case Page.DutyRules:
                DrawUserRestrictionDuties();
                break;
            case Page.Diagnostics:
                DrawDiagnostics();
                break;
            case Page.About:
                // PunishLib centres its lines from the window's left edge, ignoring padding, so the
                // card has no side padding and the top and bottom space is added by hand.
                using (Widgets.Card("about", 0f))
                {
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                    AboutTab.Draw("LazyLoot");
                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                }

                break;
            case Page.Debug:
                DrawDebug();
                break;
        }
    }

    private static string? IntroFor(Page page) => page switch
    {
        Page.Rolling => "Roll on everything in the loot window with a single command.",
        Page.Fulf => "Fancy Ultimate Lazy Feature: set it and forget it.",
        Page.Output => "How LazyLoot tells you what it rolled.",
        Page.Restrictions => "Rules that apply to every item, tradeable or not.",
        Page.ItemRules => "Fixed rolls for specific items.",
        Page.DutyRules => "Fixed rolls for everything that drops in specific duties.",
        Page.Diagnostics => "Tools for working out why LazyLoot made a decision.",
        _ => null,
    };

    #region Small helpers

    private static void MutedTextWrapped(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>A warning line: an icon plus text in the warning colour, so colour isn't the only signal.</summary>
    private static void WarningText(string text)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
            ImGui.TextUnformatted(FontAwesomeIcon.ExclamationTriangle.ToIconString());
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.Warning))
            ImGui.TextWrapped(text);
    }

    /// <summary>An Enabled/Disabled badge, vertically centred against a frame-height row.</summary>
    private static void StatusBadge(bool enabled)
    {
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() +
                            (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
        if (enabled)
            Widgets.Badge("Enabled", Theme.Success);
        else
            Widgets.Badge("Disabled", Theme.TextMuted);
    }

    /// <summary>A table of slash commands: the command as a click-to-copy badge, its description beside it.</summary>
    private static void CommandTable(string id, params (string Command, string Description)[] rows)
    {
        var commandWidth = rows.Max(r => Widgets.BadgeWidth(r.Command)) + Theme.Px(Theme.Space.Md);
        // Room between rows so one command's badge never touches the next
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.CellPadding,
            new Vector2(Theme.Px(Theme.Space.Xs), Theme.Px(Theme.Space.Xs)));
        using var table = ImRaii.Table(id, 2, ImGuiTableFlags.NoSavedSettings);
        if (!table) return;
        ImGui.TableSetupColumn("Command", ImGuiTableColumnFlags.WidthFixed, commandWidth);
        ImGui.TableSetupColumn("Description", ImGuiTableColumnFlags.WidthStretch);
        foreach (var (command, description) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Widgets.Badge(command);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip("Click to copy");
                if (ImGui.IsItemClicked()) ImGui.SetClipboardText(command);
            }

            ImGui.TableNextColumn();
            MutedTextWrapped(description);
        }
    }

    private static void CenterInColumn(float width)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetColumnWidth() - width) * 0.5f));
    }

    private static float ToggleWidth => ImGui.GetFrameHeight() * 0.8f * 1.8f;

    #endregion

    private static IDalamudTextureWrap? GetItemIcon(uint id)
    {
        return Svc.Texture.GetFromGameIcon(new GameIconLookup
        {
            IconId = id
        }).GetWrapOrDefault();
    }

    private unsafe void DrawDebug()
    {
        using (var card = Widgets.CollapsibleCard("debugUnlocked", FontAwesomeIcon.Unlock, "Is Item Unlocked?"))
        {
            if (card.Open)
            {
                ImGui.SetNextItemWidth(Theme.Px(160f));
                ImGui.InputInt("Debug Value Tester", ref _debugValue);
                ImGui.TextUnformatted($"Is Unlocked: {Roller.IsItemUnlocked((uint)_debugValue)}");
            }
        }

        using (var card = Widgets.CollapsibleCard("debugLoot", FontAwesomeIcon.Box, "Loot"))
        {
            if (card.Open)
            {
                var loot = Loot.Instance();
                if (loot != null)
                {
                    foreach (var item in loot->Items)
                    {
                        if (item.ItemId == 0) continue;
                        var casted = (DebugLootItem*)&item;
                        ImGui.PushID($"{casted->ItemId}");
                        Dalamud.Utility.Util.ShowStruct(casted);
                        ImGui.PopID();
                    }
                }
            }
        }

        // This is here in case we ever need to debug faded copies again.
        // Please do not delete <3

        //if (ImGui.Button("Faded Copy Converter Check?"))
        //{
        //    Roller.UpdateFadedCopy((uint)debugValue, out uint nonfaded);
        //    Svc.Log.Debug($"Non-Faded is {nonfaded}");\
        //}

        //if (ImGui.Button("Check all Faded Copies"))
        //{
        //    foreach (var i in Svc.Data.GetExcelSheet<Item>().Where(x => x.FilterGroup == 12 && x.ItemUICategory.Row == 94))
        //    {
        //        Roller.UpdateFadedCopy((uint)i.RowId, out uint nonfaded);
        //        Svc.Log.Debug($"{i.Name}");
        //    }
        //}
    }

    private static void DrawDiagnostics()
    {
        using var card = Widgets.Card("diagnostics");
        Widgets.SectionHeader(FontAwesomeIcon.Stethoscope, "Diagnostics & Troubleshooting");

        if (Widgets.ToggleSwitchLabeled("Diagnostics Mode", ref LazyLoot.Config.DiagnosticsMode))
            LazyLoot.Config.Save();

        Widgets.HelpMarker(
            "Outputs additional messages to chat whenever an item is passed, with reasons. This is useful for helping to diagnose issues with the developers or for understanding why LazyLoot makes decisions to pass on items.\r\n\r\nThese messages will only be displayed to you, nobody else in-game can see them.");

        if (Widgets.ToggleSwitchLabeled("Don't pass on items that fail to roll.", ref LazyLoot.Config.NoPassEmergency))
            LazyLoot.Config.Save();

        Widgets.HelpMarker(
            "Normally LazyLoot will pass on items that fail to roll. Enabling this option will prevent it from passing in those situations. Be warned there could be weird side effects doing this and should only be used if you're running into issues with emergency passing appearing.");
    }

    private static void DrawRolling()
    {
        using (Widgets.Card("rollingCommands"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Terminal, "LazyLoot Rolling Commands");
            CommandTable("RollingCommands",
                ("/lazy need", "Roll need for everything. If impossible, roll greed (or pass if greed is impossible)."),
                ("/lazy greed", "Roll greed for everything. If impossible, roll pass."),
                ("/lazy pass", "Pass on things you haven't rolled for yet."));
        }

        using (Widgets.Card("rollingDelay"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Stopwatch, "Rolling Command Delay");
            ImGui.SetNextItemWidth(Theme.Px(160f));
            if (ImGui.DragFloatRange2("Rolling delay between items", ref LazyLoot.Config.MinRollDelayInSeconds,
                    ref LazyLoot.Config.MaxRollDelayInSeconds, 0.1f))
            {
                LazyLoot.Config.MinRollDelayInSeconds = Math.Max(LazyLoot.Config.MinRollDelayInSeconds, 0.5f);

                LazyLoot.Config.MaxRollDelayInSeconds = Math.Max(LazyLoot.Config.MaxRollDelayInSeconds,
                    LazyLoot.Config.MinRollDelayInSeconds + 0.1f);
            }
        }
    }

    private static void DrawOnlyUntradeableCheckbox(string id, ref bool parentRestriction, ref bool thisRestriction)
    {
        if (!parentRestriction) return;
        ImGui.PushID(id);
        var indent = ToggleWidth + Theme.Px(Theme.Space.Sm);
        ImGui.Indent(indent);
        Widgets.ToggleSwitchLabeled("Only Untradeables", ref thisRestriction);
        ImGui.Unindent(indent);
        ImGui.PopID();
    }

    private static void DrawUserRestrictionEverywhere()
    {
        using (Widgets.Card("restrictUnlockables"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Unlock, "Unlockables");

            Widgets.ToggleSwitchLabeled(
                "Pass on all items already unlocked. (Triple Triad Cards, Orchestrions, Faded Copies, Minions, Mounts, Emotes, Hairstyles)",
                ref LazyLoot.Config.RestrictionIgnoreItemUnlocked, wrap: true);

            if (!LazyLoot.Config.RestrictionIgnoreItemUnlocked)
            {
                Widgets.ToggleSwitchLabeled("Pass on unlocked Mounts.", ref LazyLoot.Config.RestrictionIgnoreMounts);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionMountsOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreMounts,
                    ref LazyLoot.Config.RestrictionMountsOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Minions.", ref LazyLoot.Config.RestrictionIgnoreMinions);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionMinionsOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreMinions,
                    ref LazyLoot.Config.RestrictionMinionsOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Bardings.", ref LazyLoot.Config.RestrictionIgnoreBardings);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionBardingsOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreBardings,
                    ref LazyLoot.Config.RestrictionBardingsOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Triple Triad cards.",
                    ref LazyLoot.Config.RestrictionIgnoreTripleTriadCards);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionTripleTriadCardsOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreTripleTriadCards,
                    ref LazyLoot.Config.RestrictionTripleTriadCardsOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Emotes and Hairstyle.",
                    ref LazyLoot.Config.RestrictionIgnoreEmoteHairstyle);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionEmoteHairstyleOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreEmoteHairstyle,
                    ref LazyLoot.Config.RestrictionEmoteHairstyleOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Orchestrion Rolls.",
                    ref LazyLoot.Config.RestrictionIgnoreOrchestrionRolls);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionOrchestrionRollsOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreOrchestrionRolls,
                    ref LazyLoot.Config.RestrictionOrchestrionRollsOnlyUntradeables
                );

                Widgets.ToggleSwitchLabeled("Pass on unlocked Faded Copies.",
                    ref LazyLoot.Config.RestrictionIgnoreFadedCopy);
                DrawOnlyUntradeableCheckbox(
                    "RestrictionFadedCopyOnlyUntradeables",
                    ref LazyLoot.Config.RestrictionIgnoreFadedCopy,
                    ref LazyLoot.Config.RestrictionFadedCopyOnlyUntradeables
                );
            }

            DrawOnlyUntradeableCheckbox(
                "RestrictionAllUnlockablesOnlyUntradeables",
                ref LazyLoot.Config.RestrictionIgnoreItemUnlocked,
                ref LazyLoot.Config.RestrictionAllUnlockablesOnlyUntradeables
            );
        }

        using (Widgets.Card("restrictGear"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Shield, "Gear & Item Level");

            Widgets.ToggleSwitchLabeled("Pass on items with an item level below",
                ref LazyLoot.Config.RestrictionIgnoreItemLevelBelow);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(60f));
            ImGui.DragInt("###RestrictionIgnoreItemLevelBelowValue",
                ref LazyLoot.Config.RestrictionIgnoreItemLevelBelowValue);
            if (LazyLoot.Config.RestrictionIgnoreItemLevelBelowValue < 0)
                LazyLoot.Config.RestrictionIgnoreItemLevelBelowValue = 0;

            Widgets.ToggleSwitchLabeled("Pass on items I can't use with current job.",
                ref LazyLoot.Config.RestrictionOtherJobItems);

            Widgets.ToggleSwitch("###RestrictionWeeklyLockoutItems", ref LazyLoot.Config.RestrictionLootLowerThanJobIlvl);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Roll");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(80f));
            ImGui.Combo("###RestrictionLootLowerThanJobIlvlRollState",
                ref LazyLoot.Config.RestrictionLootLowerThanJobIlvlRollState, new[] { "Greed", "Pass" }, 2);
            ImGui.SameLine();
            ImGui.TextUnformatted("on items that are");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(60f));
            ImGui.DragInt("###RestrictionLootLowerThanJobIlvlTreshold",
                ref LazyLoot.Config.RestrictionLootLowerThanJobIlvlTreshold);
            if (LazyLoot.Config.RestrictionLootLowerThanJobIlvlTreshold < 0)
                LazyLoot.Config.RestrictionLootLowerThanJobIlvlTreshold = 0;
            ImGui.SameLine();
            ImGui.TextWrapped(
                $"item levels lower than your current job item level (★ {Utils.GetPlayerIlevel()}).");
            Widgets.HelpMarker("This setting will only apply to gear you can need on.");

            Widgets.ToggleSwitch("###RestrictionLootIsJobUpgrade", ref LazyLoot.Config.RestrictionLootIsJobUpgrade);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Roll");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(80f));
            ImGui.Combo("###RestrictionLootIsJobUpgradeRollState",
                ref LazyLoot.Config.RestrictionLootIsJobUpgradeRollState,
                new[] { "Greed", "Pass" }, 2);
            ImGui.SameLine();
            ImGui.TextWrapped("on items if the current equipped item of the same type has a higher item level.");
            Widgets.HelpMarker("This setting will only apply to gear you can need on.");

            Widgets.ToggleSwitch("###RestrictionSeals", ref LazyLoot.Config.RestrictionSeals);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Pass on items with an expert delivery seal value of less than");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Theme.Px(100f));
            ImGui.DragInt("###RestrictionSealsAmnt", ref LazyLoot.Config.RestrictionSealsAmnt);
            ImGui.SameLine();
            ImGui.TextWrapped(
                $"(item level {Roller.ConvertSealsToIlvl(LazyLoot.Config.RestrictionSealsAmnt)} and below)");
            Widgets.HelpMarker("This setting will only apply to gear able to be turned in for expert delivery.");

            Widgets.ToggleSwitchLabeled("Never pass on glamour items (Items that have an item and iLvl of 1)###NeverPassGlam",
                ref LazyLoot.Config.NeverPassGlam, wrap: true);
        }

        using (Widgets.Card("restrictLockout"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.CalendarWeek, "Weekly Lockouts");
            Widgets.ToggleSwitchLabeled("Don't roll on items or duties with a weekly lockout.",
                ref LazyLoot.Config.RestrictionWeeklyLockoutItems);
        }
    }

    private static ImTextureID GetDutyIcon(ContentFinderCondition duty)
    {
        var icon = duty is { HighEndDuty: true, ContentType.Value.RowId: 5 }
            ? Svc.Data.GetExcelSheet<ContentType>()
                .FirstOrDefault(x => x.RowId == 28).Icon
            : duty.ContentType.Value.Icon;
        if (icon == 0)
        {
            return 0;
        }

        var itemIcon = GetItemIcon(icon);
        return itemIcon?.Handle ?? default;
    }

    /// <summary>A card shown in place of an empty rule list.</summary>
    private static void EmptyState(string id, string title, string hint)
    {
        using var card = Widgets.Card(id);
        ImGuiEx.TextCentered(title);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGuiEx.TextCentered(hint);
        ImGui.PopStyleColor();
    }

    /// <summary>
    ///     The shared table for item and duty rules: an enabled toggle, an icon, the name, one radio per roll,
    ///     and a remove button. Returns after a row is removed, since the list has changed.
    /// </summary>
    private static void DrawRuleTable(string id, string iconHeader, List<CustomRestriction> rules,
        Func<CustomRestriction, (ImTextureID Icon, string Name, string? IconTooltip)> describe)
    {
        var rollWidth = Theme.Px(54f);
        using var table = ImRaii.Table(id, 8,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.RowBg |
            ImGuiTableFlags.PadOuterX);
        if (!table) return;

        ImGui.TableSetupColumn("Enabled", ImGuiTableColumnFlags.WidthFixed, Theme.Px(60f));
        ImGui.TableSetupColumn(iconHeader, ImGuiTableColumnFlags.WidthFixed, Theme.Px(36f));
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Need", ImGuiTableColumnFlags.WidthFixed, rollWidth);
        ImGui.TableSetupColumn("Greed", ImGuiTableColumnFlags.WidthFixed, rollWidth);
        ImGui.TableSetupColumn("Pass", ImGuiTableColumnFlags.WidthFixed, rollWidth);
        ImGui.TableSetupColumn("Nothing", ImGuiTableColumnFlags.WidthFixed, rollWidth);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, Theme.Px(70f));
        ImGui.TableHeadersRow();

        var iconSize = Theme.Row(24f, ImGui.GetFrameHeight());
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var (icon, name, iconTooltip) = describe(rule);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, iconSize + Theme.Px(Theme.Space.Xs));
            using var ruleId = ImRaii.PushId((int)rule.Id);

            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetFrameHeight()) / 2f + Theme.Px(2f));
            CenterInColumn(ToggleWidth);
            var enabled = rule.Enabled;
            if (Widgets.ToggleSwitch("##enabled", ref enabled))
            {
                rule.Enabled = enabled;
                LazyLoot.Config.Save();
            }

            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Theme.Px(2f));
            CenterInColumn(iconSize);
            if (icon != default)
                ImGui.Image(icon, new Vector2(iconSize));
            else
                ImGui.Dummy(new Vector2(iconSize));
            if (iconTooltip != null && ImGui.IsItemHovered())
                ImGui.SetTooltip(iconTooltip);

            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetTextLineHeight()) / 2f + Theme.Px(2f));
            ImGui.TextUnformatted(name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(name);

            foreach (var (roll, label) in new[]
                     {
                         (RollResult.Needed, "Need"), (RollResult.Greeded, "Greed"), (RollResult.Passed, "Pass"),
                         (RollResult.UnAwarded, "Nothing")
                     })
            {
                ImGui.TableNextColumn();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetFrameHeight()) / 2f + Theme.Px(2f));
                CenterInColumn(ImGui.GetFrameHeight());
                if (ImGui.RadioButton($"##{label}", rule.RollRule == roll))
                {
                    rule.RollRule = roll;
                    LazyLoot.Config.Save();
                }

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(label);
            }

            ImGui.TableNextColumn();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (iconSize - ImGui.GetFrameHeight()) / 2f + Theme.Px(2f));
            if (ImGui.Button("Remove"))
            {
                rules.RemoveAt(i);
                LazyLoot.Config.Save();
                break;
            }
        }
    }

    /// <summary>The Export / Import buttons for a rule list.</summary>
    private static void DrawExportImport(List<CustomRestriction> rules, string what, string popupName)
    {
        if (ImGui.Button($"Export##{popupName}", new Vector2(Theme.Px(70f), 0)))
        {
            var json = JsonSerializer.Serialize(rules);
            ImGui.SetClipboardText(json);
            Notify.Success($"{what} Restrictions copied to clipboard!");
        }

        ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
        if (ImGui.Button($"Import##{popupName}", new Vector2(Theme.Px(70f), 0)))
        {
            try
            {
                var userImported = ImportFromClipboard(popupName);
                if (!userImported)
                {
                    Notify.Error($"Failed to import {what.ToLowerInvariant()} restriction settings - invalid format");
                }
            }
            catch (Exception e)
            {
                e.Log();
            }
        }
    }

    /// <summary>The confirmation popup for an import. Calls <paramref name="apply"/> when the player confirms.</summary>
    private static void DrawImportConfirmation<T>(string popupName, string what, ExcelSheet<T> sheet,
        Action<List<CustomRestriction>> apply) where T : struct, IExcelRow<T>
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Md)));
        if (ImGui.BeginPopup(popupName, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (!ValidateImport(sheet))
            {
                ImGui.CloseCurrentPopup();
            }

            ImGui.TextUnformatted(
                $"Are you sure you want to replace your current {what.ToLowerInvariant()} restrictions configuration?");
            WarningText("This action cannot be undone.");
            ImGui.Spacing();

            using (ImRaii.PushColor(ImGuiCol.Button, Theme.Success))
            using (ImRaii.PushColor(ImGuiCol.ButtonHovered, Theme.Lerp(Theme.Success, Vector4.One, 0.12f)))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.OnColour(Theme.Success)))
            {
                if (ImGui.Button("Yes, replace", new Vector2(Theme.Px(120f), 0)))
                {
                    if (_importedRestrictions != null)
                    {
                        apply(_importedRestrictions);
                        LazyLoot.Config.Save();
                        Notify.Success($"Imported {what} Restrictions successfully!");
                    }

                    ImGui.CloseCurrentPopup();
                }
            }

            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Button, Theme.Danger))
            using (ImRaii.PushColor(ImGuiCol.ButtonHovered, Theme.Lerp(Theme.Danger, Vector4.One, 0.12f)))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.OnColour(Theme.Danger)))
            {
                if (ImGui.Button("No, cancel", new Vector2(-1, 0)))
                {
                    ImGui.CloseCurrentPopup();
                }
            }

            ImGui.EndPopup();
        }

        ImGui.PopStyleVar();
    }

    private static void DrawUserRestrictionItems()
    {
        WarningText("These rules override any other restriction settings, but the weekly lockout.");
        ImGui.Spacing();

        var items = LazyLoot.Config.Restrictions.Items;
        if (items.Count == 0)
        {
            EmptyState("itemsEmpty", "No items added.", "Click Add item below to start adding items.");
        }
        else
        {
            var itemSheetForRows = Svc.Data.GetExcelSheet<Item>();
            DrawRuleTable("UserRestrictionItemsTable", "Icon", items, rule =>
            {
                var item = itemSheetForRows.GetRow(rule.Id);
                var icon = GetItemIcon(item.Icon);
                return (icon?.Handle ?? default, item.Name.ToString(), null);
            });
        }

        ImGui.Spacing();
        DrawExportImport(LazyLoot.Config.Restrictions.Items, "Item", "import_item_confirmation");
        ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));

        var itemSheet = Svc.Data.GetExcelSheet<Item>();
        Utils.PopupListButton(
            buttonLabel: "Add item...",
            popupId: "item_search_add",
            popupTitle: "Search for item:",
            getResults: q =>
            {
                if (uint.TryParse(q, out var searchId))
                {
                    return itemSheet
                        .Where(x => x.RowId == searchId
                                    && x is { RowId: > 0, Name.IsEmpty: false }
                                    && LazyLoot.Config.Restrictions.Items.All(d => d.Id != x.RowId));
                }

                return itemSheet
                    .Where(x =>
                        x.Name.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
                        && x is { RowId: > 0, Name.IsEmpty: false }
                        && LazyLoot.Config.Restrictions.Items.All(d => d.Id != x.RowId));
            },
            getItemLabel: item => $" {item.Name} (ID: {item.RowId})",
            renderItem: item =>
            {
                var icon = GetItemIcon(item.Icon);
                if (icon != null)
                {
                    ImGui.Image(icon.Handle, new Vector2(16, 16) * ImGuiHelpers.GlobalScale);
                    ImGui.SameLine();
                }

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(item.Name.ToString());
                ImGui.SameLine();
            },
            onSelect: item =>
            {
                LazyLoot.Config.Restrictions.Items.Add(new CustomRestriction
                {
                    Id = item.RowId,
                    Enabled = true,
                    RollRule = RollResult.UnAwarded
                });
                LazyLoot.Config.Save();
            }
        );

        DrawImportConfirmation("import_item_confirmation", "Item", itemSheet,
            imported => LazyLoot.Config.Restrictions.Items = imported);
    }

    private static bool ValidateImport<T>(ExcelSheet<T> sheet) where T : struct, IExcelRow<T>
    {
        bool bail = false;
        foreach (var item in _importedRestrictions)
        {
            if (sheet.Any(x => x.RowId == item.Id)) continue;
            bail = true;
            Notify.Error($"Imported restriction contains invalid item ID: {item.Id}. Import cancelled.");
        }

        if (bail)
        {
            ImGui.CloseCurrentPopup();
            return false;
        }

        return true;
    }

    private static bool ImportFromClipboard(string popupname)
    {
        var clipboardText = ImGui.GetClipboardText();
        if (string.IsNullOrEmpty(clipboardText))
        {
            Notify.Error("Nothing to import on your clipboard");
            return false;
        }

        try
        {
            var result = JsonSerializer.Deserialize<List<CustomRestriction>>(clipboardText);
            if (result != null)
            {
                _importedRestrictions = result;
                ImGui.OpenPopup(popupname);
            }
        }
        catch (Exception e)
        {
            e.Log();
            return false;
        }

        return true;
    }

    private static void DrawUserRestrictionDuties()
    {
        WarningText(
            "These rules override the main restriction settings, but is overriden by the item restriction settings if they happen to collide.");
        ImGui.Spacing();

        var duties = LazyLoot.Config.Restrictions.Duties;
        if (duties.Count == 0)
        {
            EmptyState("dutiesEmpty", "No duties added.", "Click Add duty below to start adding duties.");
        }
        else
        {
            var cfcSheet = Svc.Data.GetExcelSheet<ContentFinderCondition>();
            var typeSheet = Svc.Data.GetExcelSheet<ContentType>();
            DrawRuleTable("UserRestrictionDutiesTable", "Type", duties, rule =>
            {
                var duty = cfcSheet.GetRow(rule.Id);
                var typeName = (duty is { HighEndDuty: true, ContentType.Value.RowId: 5 }
                    ? typeSheet.FirstOrDefault(x => x.RowId == 28).Name
                    : duty.ContentType.Value.Name).ToString();
                return (GetDutyIcon(duty), duty.Name.ToString(), typeName);
            });
        }

        ImGui.Spacing();
        DrawExportImport(LazyLoot.Config.Restrictions.Duties, "Duty", "import_duty_confirmation");
        ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));

        var dutySheet = Svc.Data.GetExcelSheet<ContentFinderCondition>();
        Utils.PopupListButton(
            buttonLabel: "Add duty...",
            popupId: "duty_search_add",
            popupTitle: "Search for duty:",
            getResults: q =>
            {
                if (uint.TryParse(q, out var searchId))
                {
                    return dutySheet
                        .Where(x => x.RowId == searchId
                                    && x is { RowId: > 0, Name.IsEmpty: false }
                                    && LazyLoot.Config.Restrictions.Duties.All(d => d.Id != x.RowId));
                }

                return dutySheet
                    .Where(x =>
                        x.Name.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
                        && x is { RowId: > 0, Name.IsEmpty: false }
                        && LazyLoot.Config.Restrictions.Duties.All(d => d.Id != x.RowId));
            },
            getItemLabel: duty => $" {duty.Name} (ID: {duty.RowId})",
            renderItem: duty =>
            {
                ImGui.Image(GetDutyIcon(duty), new Vector2(16, 16) * ImGuiHelpers.GlobalScale);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(duty.Name.ToString());
                ImGui.SameLine();
            },
            onSelect: duty =>
            {
                LazyLoot.Config.Restrictions.Duties.Add(new CustomRestriction
                {
                    Id = duty.RowId,
                    Enabled = true,
                    RollRule = RollResult.UnAwarded
                });
                LazyLoot.Config.Save();
            }
        );

        DrawImportConfirmation("import_duty_confirmation", "Duty", dutySheet,
            imported => LazyLoot.Config.Restrictions.Duties = imported);
    }

    private static void DrawOutput()
    {
        using (Widgets.Card("outputChat"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Comment, "Roll Result Information");
            Widgets.ToggleSwitchLabeled("Display roll information in chat.", ref LazyLoot.Config.EnableChatLogMessage);
        }

        using (Widgets.Card("outputToasts"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Bell, "Display as Toasts");
            MutedTextWrapped("Show your roll information as a pop-up toast, using the various styles below.");
            Widgets.ToggleSwitchLabeled("Quest", ref LazyLoot.Config.EnableQuestToast);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Lg));
            Widgets.ToggleSwitchLabeled("Normal", ref LazyLoot.Config.EnableNormalToast);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Lg));
            Widgets.ToggleSwitchLabeled("Error", ref LazyLoot.Config.EnableErrorToast);
        }

        using (Widgets.Card("outputDtr"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Server, "Server Info Bar (DTR)");
            Widgets.ToggleSwitchLabeled("Show LazyLoot in the Server Info Bar###LazyLootDtrEnabled",
                ref LazyLoot.Config.ShowDtrEntry);
            StatusBadge(LazyLoot.Config.ShowDtrEntry);
            MutedTextWrapped("Show/hide LazyLoot in the Dalamud Server Info Bar (DTR).");
        }
    }

    private static void DrawFulf()
    {
        using (Widgets.Card("fulfAbout"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.Magic, "Fancy Ultimate Lazy Feature");
            MutedTextWrapped(
                "Fancy Ultimate Lazy Feature (FULF) is a set and forget feature that will automatically roll on items for you instead of having to use the commands on the Rolling page.");
            ImGui.Spacing();
            CommandTable("FulfCommands",
                ("/fulf need", "Set FULF to Needing mode, where it will follow the /lazy need rules."),
                ("/fulf greed", "Set FULF to Greeding mode, where it will follow the /lazy greed rules."),
                ("/fulf pass", "Set FULF to Passing mode, where it will follow the /lazy pass rules."));
        }

        using (Widgets.Card("fulfSettings"))
        {
            Widgets.SectionHeader(FontAwesomeIcon.SlidersH, "Settings");

            Widgets.ToggleSwitchLabeled("FULF###FulfEnabled", ref LazyLoot.Config.FulfEnabled);
            StatusBadge(LazyLoot.Config.FulfEnabled);

            if (LazyLoot.Config.RestrictionWeeklyLockoutItems && LazyLoot.Config.WeeklyLockoutDutyActive)
                WarningText(
                    "Weekly Lockout Duty detected: FULF and /lazy rolls are temporarily disabled until you leave this duty or disable the weekly lockout setting.");

            ImGui.SetNextItemWidth(Theme.Px(120f));
            if (ImGui.Combo("Roll options", ref LazyLoot.Config.FulfRoll, new[] { "Need", "Greed", "Pass" }, 3))
                LazyLoot.Config.Save();

            Widgets.GroupLabel("First Roll Delay Range (In seconds)");
            ImGui.SetNextItemWidth(Theme.Px(120f));
            ImGui.DragFloat("Minimum Delay in seconds. ", ref LazyLoot.Config.FulfMinRollDelayInSeconds, 0.1F);

            if (LazyLoot.Config.FulfMinRollDelayInSeconds >= LazyLoot.Config.FulfMaxRollDelayInSeconds)
                LazyLoot.Config.FulfMinRollDelayInSeconds = LazyLoot.Config.FulfMaxRollDelayInSeconds - 0.1f;

            if (LazyLoot.Config.FulfMinRollDelayInSeconds < 1.5f) LazyLoot.Config.FulfMinRollDelayInSeconds = 1.5f;

            ImGui.SetNextItemWidth(Theme.Px(120f));
            ImGui.DragFloat("Maximum Delay in seconds. ", ref LazyLoot.Config.FulfMaxRollDelayInSeconds, 0.1F);

            if (LazyLoot.Config.FulfMaxRollDelayInSeconds <= LazyLoot.Config.FulfMinRollDelayInSeconds)
                LazyLoot.Config.FulfMaxRollDelayInSeconds = LazyLoot.Config.FulfMinRollDelayInSeconds + 0.1f;
        }
    }
}
