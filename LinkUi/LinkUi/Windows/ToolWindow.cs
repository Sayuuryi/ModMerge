using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace LinkUi;

/// <summary>
/// A Dalamud window with LinkUi's own header instead of the title bar: plugin icon, title, subtitle, the
/// plugin's <see cref="HeaderActions"/>, then collapse, options and close. Collapsing (the button, or a double-click
/// on the header) shrinks the window to its header until it is expanded again. The window's pin, click-through,
/// stay-on-top and opacity are kept in the host's window store. Draw the window's body in <see cref="DrawContent"/>.
/// The stored pin, click-through and stay on top are applied when the window first opens and win over values
/// set before that, so set them through the window once it has opened. A window with nothing stored keeps
/// what it has then (Dalamud's saved preset) and stores that.
/// </summary>
public abstract partial class ToolWindow : Window
{
    /// <summary>Flags that belong to the content child rather than the outer window.</summary>
    private const ImGuiWindowFlags ContentMask = ImGuiWindowFlags.MenuBar | ImGuiWindowFlags.NoScrollbar
        | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.HorizontalScrollbar
        | ImGuiWindowFlags.AlwaysVerticalScrollbar | ImGuiWindowFlags.AlwaysHorizontalScrollbar;

    /// <summary>The outer window always has these: the header replaces the title bar.</summary>
    private const ImGuiWindowFlags Chrome = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse;

    private const ImGuiWindowFlags ScrollFlags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    /// <summary>A collapsed window is only its header: it neither resizes nor scrolls.</summary>
    private const ImGuiWindowFlags CollapsedFlags = ImGuiWindowFlags.NoResize | ScrollFlags;

    private const string ContentId = "##lu-content";

    private readonly LinkUiHost host;

    /// <summary>The window name <see cref="title"/> and <see cref="storeId"/> were split from.</summary>
    private string? splitName;

    private string title = string.Empty;
    private string storeId = string.Empty;
    private bool prefsApplied;

    /// <summary>The flags PreDraw added to the outer window last frame, so they never count as the consumer's.</summary>
    private ImGuiWindowFlags forced;

    /// <summary>The header's natural width this frame, which a self-sizing window keeps room for.</summary>
    private float headerNaturalWidth;

    private bool collapsed;

    /// <summary>The window's size when it was collapsed, given back when it expands.</summary>
    private Vector2 expandedSize;

    /// <summary>
    /// The consumer's <c>Size</c> and <c>SizeConstraints</c>, held while collapsed: Dalamud applies them after
    /// PreDraw, so they would undo the header-high size. Put back on expand.
    /// </summary>
    private Vector2? heldSize;
    private ImGuiCond heldSizeCondition;
    private WindowSizeConstraints? heldConstraints;

    /// <summary>How many style vars PreDraw pushed, so PostDraw pops the same.</summary>
    private int preDrawVars;

    /// <exception cref="InvalidOperationException">No <see cref="LinkUiHost"/> exists yet.</exception>
    protected ToolWindow(string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
        : base(name, (flags & ~ContentMask) | Chrome)
    {
        host = LinkUiHost.Current ?? throw new InvalidOperationException("Create the LinkUiHost before any ToolWindow.");
        ContentFlags = flags & ContentMask;
        AllowCollapse = (flags & ImGuiWindowFlags.NoCollapse) == 0;
    }

    /// <summary>Shows the header's collapse button. False for a window created with <c>NoCollapse</c>.</summary>
    public bool AllowCollapse { get; set; }

    /// <summary>The window is folded into its header, so its real size is only the header's.</summary>
    public bool IsCollapsed => collapsed;

    /// <summary>Muted text after the title, such as the open file; null for none.</summary>
    public string? Subtitle { get; set; }

    /// <summary>The plugin's header buttons, left to right. They move into the options menu when the window is narrow.</summary>
    public List<HeaderAction> HeaderActions { get; } = new();

    /// <summary>
    /// Flags for the content child (menu bar and scrolling); remove them here. Content flags added to <c>Flags</c>
    /// later move here on the next frame, except <c>NoScrollbar</c> and <c>NoScrollWithMouse</c>, which stay on the
    /// outer window. A window with <c>AlwaysAutoResize</c> has no content child, so these are ignored there.
    /// </summary>
    public ImGuiWindowFlags ContentFlags { get; set; }

    /// <summary>The window's body, drawn below the header.</summary>
    protected abstract void DrawContent();

    /// <summary>Runs at the end of <see cref="PreDraw"/>, before the window begins.</summary>
    protected virtual void OnPreDraw()
    {
    }

    /// <summary>
    /// Draws extra rows in the options menu, after the opacity slider and before "Plugin actions" when the actions
    /// fold into the menu. Runs inside the open menu.
    /// </summary>
    protected virtual void DrawExtraOptions()
    {
    }

    /// <summary>Runs in <see cref="PostDraw"/>, after the window ends and the window's own style pushes are popped.</summary>
    protected virtual void OnPostDraw()
    {
    }

    public sealed override void PreDraw()
    {
        SplitName();
        var prefs = host.Windows.Get(storeId);
        if (!prefsApplied)
        {
            // Dalamud restores its own preset just before the first PreDraw: stored values win. A window with
            // none yet (first open after an upgrade) keeps Dalamud's, and SyncPrefs stores them.
            prefsApplied = true;
            if (host.Windows.TryGet(storeId, out var stored))
            {
                IsPinned = stored.Pinned;
                IsClickthrough = stored.ClickThrough;
                IsTopMost = stored.TopMost;
                if (stored.Collapsed)
                {
                    collapsed = true;
                    expandedSize = new Vector2(stored.ExpandedWidth, stored.ExpandedHeight);
                }
            }
        }

        // The scroll flags stay on the outer window (the child scrolls), except when it sizes itself.
        // Last frame's forced flags are stripped first, so turning AlwaysAutoResize on or off never moves them into the child.
        var incoming = Flags & ~(Chrome | forced);
        ContentFlags |= incoming & ContentMask;
        var own = incoming & ~ContentMask;
        var extra = (own & ImGuiWindowFlags.AlwaysAutoResize) == 0 ? ScrollFlags : ImGuiWindowFlags.None;
        if (collapsed)
            extra |= CollapsedFlags;
        Flags = own | Chrome | extra;
        forced = extra & ~own;
        HoldSizeWhileCollapsed();

        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, prefs.Opacity);
        // A self-sizing window keeps its real padding, so ImGui's fit adds it on both sides and a row that
        // fills the content region fits exactly; otherwise the content child pads itself.
        var autoSize = (Flags & ImGuiWindowFlags.AlwaysAutoResize) != 0;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, autoSize ? Theme.Current.Metrics.WindowPadding : Vector2.Zero);
        preDrawVars = 2;
        if (collapsed)
        {
            // ImGui's minimum window height could be taller than the header.
            ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, ImGui.GetStyle().WindowMinSize with { Y = 1 });
            preDrawVars++;
            ImGui.SetNextWindowSize(new Vector2(expandedSize.X, ImGui.GetFrameHeight() + Theme.Current.Metrics.HeaderExtra), ImGuiCond.Always);
        }
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Current.Palette.WindowBorder);
        try
        {
            OnPreDraw();
        }
        catch
        {
            // Dalamud skips PostDraw when PreDraw throws.
            PopPreDraw();
            throw;
        }
    }

    public sealed override void Draw()
    {
        SplitName();
        if (collapsed && !AllowCollapse)
            SetCollapsed(false);
        var p = Theme.Current.Palette;
        var m = Theme.Current.Metrics;
        var windowPos = ImGui.GetWindowPos();
        var headerHeight = ImGui.GetFrameHeight() + m.HeaderExtra;
        // The open options menu takes focus from the window, but the window still reads as focused.
        var focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || ImGui.IsPopupOpen(OptionsPopup);

        // Read once: the header and the menu index the same count, and clicks run only after both,
        // so a handler that changes the list can't move it under them.
        var actionCount = HeaderActions.Count;
        var clicked = DrawHeader(windowPos, headerHeight, focused, actionCount, out var layout, out var optionsAnchor, out headerNaturalWidth);
        clicked = DrawOptions(layout.ActionsInMenu, actionCount, optionsAnchor) ?? clicked;
        clicked?.OnClick();
        // Before the content, so a content exception can't lose a change made in the header or menu.
        SyncPrefs();

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, m.WindowPadding);
        ImGui.PushStyleColor(ImGuiCol.Border, p.Border);
        try
        {
            if ((Flags & ImGuiWindowFlags.AlwaysAutoResize) != 0)
                DrawAutoResizeContent(windowPos, headerHeight, m);
            else
                DrawChildContent(windowPos, headerHeight, collapsed ? MathF.Max(1, expandedSize.Y - headerHeight) : 0);
        }
        finally
        {
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
        }
    }

    public sealed override void PostDraw()
    {
        // Pops can't throw, so popping first keeps the stack safe and the consumer's code runs outside our pushes.
        PopPreDraw();
        OnPostDraw();
    }

    private void PopPreDraw()
    {
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(preDrawVars);
    }

    /// <summary>
    /// Folds the window into its header or gives back the size it had. Runs inside the window (Draw), where
    /// <c>SetWindowSize</c> applies to it. The content still draws while folded, clipped away, so per-frame work goes on.
    /// </summary>
    private void SetCollapsed(bool value)
    {
        if (value == collapsed)
            return;
        collapsed = value;
        if (value)
        {
            expandedSize = ImGui.GetWindowSize();
            return;
        }
        if (heldSize is { } size)
        {
            Size = size;
            SizeCondition = heldSizeCondition;
            heldSize = null;
        }
        if (heldConstraints is { } constraints)
        {
            SizeConstraints = constraints;
            heldConstraints = null;
        }
        // A self-sizing window fits itself again.
        if ((Flags & ImGuiWindowFlags.AlwaysAutoResize) == 0)
            ImGui.SetWindowSize(expandedSize);
    }

    /// <summary>Takes the consumer's size settings out of Dalamud's reach while collapsed, including ones set since last frame.</summary>
    private void HoldSizeWhileCollapsed()
    {
        if (!collapsed)
            return;
        if (Size is { } size)
        {
            heldSize = size;
            heldSizeCondition = SizeCondition;
            Size = null;
        }
        if (SizeConstraints is { } constraints)
        {
            heldConstraints = constraints;
            SizeConstraints = null;
        }
    }

    /// <summary>
    /// The content in a child under the header that scrolls on its own; its background stays the window's.
    /// <paramref name="height"/> 0 fills the window; a collapsed window lays it out at its expanded height, clipped away.
    /// </summary>
    private void DrawChildContent(Vector2 windowPos, float headerHeight, float height)
    {
        ImGui.SetCursorScreenPos(windowPos + new Vector2(0, headerHeight));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        try
        {
            ImGui.BeginChild(ContentId, new Vector2(0, height), false, ContentFlags | ImGuiWindowFlags.AlwaysUseWindowPadding);
        }
        finally
        {
            // Only the content child is transparent: nested children keep the panel colour.
            ImGui.PopStyleColor();
        }
        try
        {
            // Even when the child is fully clipped: windows run per-frame work (polling, preview pumps) in DrawContent.
            DrawContent();
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    /// <summary>
    /// A self-sizing window has no child: the content sits in a group under the header, inside the window's
    /// own padding, which ImGui's fit adds back on every side. A last item keeps room for the header's natural width.
    /// </summary>
    private void DrawAutoResizeContent(Vector2 windowPos, float headerHeight, in Metrics m)
    {
        ImGui.SetCursorPos(new Vector2(m.WindowPadding.X, headerHeight + m.WindowPadding.Y));
        ImGui.BeginGroup();
        try
        {
            DrawContent();
        }
        finally
        {
            ImGui.EndGroup();
            // The fit is the content width, truncated, plus both paddings: the content reaches the natural width
            // less both paddings, rounded up, plus half a pixel so the float sum can't truncate a pixel short.
            var start = windowPos.X + ImGui.GetCursorStartPos().X;
            var right = start + MathF.Ceiling(headerNaturalWidth - 2 * m.WindowPadding.X) + 0.5f;
            // On the group's line with no height, so it widens the fit without adding a row below the content.
            ImGui.SameLine(0, 0);
            ImGui.Dummy(new Vector2(MathF.Max(0, right - ImGui.GetCursorScreenPos().X), 0));
        }
    }

    /// <summary>Splits the window name into the header title and the store id, only when the name changes.</summary>
    private void SplitName()
    {
        var name = WindowName;
        if (string.Equals(name, splitName, StringComparison.Ordinal))  // a name rebuilt every frame with the same text splits once
            return;
        splitName = name;
        title = WindowText.Title(name);
        storeId = WindowText.Id(name);
    }

    /// <summary>
    /// Saves pin, click-through, stay on top and collapsed when they differ from the store, whoever changed them.
    /// Opacity is saved by the options menu when a drag ends.
    /// </summary>
    private void SyncPrefs()
    {
        var store = host.Windows;
        var stored = store.Get(storeId);
        var now = new WindowPrefs(stored.Opacity, IsPinned, IsClickthrough, IsTopMost, collapsed,
            collapsed ? expandedSize.X : 0, collapsed ? expandedSize.Y : 0);
        if (now == stored)
            return;
        store.Set(storeId, now);
        store.Save();
    }
}
