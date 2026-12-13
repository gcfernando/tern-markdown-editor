using Avalonia;
using Avalonia.Controls;

namespace Tern.Desktop.Views;

/// <summary>
/// Observes an application-level resource without keeping the bound control alive. Avalonia's own
/// <c>Application.GetResourceObservable</c> subscribes the control to the application's long-lived
/// event, so every closed window or panel that bound a size, gap or padding stayed in memory.
/// </summary>
internal static class AppResourceFeed
{
    private static readonly List<Subscription> Live = [];
    private static WeakReference<Application>? _hooked;

    public static IObservable<object?> Observe(string key) => new Feed(key);

    private static void Hook(Application app)
    {
        Application? current = null;
        if (_hooked?.TryGetTarget(out current) == true && ReferenceEquals(current, app)) return;
        if (current is not null) current.ResourcesChanged -= OnChanged;
        app.ResourcesChanged += OnChanged;
        _hooked = new WeakReference<Application>(app);
    }

    private static void OnChanged(object? sender, ResourcesChangedEventArgs e)
    {
        Subscription[] snapshot;
        lock (Live) { Live.RemoveAll(item => !item.IsAlive); snapshot = [.. Live]; }
        foreach (var item in snapshot) item.Push();
    }

    private static object? Lookup(string key)
    {
        var app = Application.Current;
        return app is not null && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : AvaloniaProperty.UnsetValue;
    }

    private sealed class Feed(string key) : IObservable<object?>
    {
        public IDisposable Subscribe(IObserver<object?> observer)
        {
            var subscription = new Subscription(key, observer);
            if (Application.Current is { } app)
            {
                lock (Live)
                {
                    if (Live.Count > 256) Live.RemoveAll(item => !item.IsAlive);
                    Live.Add(subscription);
                }
                Hook(app);
            }
            subscription.Push();
            return subscription;
        }
    }

    private sealed class Subscription(string key, IObserver<object?> observer) : IDisposable
    {
        private readonly WeakReference<IObserver<object?>> _observer = new(observer);
        private bool _disposed;

        public bool IsAlive => !_disposed && _observer.TryGetTarget(out _);

        public void Push()
        {
            if (_disposed || !_observer.TryGetTarget(out var target)) return;
            target.OnNext(Lookup(key));
        }

        public void Dispose()
        {
            _disposed = true;
            lock (Live) Live.Remove(this);
        }
    }
}
