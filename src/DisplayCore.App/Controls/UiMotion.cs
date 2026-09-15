using Microsoft.UI.Xaml.Media;

namespace DisplayCore.App.Controls;

internal static class UiMotion
{
    public static Task NextFrameAsync()
    {
        var completion = new TaskCompletionSource();
        EventHandler<object>? rendering = null;
        rendering = (_, _) =>
        {
            CompositionTarget.Rendering -= rendering;
            completion.TrySetResult();
        };
        CompositionTarget.Rendering += rendering;
        return completion.Task;
    }
}
