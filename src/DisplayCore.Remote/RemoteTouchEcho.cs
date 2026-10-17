namespace DisplayCore.Remote;

// Deliberate consent only; slider input is not cryptographic identity proof.
public sealed record TouchEchoSnapshot(long Sequence = 0, string Type = "pending", double Progress = 0,
    bool Active = false, bool DesktopApproved = false, bool MobileApproved = false);

public sealed record TouchEchoInput(string Type, long Sequence, double Progress = 0);

public static class TouchEchoApproval
{
    public const double CompletionThreshold = .93;
}
