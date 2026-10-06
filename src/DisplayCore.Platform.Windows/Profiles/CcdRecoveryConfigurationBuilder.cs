using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Profiles;

internal static class CcdRecoveryConfigurationBuilder
{
    internal static CcdRecoveryConfiguration Build(CcdRecoverySnapshot snapshot,
        Func<CcdNative.PathInfo, CcdNative.Size2D> preferredSize)
    {
        var active = snapshot.ActiveConfiguration.Paths;
        var connected = NativeDisplayRecoveryApi.ConnectedTargets(snapshot.AvailablePaths.Concat(active));
        if (connected.Length != snapshot.AvailableTargets || active.Length == 0)
            throw new DisplayDiscoveryException("Connected display topology changed during recovery preparation.");

        var activeKeys = active.Select(NativeDisplayRecoveryApi.TargetKey).ToHashSet(StringComparer.Ordinal);
        // Keep the existing path priority (and primary display) before appending new targets.
        var keys = active.Select(NativeDisplayRecoveryApi.TargetKey)
            .Concat(connected.Select(NativeDisplayRecoveryApi.TargetKey).Where(key => !activeKeys.Contains(key)))
            .Distinct(StringComparer.Ordinal).ToArray();
        var available = snapshot.AvailablePaths.Concat(active).ToArray();
        var candidates = keys.Select(key => available
            .Where(path => NativeDisplayRecoveryApi.TargetKey(path) == key
                && (path.Target.Available != 0 || (path.Flags & CcdNative.PathActive) != 0))
            .OrderByDescending(path => (path.Flags & CcdNative.PathActive) != 0)
            .DistinctBy(path => (path.Source.Adapter, path.Source.Id)).ToArray()).ToArray();
        var routes = new CcdNative.PathInfo[keys.Length];
        var usedSources = new HashSet<(CcdNative.Luid, uint)>();
        if (!Select(0))
            throw new DisplayDiscoveryException("No collision-free source route exists for all connected displays.");

        var modes = new CcdNative.ModeInfo[keys.Length];
        var rightEdge = active.Max(path =>
        {
            var mode = DisplayMapper.SourceMode(path, snapshot.ActiveConfiguration.Modes);
            return checked(mode.X + (int)(path.Target.Rotation is 2 or 4 ? mode.Height : mode.Width));
        });
        for (var index = 0; index < routes.Length; index++)
        {
            var path = routes[index];
            var previous = active.FirstOrDefault(item => NativeDisplayRecoveryApi.TargetKey(item) == keys[index]);
            CcdNative.SourceMode source;
            if ((previous.Flags & CcdNative.PathActive) != 0)
            {
                source = DisplayMapper.SourceMode(previous, snapshot.ActiveConfiguration.Modes);
                // Retain rotation and the exact refresh rational of already active displays.
                path.Target = previous.Target;
            }
            else
            {
                var size = preferredSize(path);
                if (size.Width == 0 || size.Height == 0 || size.Width > int.MaxValue || size.Height > int.MaxValue)
                    throw new DisplayDiscoveryException("Windows returned an invalid preferred display size.");
                path.Target.Rotation = path.Target.Rotation is >= 1 and <= 4 ? path.Target.Rotation : 1;
                path.Target.RefreshRate = default;
                path.Target.ScanLineOrdering = 0;
                source = new() { Width = size.Width, Height = size.Height, PixelFormat = 4, X = rightEdge, Y = 0 };
                rightEdge = checked(rightEdge + (int)(path.Target.Rotation is 2 or 4 ? size.Height : size.Width));
            }
            path.Flags = CcdNative.PathActive | (path.Flags & CcdNative.PathSupportVirtualMode);
            path.Source.ModeIndex = (path.Flags & CcdNative.PathSupportVirtualMode) != 0
                ? (uint)index << 16 | 0xffffu : (uint)index;
            // Windows supplies the signal mode; never reuse stale inactive mode indexes.
            path.Target.ModeIndex = uint.MaxValue;
            routes[index] = path;
            modes[index] = new() { Type = 1, Id = path.Source.Id, Adapter = path.Source.Adapter, Source = source };
        }
        return new(routes, modes);

        bool Select(int index)
        {
            if (index == candidates.Length) return true;
            foreach (var path in candidates[index])
            {
                var source = (path.Source.Adapter, path.Source.Id);
                if (!usedSources.Add(source)) continue;
                routes[index] = path;
                if (Select(index + 1)) return true;
                usedSources.Remove(source);
            }
            return false;
        }
    }
}
