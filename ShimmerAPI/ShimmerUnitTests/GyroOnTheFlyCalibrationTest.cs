using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShimmerAPI;
using ShimmerAPI.Utilities;

namespace ShimmerBluetoothTests
{
    /// <summary>
    /// Gyro on-the-fly offset calibration (derived-sensor bit 29), held bit-exact with the Java
    /// driver.
    /// <para>
    /// The reference is <see cref="GyroOnTheFlyVectors"/>: raw gyro and shimmer-host-core's
    /// calibrated gyro, as IEEE-754 bits, from three of its conformance traces (a Shimmer3R and a
    /// Shimmer3 Bluetooth session, and a Shimmer3R SD file). host-core is held to the Java
    /// driver's output to the last bit, so matching it is matching Consensys. The TypeScript web
    /// SDK runs the same cases. Each is long enough for the window to fill and the offset to be
    /// re-estimated many times; the Shimmer3 one starts from a stored offset of zero against a
    /// real offset of hundreds of counts, where the Commons Math correction terms matter most.
    /// </para>
    /// <para>
    /// Before this, the C# estimator was opt-in only, used a fixed 100-sample window, checked one
    /// sample after the window filled, and used a population standard deviation and a plain
    /// mean, so its offsets, and every calibrated gyro value after them, differed from Java's.
    /// </para>
    /// </summary>
    [TestClass]
    public class GyroOnTheFlyCalibrationTest
    {
        private static ulong BitsOf(double v)
        {
            return (ulong)BitConverter.DoubleToInt64Bits(v);
        }

        private static double[,] Diagonal(double[] d)
        {
            return new double[3, 3] { { d[0], 0, 0 }, { 0, d[1], 0 }, { 0, 0, d[2] } };
        }

        private static double[,] Matrix(double[] rowMajor)
        {
            double[,] m = new double[3, 3];
            for (int i = 0; i < 9; i++)
            {
                m[i / 3, i % 3] = rowMajor[i];
            }
            return m;
        }

        private static double[,] Column(double[] v)
        {
            return new double[3, 1] { { v[0] }, { v[1] }, { v[2] } };
        }

        /// <summary>Index of the first sample whose bits differ from host-core's, or -1.</summary>
        private static int FirstMismatch(GyroOnTheFlyVectors.Case c, List<double[]> output)
        {
            for (int i = 0; i < output.Count; i++)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    if (BitsOf(output[i][axis]) != c.ExpectedCalBits[i, axis])
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static double[] RawAt(GyroOnTheFlyVectors.Case c, int i)
        {
            return new double[] { c.Raw[i, 0], c.Raw[i, 1], c.Raw[i, 2] };
        }

        /// <summary>The estimator alone, calibrating each sample as BuildMsg does.</summary>
        private static List<double[]> Replay(GyroOnTheFlyVectors.Case c, bool onTheFly, out int updates)
        {
            double[,] alignment = Matrix(c.Alignment);
            double[,] sensitivity = Diagonal(c.Sensitivity);
            double[,] offset = Column(c.Offset);
            GyroOnTheFlyCalibration otf = new GyroOnTheFlyCalibration();
            otf.SetWindowSize(GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(c.SamplingRate));
            updates = 0;
            List<double[]> output = new List<double[]>();
            for (int i = 0; i < c.Raw.GetLength(0); i++)
            {
                double[] raw = RawAt(c, i);
                double[] cal = UtilCalibration.CalibrateInertialSensorData((double[])raw.Clone(), alignment, sensitivity, offset);
                output.Add(cal);
                if (onTheFly)
                {
                    double[] estimate = otf.Update(cal, raw);
                    if (estimate != null)
                    {
                        offset = Column(estimate);
                        updates++;
                    }
                }
            }
            return output;
        }

        [TestMethod]
        public void BitExactWithHostCore()
        {
            foreach (GyroOnTheFlyVectors.Case c in GyroOnTheFlyVectors.Cases)
            {
                int updates;
                List<double[]> output = Replay(c, true, out updates);
                Assert.AreEqual(-1, FirstMismatch(c, output), c.Name);
                // The cases only test the estimator if it actually fired.
                Assert.IsTrue(updates > 0, c.Name);
            }
        }

        [TestMethod]
        public void WithoutItTheOutputPartsFromHostCoreButNeverInsideTheFirstWindow()
        {
            foreach (GyroOnTheFlyVectors.Case c in GyroOnTheFlyVectors.Cases)
            {
                int updates;
                int mismatch = FirstMismatch(c, Replay(c, false, out updates));
                // No estimate can exist before the window is full; after that, the first still
                // window moves the offset.
                Assert.IsTrue(mismatch >= GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(c.SamplingRate),
                    c.Name + ": first mismatch at " + mismatch);
            }
        }

        [TestMethod]
        public void BitExactThroughBuildMsgWhenDerivedBit29IsSet()
        {
            foreach (GyroOnTheFlyVectors.Case c in GyroOnTheFlyVectors.Cases)
            {
                int hardware = c.Name.StartsWith("shimmer3r")
                    ? (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R
                    : (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3;
                GyroDecoder decoder = new GyroDecoder(hardware, c.SamplingRate);
                decoder.AlignmentMatrixGyro = Matrix(c.Alignment);
                decoder.SensitivityMatrixGyro = Diagonal(c.Sensitivity);
                decoder.OffsetVectorGyro = Column(c.Offset);
                decoder.ApplyDerivedSensors(GyroOnTheFlyCalibration.DERIVED_SENSOR_GYRO_ON_THE_FLY_CAL);
                Assert.IsTrue(decoder.IsGyroOnTheFlyCalEnabled(), c.Name);

                List<double[]> output = new List<double[]>();
                for (int i = 0; i < c.Raw.GetLength(0); i++)
                {
                    output.Add(decoder.Decode(c.Raw[i, 0], c.Raw[i, 1], c.Raw[i, 2]));
                }
                Assert.AreEqual(-1, FirstMismatch(c, output), c.Name);
            }
        }

        [TestMethod]
        public void FirstEstimateComesAsSoonAsTheWindowIsFull()
        {
            GyroOnTheFlyCalibration otf = new GyroOnTheFlyCalibration();
            otf.SetWindowSize(5);
            double[] still = { 0.1, -0.2, 0.3 };
            double[] raw = { 10, 20, 30 };
            for (int i = 0; i < 4; i++)
            {
                Assert.IsNull(otf.Update(still, raw), "sample " + i);
            }
            CollectionAssert.AreEqual(raw, otf.Update(still, raw));
        }

        [TestMethod]
        public void NoEstimateWhenAnyAxisMoves()
        {
            GyroOnTheFlyCalibration otf = new GyroOnTheFlyCalibration();
            otf.SetWindowSize(4);
            double[] raw = { 10, 20, 30 };
            double[] estimate = null;
            for (int i = 0; i < 4; i++)
            {
                // Z alternates by 3 deg/s: a sample standard deviation of 1.73, over the threshold.
                estimate = otf.Update(new double[] { 0, 0, i % 2 == 0 ? 0 : 3 }, raw);
            }
            Assert.IsNull(estimate);
        }

        [TestMethod]
        public void NoWindowNoEstimate()
        {
            GyroOnTheFlyCalibration otf = new GyroOnTheFlyCalibration();
            Assert.IsNull(otf.Update(new double[3], new double[3]));
        }

        [TestMethod]
        public void StandardDeviationIsTheBiasCorrectedSampleOne()
        {
            // Population SD of 1..4 is 1.118; the sample SD Java uses is sqrt(5/3).
            Assert.AreEqual(Math.Sqrt(5.0 / 3.0), GyroOnTheFlyCalibration.StandardDeviation(new double[] { 1, 2, 3, 4 }), 1e-15);
            Assert.AreEqual(0.0, GyroOnTheFlyCalibration.StandardDeviation(new double[] { 42 }));
            Assert.AreEqual(2.5, GyroOnTheFlyCalibration.Mean(new double[] { 1, 2, 3, 4 }));
        }

        [TestMethod]
        public void WindowIsJavaMathRoundOfTheSamplingRate()
        {
            Assert.AreEqual(51, GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(51.2));
            Assert.AreEqual(51, GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(50.5));
            Assert.AreEqual(504, GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(32768.0 / 65));
            Assert.AreEqual(0, GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(0));
            Assert.AreEqual(0, GyroOnTheFlyCalibration.WindowSizeFromSamplingRate(double.NaN));
        }

        [TestMethod]
        public void ShrinkingTheWindowDropsTheOldestSamples()
        {
            GyroOnTheFlyCalibration otf = new GyroOnTheFlyCalibration();
            otf.SetWindowSize(4);
            double[] still = new double[3];
            for (int i = 0; i < 3; i++)
            {
                otf.Update(still, new double[] { i, i, i });
            }
            otf.SetWindowSize(2);
            // Kept: samples 1 and 2. Sample 3 pushes 1 out, leaving 2 and 3, mean 2.5.
            CollectionAssert.AreEqual(new double[] { 2.5, 2.5, 2.5 }, otf.Update(still, new double[] { 3, 3, 3 }));
        }

        [TestMethod]
        public void DerivedBit29TurnsItOnAndOff()
        {
            GyroDecoder decoder = new GyroDecoder((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R, 51.2);
            Assert.IsFalse(decoder.IsGyroOnTheFlyCalEnabled());

            decoder.ApplyDerivedSensors(1L << 29);
            Assert.IsTrue(decoder.IsGyroOnTheFlyCalEnabled());
            Assert.AreEqual(51, decoder.OnTheFlyWindowSize);
            Assert.AreEqual(1L << 29, decoder.GetDerivedSensors());

            // Other derived bits leave it off.
            decoder.ApplyDerivedSensors(~(1L << 29));
            Assert.IsFalse(decoder.IsGyroOnTheFlyCalEnabled());

            // The caller can still turn it on, with Java's window, or with one of its own.
            decoder.SetGyroOnTheFlyCalibration(true);
            Assert.IsTrue(decoder.IsGyroOnTheFlyCalEnabled());
            Assert.AreEqual(51, decoder.OnTheFlyWindowSize);
            decoder.SetGyroOnTheFlyCalibration(true, 100, 1.2);
            Assert.AreEqual(100, decoder.OnTheFlyWindowSize);
        }

        /// <summary>
        /// The Java driver resizes the window whenever the sampling rate changes
        /// (ShimmerDevice.setSamplingRateShimmer, through setSamplingRateAlgorithms), so the
        /// first sample at a new rate already goes into a window of round(new rate).
        /// </summary>
        [TestMethod]
        public void ARateReadFromTheDeviceSizesTheWindow()
        {
            GyroDecoder decoder = new GyroDecoder((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R, 51.2);
            decoder.ApplyDerivedSensors(1L << 29);
            Assert.AreEqual(51, decoder.OnTheFlyWindowSize);

            // As a SAMPLING_RATE_RESPONSE or an inquiry reply sets it: divider 64
            decoder.SetSamplingRateAsRead(512);
            decoder.Decode(0, 0, 0);
            Assert.AreEqual(512, decoder.OnTheFlyWindowSize);
        }

        /// <summary>
        /// StartStreamingandLog sizes nothing itself, unlike StartStreaming, so a rate written after
        /// connecting has to reach the window by the first sample of a log-and-stream start too.
        /// Before, the window stayed at the connect-time rate's size there (51 at 512 Hz).
        /// </summary>
        [TestMethod]
        public void ARateWrittenBeforeStartStreamingandLogSizesTheWindow()
        {
            var device = new GyroLogAndStreamDevice();
            device.ApplyDerivedSensors(1L << 29);
            Assert.AreEqual(51, device.OnTheFlyWindowSize);

            device.WriteSamplingRate(512);
            device.StartStreamingandLog();
            device.Decode(0, 0, 0);
            Assert.AreEqual(512, device.OnTheFlyWindowSize);
        }

        /// <summary>
        /// An application's own choice stands over bit 29, read at every connect: one that turned
        /// the calibration on before connecting keeps it on with a device whose bit is clear, and
        /// one that turned it off keeps it off with a device whose bit is set. Before bit 29 was
        /// read, the application's call was all that decided.
        /// </summary>
        [TestMethod]
        public void AnApplicationsChoiceStandsOverBit29()
        {
            GyroDecoder on = new GyroDecoder((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R, 51.2);
            on.SetGyroOnTheFlyCalibration(true, 100, 1.2);
            on.ApplyDerivedSensors(0);
            Assert.IsTrue(on.IsGyroOnTheFlyCalEnabled(), "Turned on before connecting, then bit 29 clear");
            Assert.AreEqual(100, on.OnTheFlyWindowSize, "The application's window too");

            GyroDecoder off = new GyroDecoder((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R, 51.2);
            off.SetGyroOnTheFlyCalibration(false);
            off.ApplyDerivedSensors(1L << 29);
            Assert.IsFalse(off.IsGyroOnTheFlyCalEnabled(), "Turned off before connecting, then bit 29 set");
        }

        /// <summary>
        /// SetGyroOnTheFlyCalibration resizes the window from the application's thread while the
        /// read thread feeds it samples through BuildMsg. Unguarded, the two threw (collection
        /// modified, index out of range) within milliseconds, which in ReadData means a "Connection
        /// lost" disconnect or a dead read thread.
        /// </summary>
        [TestMethod]
        public void ChangingItWhileStreamingIsSafe()
        {
            GyroDecoder decoder = new GyroDecoder((int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R, 51.2);
            decoder.SetGyroOnTheFlyCalibration(true, 60, 1.2);
            var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            DateTime stop = DateTime.UtcNow.AddSeconds(3);
            int samples = 0;
            int changes = 0;

            var reader = new System.Threading.Thread(() =>
            {
                while (DateTime.UtcNow < stop)
                {
                    try
                    {
                        decoder.Decode(samples & 15, samples & 15, samples & 15);
                        samples++;
                    }
                    catch (Exception e)
                    {
                        failures.Enqueue(e);
                    }
                }
            });
            var app = new System.Threading.Thread(() =>
            {
                while (DateTime.UtcNow < stop)
                {
                    try
                    {
                        decoder.SetGyroOnTheFlyCalibration(true, (changes & 1) == 0 ? 20 : 60, 1.2);
                        changes++;
                    }
                    catch (Exception e)
                    {
                        failures.Enqueue(e);
                    }
                    System.Threading.Thread.Sleep(1);
                }
            });
            reader.Start();
            app.Start();
            reader.Join();
            app.Join();

            Exception first;
            Assert.IsFalse(failures.TryPeek(out first), failures.Count + " exceptions in " + samples + " samples and "
                + changes + " changes, the first: " + first);
            Assert.IsTrue(samples > 1000 && changes > 100, "The two threads overlapped too little to mean anything");
        }

        /// <summary>
        /// A connected ShimmerLogAndStream (Shimmer3R, LogAndStream 1.1.30) streaming only the gyro, at
        /// the constructor's 51.2 Hz, whose packets go straight through BuildMsg.
        /// </summary>
        sealed class GyroLogAndStreamDevice : CrcFirmwareDevice
        {
            public GyroLogAndStreamDevice() : base((int)ShimmerVersion.SHIMMER3R, 1, 1, 30)
            {
                InterpretDataPacketFormat(3, new byte[] { 0x0A, 0x0B, 0x0C });
            }

            public int OnTheFlyWindowSize
            {
                get { return GyroOnTheFlyCal.WindowSize; }
            }

            public void ApplyDerivedSensors(long derivedSensors)
            {
                SetDerivedSensors(derivedSensors);
            }

            public void Decode(int x, int y, int z)
            {
                List<byte> packet = GyroDecoder.Packet(HardwareVersion, x, y, z);
                // LogAndStream's timestamp is three bytes (u24), GyroDecoder's two
                packet.Insert(0, 0);
                BuildMsg(packet);
            }
        }
    }

    /// <summary>
    /// Bit 29 from an SD file's header. It sits in derived byte 3, header byte 217, which the
    /// Java driver and shimmer-host-core read only from LogAndStream v0.7.1 and SDLog v0.13.1 on
    /// (isSupportedEightByteDerivedSensors). Older firmware has no such byte, and the header is
    /// 0xFF wherever nothing is written, so an old file must not turn the calibration on.
    /// </summary>
    [TestClass]
    public class GyroOnTheFlySdHeaderTest
    {
        static readonly int[] LogAndStream_0_6_13 = { ShimmerBluetooth.FW_IDENTIFIER_LOGANDSTREAM, 0, 6, 13 };
        static readonly int[] LogAndStream_0_7_1 = { ShimmerBluetooth.FW_IDENTIFIER_LOGANDSTREAM, 0, 7, 1 };
        static readonly int[] LogAndStream_1_01_003 = { ShimmerBluetooth.FW_IDENTIFIER_LOGANDSTREAM, 1, 1, 3 };
        static readonly int[] SdLog_0_13_0 = { ShimmerBluetooth.FW_IDENTIFIER_SDLOG, 0, 13, 0 };
        static readonly int[] SdLog_0_13_1 = { ShimmerBluetooth.FW_IDENTIFIER_SDLOG, 0, 13, 1 };

        [TestMethod]
        public void AnOldFilesUnwrittenByte217DoesNotTurnItOn()
        {
            Assert.IsFalse(Read(LogAndStream_0_6_13, 0xFF), "LogAndStream v0.6.13");
            Assert.IsFalse(Read(SdLog_0_13_0, 0xFF), "SDLog v0.13.0");
        }

        [TestMethod]
        public void Bit29TurnsItOnFromTheFirstFirmwareWithEightDerivedBytes()
        {
            Assert.IsTrue(Read(LogAndStream_0_7_1, 0x20), "LogAndStream v0.7.1");
            Assert.IsTrue(Read(LogAndStream_1_01_003, 0x20), "LogAndStream v1.01.003");
            Assert.IsTrue(Read(SdLog_0_13_1, 0x20), "SDLog v0.13.1");
            Assert.IsFalse(Read(LogAndStream_1_01_003, 0x00), "bit 29 clear");
        }

        /// <summary>Writes a Shimmer3 file with no channels and reads back whether the calibration is on.</summary>
        static bool Read(int[] firmware, byte derivedByte3)
        {
            byte[] h = new byte[256];
            for (int i = 217; i <= 221; i++)
            {
                h[i] = 0xFF;
            }
            h[0] = 0x80; // 32768 / 128 = 256 Hz
            h[2] = 1;
            h[31] = (byte)ShimmerBluetooth.ShimmerVersion.SHIMMER3;
            h[34] = (byte)(firmware[0] >> 8); h[35] = (byte)firmware[0];
            h[36] = (byte)(firmware[1] >> 8); h[37] = (byte)firmware[1];
            h[38] = (byte)firmware[2];
            h[39] = (byte)firmware[3];
            h[217] = derivedByte3;

            // ShimmerSDLog takes the SD file number from the last three characters of the path
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shimmer_gyro_otf_sd_header_" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, "000");
            System.IO.File.WriteAllBytes(path, h);
            try
            {
                return IsEnabled(path);
            }
            finally
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                try
                {
                    System.IO.Directory.Delete(dir, true);
                }
                catch (System.IO.IOException)
                {
                }
            }
        }

        // In its own method so the ShimmerSDLog, and its open file, are unreachable once it returns
        static bool IsEnabled(string path)
        {
            return new ShimmerSDLog(path).IsGyroOnTheFlyCalEnabled();
        }
    }

    /// <summary>
    /// A ShimmerBluetooth with no connection behind it, streaming only the gyro, so that gyro
    /// packets can be put through BuildMsg directly.
    /// </summary>
    class GyroDecoder : ShimmerBluetooth
    {
        public GyroDecoder(int hardwareVersion, double samplingRate) : base("GyroDecoder")
        {
            HardwareVersion = hardwareVersion;
            SamplingRate = samplingRate;
            InterpretDataPacketFormat(3, new byte[] { 0x0A, 0x0B, 0x0C });
        }

        public int OnTheFlyWindowSize
        {
            get { return GyroOnTheFlyCal.WindowSize; }
        }

        public void ApplyDerivedSensors(long derivedSensors)
        {
            SetDerivedSensors(derivedSensors);
        }

        /// <summary>The sampling rate as a reply from the device sets it, with nothing written.</summary>
        public void SetSamplingRateAsRead(double samplingRate)
        {
            SamplingRate = samplingRate;
        }

        /// <summary>
        /// Decode one packet: a 16-bit timestamp, then gyro X, Y and Z, big-endian on a Shimmer3
        /// and little-endian on a Shimmer3R.
        /// </summary>
        public double[] Decode(int x, int y, int z)
        {
            ObjectCluster ojc = BuildMsg(Packet(HardwareVersion, x, y, z));
            string units = DefaultGyroParams
                ? ShimmerConfiguration.SignalUnits.DegreePerSecond_DefaultCal
                : ShimmerConfiguration.SignalUnits.DegreePerSecond;
            return new double[]
            {
                ojc.GetData(Shimmer3Configuration.SignalNames.GYROSCOPE_X, ShimmerConfiguration.SignalFormats.CAL, units).Data,
                ojc.GetData(Shimmer3Configuration.SignalNames.GYROSCOPE_Y, ShimmerConfiguration.SignalFormats.CAL, units).Data,
                ojc.GetData(Shimmer3Configuration.SignalNames.GYROSCOPE_Z, ShimmerConfiguration.SignalFormats.CAL, units).Data,
            };
        }

        /// <summary>
        /// A gyro-only packet as InterpretDataPacketFormat(3, {0x0A, 0x0B, 0x0C}) lays it out: a
        /// 16-bit timestamp, then X, Y and Z, big-endian on a Shimmer3 and little-endian on a Shimmer3R.
        /// </summary>
        public static List<byte> Packet(int hardwareVersion, int x, int y, int z)
        {
            List<byte> packet = new List<byte> { 0, 0 };
            foreach (int v in new int[] { x, y, z })
            {
                byte lo = (byte)(v & 0xFF);
                byte hi = (byte)((v >> 8) & 0xFF);
                if (hardwareVersion == (int)ShimmerVersion.SHIMMER3)
                {
                    packet.Add(hi);
                    packet.Add(lo);
                }
                else
                {
                    packet.Add(lo);
                    packet.Add(hi);
                }
            }
            return packet;
        }

        public override string GetShimmerAddress()
        {
            return "GyroDecoder";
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
            throw new NotSupportedException();
        }

        protected override void WriteBytes(byte[] b, int index, int length)
        {
        }
    }
}
