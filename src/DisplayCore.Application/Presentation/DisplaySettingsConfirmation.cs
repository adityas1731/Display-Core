namespace DisplayCore.Application.Presentation;

public enum DisplaySettingsConfirmationDecision
{
    Pending,
    Keep,
    ManualRevert,
    TimeoutRevert
}

public enum DisplaySettingsConfirmationKey
{
    Other,
    Enter,
    Escape
}

/// <summary>Shared, UI-independent countdown state for every confirmation surface.</summary>
public sealed class DisplaySettingsConfirmationState
{
    public int RemainingSeconds { get; private set; }
    public DisplaySettingsConfirmationDecision Decision { get; private set; }
        = DisplaySettingsConfirmationDecision.Pending;
    public bool IsPending => Decision == DisplaySettingsConfirmationDecision.Pending;

    public void Start(int seconds)
    {
        if (seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        RemainingSeconds = seconds;
        Decision = DisplaySettingsConfirmationDecision.Pending;
    }

    public bool Tick()
    {
        if (!IsPending) return false;
        RemainingSeconds = Math.Max(0, RemainingSeconds - 1);
        if (RemainingSeconds > 0) return false;
        Decision = DisplaySettingsConfirmationDecision.TimeoutRevert;
        return true;
    }

    public bool Handle(DisplaySettingsConfirmationKey key) => key switch
    {
        DisplaySettingsConfirmationKey.Enter => Keep(),
        DisplaySettingsConfirmationKey.Escape => Revert(),
        _ => false
    };

    public bool Keep()
    {
        if (!IsPending) return false;
        Decision = DisplaySettingsConfirmationDecision.Keep;
        return true;
    }

    public bool Revert()
    {
        if (!IsPending) return false;
        Decision = DisplaySettingsConfirmationDecision.ManualRevert;
        return true;
    }

    // Display notifications are deliberately irrelevant while a provisional transaction exists.
    public void ObserveTopologyNotification() { }
}
