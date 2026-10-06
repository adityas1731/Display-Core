using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

public sealed class DashboardRecencyPresentation(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    public DateTimeOffset? LastManualRefreshAt { get; private set; }
    public DateTimeOffset? LastPresentationUpdateAt { get; private set; }

    public void ManualRefreshCompleted()
    {
        var now = _time.GetUtcNow();
        LastManualRefreshAt = now;
        LastPresentationUpdateAt = now;
    }

    public void PresentationUpdated() => LastPresentationUpdateAt = _time.GetUtcNow();

    public string Text => LastPresentationUpdateAt is not { } updated ? string.Empty
        : FormatElapsed(_time.GetUtcNow() - updated);

    private static string FormatElapsed(TimeSpan elapsed)
    {
        var seconds = Math.Max(0, (int)elapsed.TotalSeconds);
        if (seconds < 10) return "Updated just now";
        if (seconds < 60) return $"Updated {(seconds / 10) * 10}s ago";
        var minutes = seconds / 60;
        if (minutes < 60) return minutes == 1
            ? "Updated 1 min ago"
            : $"Updated {minutes} mins ago";

        return (minutes / 60) switch
        {
            1 => "Updated 1 hour ago",
            var hours => $"Updated {hours} hours ago"
        };
    }
}

public static class RefreshPresentation
{
    public static readonly TimeSpan RotationDuration = TimeSpan.FromMilliseconds(760);
    public const double ReducedMotionBusyOpacity = .55;
    public static bool UsesRotation(bool animationsEnabled) => animationsEnabled;

    public static TimeSpan RemainingToRotationBoundary(TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero) return RotationDuration;
        var remainder = elapsed.Ticks % RotationDuration.Ticks;
        return remainder == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(RotationDuration.Ticks - remainder);
    }
}

public static class TransientToastPresentation
{
    public static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(3220);
    public static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(600);
    public static readonly TimeSpan TotalDuration = FadeInDuration + HoldDuration + FadeOutDuration;

    public static string Message(string title, string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? title : $"{title} — {detail}";
}

public static class TransientBannerPresentation
{
    public static readonly TimeSpan FullyVisibleDuration = TimeSpan.FromSeconds(9);
    public static readonly TimeSpan FadeOutDuration = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan TotalDuration = FullyVisibleDuration + FadeOutDuration;

    public static string Signature(string title, string message, int severity) =>
        $"{severity}|{title}|{message}";
}

public static class MotionPresentation
{
    public static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(260);
    public static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan PageDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan StateDuration = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan ThemeDuration = TimeSpan.FromMilliseconds(200);
    public const double PageOffset = 6;

    public static double EaseOut(double progress)
    {
        var value = Math.Clamp(progress, 0, 1);
        return 1 - Math.Pow(1 - value, 4);
    }
    public static double EaseInOut(double progress)
    {
        var value = Math.Clamp(progress, 0, 1);
        return value < .5 ? 4 * value * value * value : 1 - Math.Pow(-2 * value + 2, 3) / 2;
    }
}

public sealed class RefreshInteractionState
{
    public bool IsRefreshing { get; private set; }
    public bool TryBegin()
    {
        if (IsRefreshing) return false;
        IsRefreshing = true;
        return true;
    }
    public void End() => IsRefreshing = false;
}
public static class DashboardPresentation
{
    public static string ActiveCount(int count) => $"{count} Active {(count == 1 ? "Display" : "Displays")}";
    public static IEnumerable<ProfileListPresentation> OrderedProfiles(IEnumerable<ProfileListPresentation> profiles) =>
        profiles.OrderByDescending(p => p.MatchesCurrent).ThenBy(p => p.Preview.Profile.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Preview.Profile.Id);
}

public static class DisplayTroubleshootingPresentation
{
    public static string RefreshResult(int displayCount) => displayCount switch
    {
        <= 0 => "Check the monitor's power, cable, and input, then open Windows Display Settings.",
        1 => "1 display found",
        _ => $"{displayCount} displays found"
    };
}

public static class DrawerPresentation
{
    public const double OverlayBreakpoint = 1040;
    public static bool UsesOverlay(double availableWidth) => availableWidth < OverlayBreakpoint;
    public static double OverlayWidth(double availableWidth) =>
        Math.Min(480, Math.Max(400, availableWidth * .46));
}

public static class ContextPanelPresentation
{
    public const double DashboardOverlayBreakpoint = 900;
    public const double WallpaperOverlayBreakpoint = 1000;
    public const double TopInset = 14;
    public const double MaximumBottomInset = 84;
    public const double MinimumBottomInset = 20;

    public static bool DashboardUsesOverlay(double availableWidth) =>
        availableWidth < DashboardOverlayBreakpoint;

    public static double DashboardWidth(double availableWidth) =>
        Math.Min(440, Math.Max(400, availableWidth * .38));

    public static bool WallpaperUsesOverlay(double availableWidth) =>
        availableWidth < WallpaperOverlayBreakpoint;

    public static double WallpaperWidth(double availableWidth) =>
        Math.Min(420, Math.Max(360, availableWidth * .34));

    public static double BottomInset(double availableHeight) =>
        !double.IsFinite(availableHeight) || availableHeight <= 0
            ? MinimumBottomInset
            : Math.Clamp((availableHeight - 420) * .2, MinimumBottomInset, MaximumBottomInset);
}

public static class DisplaysWorkspacePresentation
{
    public const double MinimumHeight = 420;
    public const double MaximumHeight = 600;
    public const double ViewportShare = .6;

    // No width breakpoint or dependency on asynchronously measured settings content.
    public static double HeightForViewport(double viewportHeight) =>
        !double.IsFinite(viewportHeight) || viewportHeight <= 0
            ? MinimumHeight
            : Math.Clamp(viewportHeight * ViewportShare, MinimumHeight, MaximumHeight);
}

public static class TopologyViewportPresentation
{
    public const double MinimumHeight = 280;
    public const double MaximumHeight = 520;
    public const double MaximumCompositionWidth = 1040;
    private const double HorizontalInset = 16;
    private const double CaptionAllowance = 58;

    public static double HeightForWidth(double availableWidth, double topologyWidth, double topologyHeight)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0
            || !double.IsFinite(topologyWidth) || topologyWidth <= 0
            || !double.IsFinite(topologyHeight) || topologyHeight <= 0)
            return MinimumHeight;

        var compositionWidth = Math.Min(MaximumCompositionWidth,
            Math.Max(1, availableWidth - HorizontalInset));
        return Math.Clamp(compositionWidth * topologyHeight / topologyWidth + CaptionAllowance,
            MinimumHeight, MaximumHeight);
    }
}

public readonly record struct WallpaperGalleryLayout(int Columns, double ItemWidth)
{
    public const double TargetItemWidth = 210;
    public const double ItemSpacing = 12;
    public const double ViewportAllowance = 24;
    public const double MinimumItemWidth = 160;
    public const double CardChromeHeight = 92;
    public const double MinimumPreviewHeight = 104;
    public const double MaximumPreviewHeight = 168;

    public static WallpaperGalleryLayout Measure(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0) return new(3, TargetItemWidth);
        var usableWidth = Math.Max(MinimumItemWidth, availableWidth - ViewportAllowance);
        var columns = Math.Clamp(
            (int)Math.Floor((usableWidth + ItemSpacing) / (TargetItemWidth + ItemSpacing)), 1, 5);
        return new(columns, Math.Max(MinimumItemWidth, usableWidth / columns));
    }

    public static double CardWidth(double itemWidth) =>
        Math.Max(MinimumItemWidth, itemWidth - ItemSpacing);

    public static double PreviewHeight(double itemWidth) =>
        Math.Clamp(CardWidth(itemWidth) * 9d / 16d,
            MinimumPreviewHeight, MaximumPreviewHeight);

    public static double CardHeight(double itemWidth) =>
        PreviewHeight(itemWidth) + CardChromeHeight;

    public static double ItemHeight(double itemWidth) =>
        CardHeight(itemWidth) + ItemSpacing;
}

public static class WallpaperSelectionPresentation
{
    public const double SelectorSize = 18;
    public const double SelectorCornerRadius = 4.5;
    public const double SelectorInset = 9;
}

// Geometry for the Profiles list only; editor state and profile commands are unchanged.
public readonly record struct ProfilesListLayout(double Width, double Left)
{
    public const double MaximumWidth = 1100;
    public const double EditorShare = .34;
    public const double EditorGap = 22;

    public static ProfilesListLayout Measure(double availableWidth, double editorShare, bool alignLeft)
    {
        var available = double.IsFinite(availableWidth) && availableWidth > 0 ? availableWidth : MaximumWidth;
        var share = double.IsFinite(editorShare) ? Math.Clamp(editorShare, 0, 1) : 0;
        var paneWidth = Math.Max(1, available * (1 - share));
        var width = Math.Min(MaximumWidth, paneWidth);
        return new(width, alignLeft ? 0 : (paneWidth - width) / 2);
    }
}

public static class ProfilePreviewPresentation
{
    public const double DashboardMinimumWidth = 148;
    public const double DashboardMaximumWidth = 180;
    public const double DashboardHeight = 94;
    public const double ProfilesMinimumWidth = 160;
    public const double ProfilesMaximumWidth = 230;
    public const double ProfilesHeight = 96;
    public const double ProfilesRowViewportInset = 12;
    public const double ProfilesRowInitialWidth = ProfilesListLayout.MaximumWidth - ProfilesRowViewportInset;

    public static double DashboardWidth(double availableWidth) =>
        ResponsiveWidth(availableWidth, .48, DashboardMinimumWidth, DashboardMaximumWidth);

    public static double ProfilesWidth(double availableWidth) =>
        ResponsiveWidth(availableWidth, .27, ProfilesMinimumWidth, ProfilesMaximumWidth);

    public static double ProfilesRowWidth(double availableWidth) => availableWidth <= 0
        ? ProfilesRowInitialWidth
        : Math.Max(1, availableWidth - ProfilesRowViewportInset);

    public static int DecodePixelWidth(int requestedWidth) => requestedWidth switch
    {
        <= 256 => 256,
        <= 512 => 512,
        <= 1024 => 1024,
        _ => requestedWidth
    };

    private static double ResponsiveWidth(double availableWidth, double share, double minimum, double maximum) =>
        !double.IsFinite(availableWidth) || availableWidth <= 0
            ? maximum
            : Math.Clamp(availableWidth * share, minimum, maximum);
}

public static class ScrollRouting
{
    public static bool TryGetFallbackTarget(
        double offsetBeforeNativeHandling,
        double currentOffset,
        double scrollableHeight,
        int wheelDelta,
        out double targetOffset)
    {
        targetOffset = currentOffset;
        if (Math.Abs(currentOffset - offsetBeforeNativeHandling) > .01) return false;
        return TryGetTargetOffset(currentOffset, scrollableHeight, wheelDelta, out targetOffset);
    }

    public static bool TryGetTargetOffset(
        double currentOffset,
        double scrollableHeight,
        int wheelDelta,
        out double targetOffset)
    {
        targetOffset = currentOffset;
        if (!double.IsFinite(currentOffset) || !double.IsFinite(scrollableHeight)
            || scrollableHeight <= 0 || wheelDelta == 0)
            return false;

        targetOffset = Math.Clamp(currentOffset - wheelDelta, 0, scrollableHeight);
        return Math.Abs(targetOffset - currentOffset) > .01;
    }

    public static TNode? FindNearest<TNode>(
        TNode? start,
        Func<TNode, TNode?> parent,
        Func<TNode, bool> isScrollableOwner)
        where TNode : class
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(isScrollableOwner);
        for (var current = start; current is not null; current = parent(current))
            if (isScrollableOwner(current)) return current;
        return null;
    }
}

public sealed class ProfileCreationState
{
    private readonly HashSet<DisplayIdentity> _selected = [];
    public bool IsOpen { get; private set; }
    public string Name { get; set; } = string.Empty;
    public IReadOnlySet<DisplayIdentity> Selected => _selected;
    public void Open(IEnumerable<DisplayIdentity> active)
    { _selected.Clear(); _selected.UnionWith(active); Name = string.Empty; IsOpen = true; }
    public void Select(DisplayIdentity id, bool enabled)
    { if (enabled) _selected.Add(id); else _selected.Remove(id); }
    public void Close() { IsOpen = false; _selected.Clear(); Name = string.Empty; }
}
