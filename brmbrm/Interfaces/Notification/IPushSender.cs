namespace BrmBrm.Interfaces;

/// <summary>A device to push to. <see cref="Environment"/> is "sandbox" (Xcode builds) or "production" (TestFlight / App Store).</summary>
public record PushDevice(string Token, string Environment);

/// <summary>
/// One push. <see cref="Badge"/> is the app icon number (unread notifications); <see cref="ThreadId"/>
/// groups pushes about the same ride or chat on the lock screen.
/// </summary>
public record PushMessage(string Title, string Body, IReadOnlyDictionary<string, string> Data, int? Badge = null, string? ThreadId = null);

public interface IPushSender
{
    /// <summary>Sends the push to every device and returns the tokens Apple says are no longer valid, so they can be deleted.</summary>
    Task<IReadOnlyCollection<string>> SendAsync(IReadOnlyCollection<PushDevice> devices, PushMessage message, CancellationToken ct);
}
