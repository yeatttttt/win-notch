namespace WinNotch.Animation;

// Closed form of a critically damped spring, in seconds.
internal sealed class Spring(double initial)
{
    public double Value { get; private set; } = initial;
    public double Target { get; set; } = initial;
    private double velocity;

    public bool Advance(double seconds, double frequency = 26)
    {
        double distance = Value - Target;
        double b = velocity + distance * frequency;
        double decay = Math.Exp(-frequency * seconds);
        Value = Target + (distance + b * seconds) * decay;
        velocity = (velocity - frequency * b * seconds) * decay;
        if (Math.Abs(Value - Target) > 0.001 || Math.Abs(velocity) > 0.01)
            return true;
        Value = Target;
        velocity = 0;
        return false;
    }
}
