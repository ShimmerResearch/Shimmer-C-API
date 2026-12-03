using System;

namespace ShimmerAPI
{
    /// <summary>
    /// A Shimmer3 or Shimmer3R sampling rate and the 16-bit divider the firmware holds for it,
    /// worked out as the Java driver does (DEV-1639).
    /// <para>
    /// The firmware samples at <c>32768 / divider</c> Hz. The divider is InfoMem bytes 0-1 and the
    /// two bytes of SET_SAMPLING_RATE_COMMAND, least significant first. The Java driver corrects a
    /// rate before it writes one (<c>ShimmerDevice.correctSamplingRate</c>): it clamps the rate to
    /// 1-2048 Hz, takes the clock over the next divider up if that is within 0.05 of exact, else
    /// over the one below, and rounds that to two decimals. It then writes
    /// <c>Math.round(32768 / rate)</c> (<c>convertSamplingRateFreqToBytes</c>). So 100 Hz is set as
    /// 100.21 Hz and written as 327, 10 Hz as 3277, 10.2 Hz as 3213, 1000 Hz as 32 (1024 Hz) and
    /// anything above 2048 Hz as 16. shimmer-host-core does the same, and both are tested against
    /// the 36 rates the Java driver wrote (here in the unit tests' <c>ShimmerSamplingRateTest</c>).
    /// </para>
    /// <para>
    /// Until DEV-1639 <see cref="ShimmerBluetooth.WriteSamplingRate"/> sent
    /// <c>(int)(32768 / rate)</c>, which truncates: 10 Hz sent 3276 and 4000 Hz sent 8.
    /// </para>
    /// <para>
    /// One deliberate difference: a rate that is already the clock over a whole divider keeps
    /// that divider. That is what a rate read from a device always is, so writing it back never
    /// moves it. The Java driver's two-decimal rounding moves some of those below about 18 Hz
    /// (13.1072 Hz, divider 2500, becomes 13.11 Hz and is written as 2499), and it clamps a
    /// divider below 16 (above 2048 Hz).
    /// </para>
    /// </summary>
    public static class ShimmerSamplingRate
    {
        /// <summary>The clock the divider counts: 32768 Hz.</summary>
        public const double ClockHz = 32768.0;

        /// <summary>The fastest rate the Java driver sets on a Shimmer3 or Shimmer3R
        /// (<c>calcMaxSamplingRate</c>).</summary>
        public const double MaxRateHz = 2048.0;

        /// <summary>The largest divider the 16-bit field holds.</summary>
        public const int MaxDivider = 0xFFFF;

        /// <summary>
        /// Java's <c>Math.round</c>: halves round up, and a value that is not a number rounds to 0.
        /// C#'s <see cref="Math.Round(double)"/> rounds halves to even, so it would not match.
        /// </summary>
        private static double JavaRound(double x)
        {
            return double.IsNaN(x) ? 0.0 : Math.Floor(x + 0.5);
        }

        /// <summary>
        /// The rate the Java driver sets when asked for <paramref name="rateHz"/>
        /// (<c>ShimmerDevice.correctSamplingRate</c>): clamped to 1-2048 Hz, the clock over the next
        /// divider up if that is within 0.05 of exact, else over the one below, rounded to two
        /// decimals. 100 Hz gives 100.21 Hz. A rate that is not a number passes both clamps and
        /// rounds to 0, as in Java.
        /// </summary>
        public static double Correct(double rateHz)
        {
            double rate = rateHz;
            if (rate < 1)
            {
                rate = 1;
            }
            else if (rate > MaxRateHz)
            {
                rate = MaxRateHz;
            }
            double ticks = ClockHz / rate;
            double divider = Math.Ceiling(ticks) - ticks < 0.05 ? Math.Ceiling(ticks) : Math.Floor(ticks);
            return JavaRound(ClockHz / divider * 100) / 100;
        }

        /// <summary>
        /// The 16-bit divider written for a sampling rate: the rate's own divider if it is already
        /// the clock over a whole one, else what the Java driver writes for it,
        /// <c>Math.round(32768 / Correct(rateHz))</c>. 100 Hz gives 327, 10 Hz 3277, 1000 Hz 32
        /// (1024 Hz), and anything above 2048 Hz 16. <see cref="ToRate"/> gives the rate the device
        /// will actually sample at.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The rate is not a positive number of Hz.</exception>
        public static int ToDivider(double rateHz)
        {
            if (double.IsNaN(rateHz) || double.IsInfinity(rateHz) || rateHz <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rateHz), rateHz,
                    "A sampling rate must be a positive number of Hz");
            }
            int exact = ExactDivider(rateHz);
            if (exact != 0)
            {
                return exact;
            }
            double divider = JavaRound(ClockHz / Correct(rateHz));
            return (int)Math.Max(1, Math.Min(MaxDivider, divider));
        }

        /// <summary>The rate a divider produces: <c>32768 / divider</c>.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The divider is not positive.</exception>
        public static double ToRate(int divider)
        {
            if (divider <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(divider), divider,
                    "A sampling-rate divider must be positive");
            }
            return ClockHz / divider;
        }

        /// <summary>
        /// The divider a rate is the clock over exactly, or 0: what a rate read from a device
        /// always is. The tolerance covers the rounding in <c>32768 / divider</c> and back.
        /// </summary>
        private static int ExactDivider(double rateHz)
        {
            double ticks = ClockHz / rateHz;
            double whole = Math.Round(ticks);
            if (whole >= 1 && whole <= MaxDivider && Math.Abs(ticks - whole) <= 1e-9 * whole)
            {
                return (int)whole;
            }
            return 0;
        }
    }
}
