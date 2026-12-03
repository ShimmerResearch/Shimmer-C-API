using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShimmerAPI;

namespace ShimmerBluetoothTests
{
    /// <summary>
    /// DEV-1639: a Shimmer3 or Shimmer3R sampling rate becomes the divider the Java driver writes for
    /// it, and <see cref="ShimmerBluetooth.WriteSamplingRate"/> sends that divider and keeps the rate
    /// it gives.
    /// <para>
    /// The Java driver corrects a rate before it writes it (<c>ShimmerDevice.correctSamplingRate</c>:
    /// clamped to 1-2048 Hz, the clock over the next divider up if within 0.05 of exact, else over the
    /// one below, rounded to two decimals) and writes <c>Math.round(32768 / rate)</c>
    /// (<c>convertSamplingRateFreqToBytes</c>). The API sent <c>(int)(32768 / rate)</c>, so 10 Hz
    /// sent 3276 where Java writes 3277, and 4000 Hz sent 8 where Java writes 16.
    /// </para>
    /// <para>
    /// The vectors are shimmer-host-core's: what the Java driver set and wrote for 36 rates
    /// (tests/data/java_config_sampling_rate.txt, from tools/java-reference/ConfigWriteReference.java
    /// at Shimmer-Java-Android-API master 667c93c8), config bytes 0-1 read as the divider. Every
    /// configuration in that file gives the same three columns for a rate, so one copy is here.
    /// </para>
    /// </summary>
    [TestClass]
    public class ShimmerSamplingRateTest
    {
        /// <summary>{asked Hz, the rate the Java driver set, the divider it wrote}</summary>
        static readonly double[][] Java =
        {
            new[] { 1.0, 1.0, 32768 },
            new[] { 1.5, 1.5, 21845 },
            new[] { 3.0, 3.0, 10923 },
            new[] { 7.5, 7.5, 4369 },
            new[] { 10.0, 10.0, 3277 },
            new[] { 12.5, 12.5, 2621 },
            new[] { 13.1072, 13.11, 2499 },
            new[] { 15.0, 15.0, 2185 },
            new[] { 20.0, 20.0, 1638 },
            new[] { 25.0, 25.01, 1310 },
            new[] { 25.6, 25.6, 1280 },
            new[] { 30.0, 30.01, 1092 },
            new[] { 50.0, 50.03, 655 },
            new[] { 51.2, 51.2, 640 },
            new[] { 60.0, 60.01, 546 },
            new[] { 75.0, 75.16, 436 },
            new[] { 100.0, 100.21, 327 },
            new[] { 102.4, 102.4, 320 },
            new[] { 120.0, 120.03, 273 },
            new[] { 128.0, 128.0, 256 },
            new[] { 200.0, 201.03, 163 },
            new[] { 204.8, 204.8, 160 },
            new[] { 240.0, 240.94, 136 },
            new[] { 256.0, 256.0, 128 },
            new[] { 400.0, 404.54, 81 },
            new[] { 480.0, 481.88, 68 },
            new[] { 500.0, 504.12, 65 },
            new[] { 512.0, 512.0, 64 },
            new[] { 800.0, 799.22, 41 },
            new[] { 960.0, 963.76, 34 },
            new[] { 1000.0, 1024.0, 32 },
            new[] { 1024.0, 1024.0, 32 },
            new[] { 1600.0, 1638.4, 20 },
            new[] { 1920.0, 1927.53, 17 },
            new[] { 2048.0, 2048.0, 16 },
            new[] { 4000.0, 2048.0, 16 },
        };

        /// <summary>
        /// 13.1072 Hz is exactly the clock over 2500. The Java driver rounds it to 13.11 Hz and writes
        /// 2499; the API keeps 2500, so a rate read from a device that holds it writes back unchanged.
        /// </summary>
        const double ExactKept = 13.1072;

        static int Expected(double[] v)
        {
            return v[0] == ExactKept ? 2500 : (int)v[2];
        }

        [TestMethod]
        public void TheVectorsAreTheThirtySixRates()
        {
            Assert.AreEqual(36, Java.Length);
        }

        [TestMethod]
        public void CorrectsEveryRateAsTheJavaDriverDoes()
        {
            foreach (double[] v in Java)
            {
                Assert.AreEqual(v[1], ShimmerSamplingRate.Correct(v[0]), 0.0, v[0] + " Hz");
            }
        }

        [TestMethod]
        public void WritesTheDividerTheJavaDriverWritesButKeepsAnExactOne()
        {
            foreach (double[] v in Java)
            {
                Assert.AreEqual(Expected(v), ShimmerSamplingRate.ToDivider(v[0]), v[0] + " Hz");
            }
        }

        [TestMethod]
        public void TruncatingMissedTheJavaDividerForFiveOfThem()
        {
            // What the API sent before DEV-1639, against what it sends now: the rates where the two
            // differ are the defect, so this pins which ones they were.
            double[] differ = Java.Where(v => (int)(32768 / v[0]) != Expected(v)).Select(v => v[0]).ToArray();
            CollectionAssert.AreEqual(new[] { 3.0, 10.0, 15.0, 800.0, 4000.0 }, differ);
        }

        [TestMethod]
        public void KeepsEveryDividerADeviceCanHoldFromItsRate()
        {
            for (int d = 1; d <= ShimmerSamplingRate.MaxDivider; d++)
            {
                double rate = ShimmerSamplingRate.ToRate(d);
                int back = ShimmerSamplingRate.ToDivider(rate);
                if (back != d)
                {
                    Assert.Fail("divider " + d + " (" + rate + " Hz) came back as " + back);
                }
            }
        }

        [TestMethod]
        public void CorrectsARateThatIsNotANumberToZeroAsJavaDoes()
        {
            Assert.AreEqual(0.0, ShimmerSamplingRate.Correct(double.NaN));
        }

        [TestMethod]
        public void RefusesARateThatIsNotAPositiveNumber()
        {
            foreach (double hz in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                try
                {
                    ShimmerSamplingRate.ToDivider(hz);
                    Assert.Fail(hz + " Hz gave a divider");
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }
        }

        /// <summary>
        /// {rate, divider}: rates where truncation, rounding, the exact-divider rule and the clamp
        /// each decide the answer. A write takes about a second here (WriteSamplingRate and the
        /// sensor-rate writes after it wait), so not all 36.
        /// </summary>
        static readonly double[][] Written =
        {
            new[] { 10.0, 3277 },
            new[] { 10.2, 3213 },
            new[] { ExactKept, 2500 },
            new[] { 100.0, 327 },
            new[] { 800.0, 41 },
            new[] { 1000.0, 32 },
            new[] { 4000.0, 16 },
        };

        [TestMethod]
        public void WriteSamplingRateSendsTheJavaDividerAndKeepsTheRateItGives()
        {
            var shimmer3R = new SamplingRateWriteDevice((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R);
            foreach (double[] w in Written)
            {
                Assert.AreEqual((int)w[1], shimmer3R.Write(w[0]), w[0] + " Hz");
                Assert.AreEqual(32768.0 / w[1], shimmer3R.GetSamplingRate(), 0.0, w[0] + " Hz");
            }
            Assert.AreEqual(2048.0, shimmer3R.GetSamplingRate(), 0.0, "4000 Hz runs at 2048 Hz");

            // The Shimmer3 takes the same path
            var shimmer3 = new SamplingRateWriteDevice((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3);
            Assert.AreEqual(3277, shimmer3.Write(10.0));
            Assert.AreEqual(32, shimmer3.Write(1000.0));
            Assert.AreEqual(1024.0, shimmer3.GetSamplingRate(), 0.0, "1000 Hz runs at 1024 Hz");
        }

        [TestMethod]
        public void WriteSamplingRateRefusesARateThatIsNotAPositiveNumberAndSendsNothing()
        {
            var device = new SamplingRateWriteDevice((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R);
            device.Write(51.2);
            foreach (double hz in new[] { 0.0, -1.0, double.NaN })
            {
                int before = device.Written.Count;
                try
                {
                    device.WriteSamplingRate(hz);
                    Assert.Fail(hz + " Hz was written");
                }
                catch (ArgumentOutOfRangeException)
                {
                }
                Assert.AreEqual(before, device.Written.Count, hz + " Hz sent bytes");
                Assert.AreEqual(51.2, device.GetSamplingRate(), 0.0, hz + " Hz changed the rate");
            }
        }
    }

    /// <summary>
    /// A ShimmerBluetooth with no connection behind it that records what it writes, so the
    /// SET_SAMPLING_RATE_COMMAND that <see cref="ShimmerBluetooth.WriteSamplingRate"/> sends can be
    /// read back.
    /// </summary>
    sealed class SamplingRateWriteDevice : ShimmerBluetooth
    {
        public readonly List<byte[]> Written = new List<byte[]>();

        public SamplingRateWriteDevice(int hardwareVersion) : base("SamplingRateWriteDevice")
        {
            HardwareVersion = hardwareVersion;
            // As an inquiry leaves it; WriteSamplingRate's sensor-rate writes read it
            FirmwareVersionFullName = "LogAndStream 1.0.0";
        }

        /// <summary>Writes the rate, and returns the divider the one SET_SAMPLING_RATE_COMMAND sent.</summary>
        public int Write(double rateHz)
        {
            int before = Written.Count;
            WriteSamplingRate(rateHz);
            byte[][] commands = Written.Skip(before)
                .Where(b => b.Length == 3 && b[0] == (byte)PacketTypeShimmer2.SET_SAMPLING_RATE_COMMAND)
                .ToArray();
            Assert.AreEqual(1, commands.Length, rateHz + " Hz: SET_SAMPLING_RATE_COMMAND sent " + commands.Length + " times");
            return commands[0][1] | (commands[0][2] << 8);
        }

        protected override void WriteBytes(byte[] b, int index, int length)
        {
            Written.Add(b.Skip(index).Take(length).ToArray());
        }

        public override string GetShimmerAddress()
        {
            return "SamplingRateWriteDevice";
        }

        public override void SetShimmerAddress(string address)
        {
        }

        protected override void CloseConnection()
        {
        }

        protected override void FlushConnection()
        {
        }

        protected override void FlushInputConnection()
        {
        }

        protected override bool IsConnectionOpen()
        {
            return false;
        }

        protected override void OpenConnection()
        {
        }

        protected override int ReadByte()
        {
            throw new TimeoutException();
        }
    }
}
