namespace WinNotch.Animation;

// Recent pointer samples in physical pixels. WPF timestamps are milliseconds.
internal sealed class ThrowVelocity
{
    readonly (Point Point, int Time)[] samples = new (Point, int)[64];
    int next, count;

    internal void Start(Point position, int time)
    {
        count = next = 0;
        Add(position, time);
    }

    internal void Add(Point position, int time)
    {
        samples[next] = (position, time);
        next = (next + 1) % samples.Length;
        count = Math.Min(samples.Length, count + 1);
    }

    internal Vector Release(Point position, int time)
    {
        Vector velocity = default;
        for (int i = 1; i <= count; i++)
        {
            var sample = samples[(next - i + samples.Length) % samples.Length];
            int age = unchecked(time - sample.Time);
            if (age > 96) break;
            if (age >= 12) velocity = (position - sample.Point) * (1000.0 / age);
            if (age >= 68) break;
        }
        return velocity;
    }
}
