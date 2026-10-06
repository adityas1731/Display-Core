using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace DisplayCore.App.Controls;

public sealed class ProfileDragHandle : Button
{
    public ProfileDragHandle() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeAll);

    public event PointerEventHandler? DragReleased;

    protected override void OnPointerReleased(PointerRoutedEventArgs args)
    {
        // Finish the drop before Button's default release clears pointer capture.
        DragReleased?.Invoke(this, args);
        if (!args.Handled) base.OnPointerReleased(args);
    }
}
