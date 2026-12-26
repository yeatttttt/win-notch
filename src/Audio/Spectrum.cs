namespace WinNotch.Audio;

// Cascaded frequency boundaries, five RMS envelopes. One writer on the capture thread.
internal sealed class Spectrum(int rate)
{
    readonly double[] factors = [Gain(rate,160),Gain(rate,500),Gain(rate,1600),Gain(rate,4800)];
    readonly double[] low = new double[4];
    readonly double[] sums = new double[5];
    int count;
    static double Gain(int rate, int hz) => 1 - Math.Exp(-2 * Math.PI * hz / rate);

    internal void Feed(float sample, float[] levels)
    {
        if (!float.IsFinite(sample)) return;
        double previous = 0;
        for (int i = 0; i < low.Length; i++)
        {
            low[i] += factors[i] * (sample - low[i]);
            double band = low[i] - previous;
            sums[i] += band * band;
            previous = low[i];
        }
        sums[4] += (sample-previous)*(sample-previous);
        if (++count < rate/50) return;
        for (int i=0; i<5; i++)
        {
            double rms = Math.Sqrt(sums[i] / count);
            levels[i] = (float)Math.Min(1, Math.Log(1 + rms * (55 + i * 18)) / 3);
            sums[i] = 0;
        }
        count = 0;
    }
}
