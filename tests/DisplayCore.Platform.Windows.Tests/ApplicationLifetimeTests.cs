using DisplayCore.Application.Background;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class ApplicationLifetimeTests
{
    [TestMethod]
    public void Normal_close_hides_without_terminating()
    {
        var window = new Window();
        var cleanup = 0;
        var terminate = 0;
        var lifetime = new ApplicationLifetimeController(window, () => cleanup++, () => terminate++);

        Assert.IsTrue(lifetime.HandleCloseRequested());

        Assert.AreEqual(1, window.Hidden);
        Assert.AreEqual(0, window.Closed);
        Assert.AreEqual(0, cleanup);
        Assert.AreEqual(0, terminate);
    }

    [TestMethod]
    public void Explicit_exit_cleans_up_closes_and_terminates_once()
    {
        var window = new Window();
        var cleanup = 0;
        var terminate = 0;
        var lifetime = new ApplicationLifetimeController(window, () => cleanup++, () => terminate++);

        lifetime.Exit();
        lifetime.Exit();

        Assert.AreEqual(1, cleanup);
        Assert.AreEqual(1, window.Closed);
        Assert.AreEqual(1, terminate);
        Assert.IsTrue(lifetime.IsExiting);
    }

    [TestMethod]
    public void Foreground_second_activation_shows_existing_window()
    {
        var window = new Window();
        var lifetime = new ApplicationLifetimeController(window, () => { }, () => { });

        lifetime.HandleSecondActivation(background: false);
        lifetime.HandleSecondActivation(background: true);

        Assert.AreEqual(1, window.Shown);
    }

    [TestMethod]
    public void Background_start_does_not_show_window()
    {
        var window = new Window();
        var lifetime = new ApplicationLifetimeController(window, () => { }, () => { });

        lifetime.Start(background: true);

        Assert.AreEqual(0, window.Shown);
        Assert.AreEqual(1, window.Hidden);
    }

    [TestMethod]
    public void Throwing_logger_cannot_change_lifetime_behavior()
    {
        var window = new Window();
        var cleanup = 0;
        var lifetime = new ApplicationLifetimeController(window, () => cleanup++, () => { },
            new ThrowingLogger<ApplicationLifetimeController>());

        lifetime.Start(background: false);
        lifetime.Exit();

        Assert.AreEqual(1, window.Shown);
        Assert.AreEqual(1, window.Closed);
        Assert.AreEqual(1, cleanup);
    }

    private sealed class Window : IBackgroundWindow
    {
        public int Shown, Hidden, Closed;
        public void ShowAndActivate() => Shown++;
        public void Hide() => Hidden++;
        public void CloseForExit() => Closed++;
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => throw new InvalidOperationException();
        public bool IsEnabled(LogLevel logLevel) => throw new InvalidOperationException();
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => throw new InvalidOperationException();
    }
}
