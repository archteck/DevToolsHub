using System.Collections.Concurrent;

namespace DevToolsHub.Tests;

/// <summary>
/// Runs a test the way the app runs a view model: what follows an await comes back to one thread, one piece at a time.
/// Without it two answers of git can fill the same list at the same moment, which the window never does.
/// </summary>
internal static class SingleThread
{
    public static async Task RunAsync(Func<Task> test) => await Task.Run(() => Run(test));

    private static void Run(Func<Task> test)
    {
        using var context = new Context();
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var running = test();
            running.ContinueWith(_ => context.Finish(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            context.Pump();
            running.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private sealed class Context : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _work = [];
        private readonly Lock _lock = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_lock)
            {
                // What the test didn't wait for has nowhere to go once it is over.
                if (!_work.IsAddingCompleted)
                {
                    _work.Add((d, state));
                }
            }
        }

        public void Pump()
        {
            foreach (var (callback, state) in _work.GetConsumingEnumerable())
            {
                callback(state);
            }
        }

        public void Finish()
        {
            lock (_lock)
            {
                _work.CompleteAdding();
            }
        }

        // Not the collection itself: a late Post may still look at it.
        public void Dispose() => Finish();
    }
}
