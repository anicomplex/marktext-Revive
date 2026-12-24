using System.Diagnostics;
using System.Windows.Threading;

namespace MarkText.Revive.Benchmarks;

/// <summary>
/// Asks the UI thread for an answer again and again, from outside. The longest wait is the time for which the window
/// would not have reacted to a key.
/// </summary>
internal sealed class Meter : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Thread _thread;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly TimeSpan _cpu = Process.GetCurrentProcess().TotalProcessorTime;
    private volatile bool _stops;
    private double _longest;

    public Meter()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _thread = new Thread(Ask) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public double Elapsed => Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
    public double Longest => Volatile.Read(ref _longest);
    public double Cpu => (Process.GetCurrentProcess().TotalProcessorTime - _cpu).TotalMilliseconds;

    private void Ask()
    {
        while (!_stops)
        {
            long start = Stopwatch.GetTimestamp();
            var asked = _dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Input);
            while (!asked.Task.Wait(200) && !_stops) Interlocked.Exchange(ref _longest, Math.Max(_longest, Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            double waited = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (asked.Task.IsCompleted) Interlocked.Exchange(ref _longest, Math.Max(_longest, waited));
            Thread.Sleep(1);
        }
    }

    public void Dispose()
    {
        _stops = true;
        // The thread may be waiting for this one.
        while (_thread.IsAlive) _dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
    }
}

internal sealed record Samples(double Median, double P95, double Longest)
{
    public static Samples Of(List<double> values)
    {
        var sorted = values.Order().ToList();
        return new Samples(sorted[sorted.Count / 2], sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.95))], sorted[^1]);
    }

    public override string ToString() => FormattableString.Invariant($"{Median:0.0} / {P95:0.0} / {Longest:0.0}");
}
