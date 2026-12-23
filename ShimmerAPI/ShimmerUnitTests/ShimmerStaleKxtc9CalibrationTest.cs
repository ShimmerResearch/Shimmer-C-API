using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShimmerAPI;
using ShimmerAPI.Simulators;
using ShimmerAPI.Utilities;

namespace ShimmerBluetoothTests
{
    /// <summary>
    /// DEV-1526 (the rule was agreed on DEV-1521; the web SDK's side is DEV-1528). LogAndStream before DEV-4
    /// (Feb 2025) wrote offset 2253 and sensitivity 92, the KXTC9-2050's 3.3 V figures, into a new-IMU
    /// Shimmer3's own low-noise accel calibration record. Every Shimmer3 runs the part at 3.0 V, so that
    /// record reads about 17 % high. The API keeps using it, unchanged, and says so once per connection or
    /// SD file.
    /// </summary>
    [TestClass]
    public class ShimmerStaleKxtc9CalibrationTest
    {
        const int Shimmer3 = (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3;
        const int Shimmer3R = (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R;

        static readonly double[,] KionixAlignment = { { 0, -1, 0 }, { -1, 0, 0 }, { 0, 0, -1 } };
        static readonly double[,] StaleSensitivity = { { 92, 0, 0 }, { 0, 92, 0 }, { 0, 0, 92 } };
        static readonly double[,] StaleOffset = { { 2253 }, { 2253 }, { 2253 } };

        /// <summary>Big-endian int16 offsets and sensitivities, then the alignment as int8 x100.</summary>
        const string StaleLnBlock = "08CD08CD08CD" + "005C005C005C" + "009C009C00000000" + "9C";
        const string Today2047LnBlock = "07FF07FF07FF" + "005300530053" + "009C009C00000000" + "9C";
        /// <summary>A real unit's LN accel calibration (the one ShimmerAllCalibrationTest uses).</summary>
        const string RealLnBlock = "083C081F0825005300530054019C009C0100FEFF9C";
        const string BlankLnBlock = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF";
        /// <summary>Gyro, mag and WR accel, as a Shimmer3 sends them after the LN accel block.</summary>
        const string OtherShimmer3Blocks =
            "0000000000000CD00CD00CD0009C009C000000009C" +
            "002AFBEDFC21010700E500FD009C0064000000009C" +
            "00000000000001A201A201A2009C0064000000009C";

        // ------------------------------------------------------------------ the rule

        [TestMethod]
        public void TestTheStaleRecordMatches()
        {
            Assert.AreEqual(2253, ShimmerBluetooth.STALE_KXTC9_DEFAULT_OFFSET);
            Assert.AreEqual(92, ShimmerBluetooth.STALE_KXTC9_DEFAULT_SENSITIVITY);
            Assert.IsTrue(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(KionixAlignment, StaleSensitivity, StaleOffset));
        }

        [TestMethod]
        public void TestTodaysDefaultAndRealCalibrationsDoNotMatch()
        {
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(
                ShimmerBluetooth.ALIGNMENT_MATRIX_LOW_NOISE_ACCEL_SHIMMER3_KCRB5_2042,
                ShimmerBluetooth.SENSITIVITY_MATRIX_LOW_NOISE_ACCEL_SHIMMER3_KCRB5_2042,
                ShimmerBluetooth.OFFSET_VECTOR_ACCEL_LOW_NOISE_SHIMMER3_KCRB5_2042), "2047/83");
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(
                KionixAlignment, new double[,] { { 92, 0, 0 }, { 0, 91.5, 0 }, { 0, 0, 93 } }, new double[,] { { 2251 }, { 2260 }, { 2249 } }), "a real calibration");
            // One axis off is enough
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(KionixAlignment, StaleSensitivity, new double[,] { { 2253 }, { 2253 }, { 2254 } }));
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(KionixAlignment, new double[,] { { 92, 0, 0 }, { 0, 92, 0 }, { 0, 0, 91 } }, StaleOffset));
        }

        [TestMethod]
        public void TestTheDefaultAlignmentIsNeededToo()
        {
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(
                new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }, StaleSensitivity, StaleOffset));
        }

        [TestMethod]
        public void TestNothingAtAllDoesNotMatch()
        {
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(null, StaleSensitivity, StaleOffset));
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(KionixAlignment, null, StaleOffset));
            Assert.IsFalse(ShimmerBluetooth.IsStaleKxtc9DefaultCalibration(KionixAlignment, StaleSensitivity, null));
        }

        [TestMethod]
        public void TestTheWarningIsInTheAgreedWords()
        {
            Assert.AreEqual(
                "This sensor's low-noise accelerometer still has the pre-2025 default calibration " +
                "(offset 2253, sensitivity 92), which reads about 17 % high on a Shimmer3. Raw data " +
                "is unaffected. Recalibrate the low-noise accelerometer in Consensys to correct it.",
                ShimmerBluetooth.STALE_LN_ACCEL_DEFAULT_WARNING);
        }

        // ---------------------------------------------------------- over Bluetooth

        [TestMethod]
        public void TestAStaleRecordWarnsOnceAndStaysInForce()
        {
            var device = new CrcLinkDevice(Shimmer3, 1, 1, 7, ShimmerBluetooth.BTCRCMode.OFF);
            var warnings = CollectStaleWarnings(device);
            device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(StaleLnBlock + OtherShimmer3Blocks);
            device.StartReading();
            try
            {
                device.ReadCalibrationParameters("All");
                ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, "after the calibration reply");
                Assert.AreEqual(1, warnings.Count, "one warning");
                Assert.IsTrue(device.IsLnAccelCalibrationStaleDefault, "flagged");
                Assert.IsFalse(device.DefaultAccelParams, "the device's record is in use");
                AssertMatrix(StaleSensitivity, device.SensitivityMatrixAccel, "LN accel sensitivity unchanged");
                AssertMatrix(StaleOffset, device.OffsetVectorAccel, "LN accel offset unchanged");
                AssertMatrix(KionixAlignment, device.AlignmentMatrixAccel, "LN accel alignment unchanged");

                // Reading the calibration again on the same link does not warn a second time
                device.ReadCalibrationParameters("All");
                ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 640, "after the second calibration reply");
                Assert.AreEqual(1, warnings.Count, "still one warning on this link");
                Assert.IsTrue(device.IsLnAccelCalibrationStaleDefault);
            }
            finally
            {
                device.StopReadingAndWait();
            }
        }

        [TestMethod]
        public void TestNoWarningForTodaysDefaultARealCalibrationOrABlankRecord()
        {
            foreach (var block in new[] { Today2047LnBlock, RealLnBlock, BlankLnBlock })
            {
                var device = new CrcLinkDevice(Shimmer3, 1, 1, 7, ShimmerBluetooth.BTCRCMode.OFF);
                var warnings = CollectStaleWarnings(device);
                device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(block + OtherShimmer3Blocks);
                device.StartReading();
                try
                {
                    device.ReadCalibrationParameters("All");
                    ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, "after the calibration reply");
                    Assert.AreEqual(0, warnings.Count, "no warning for " + block);
                    Assert.IsFalse(device.IsLnAccelCalibrationStaleDefault, "not flagged for " + block);
                }
                finally
                {
                    device.StopReadingAndWait();
                }
            }
        }

        [TestMethod]
        public void TestARecordThatIsNoLongerStaleClearsTheFlag()
        {
            var device = new CrcLinkDevice(Shimmer3, 1, 1, 7, ShimmerBluetooth.BTCRCMode.OFF);
            device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(StaleLnBlock + OtherShimmer3Blocks);
            device.StartReading();
            try
            {
                device.ReadCalibrationParameters("All");
                ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, "after the stale reply");
                Assert.IsTrue(device.IsLnAccelCalibrationStaleDefault);

                // The unit was recalibrated
                device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(RealLnBlock + OtherShimmer3Blocks);
                device.ReadCalibrationParameters("All");
                ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 640, "after the recalibrated reply");
                Assert.IsFalse(device.IsLnAccelCalibrationStaleDefault);
            }
            finally
            {
                device.StopReadingAndWait();
            }
        }

        /// <summary>The rule is a Shimmer3's: a Shimmer3R's LSM6DSV record is never flagged, whatever it holds.</summary>
        [TestMethod]
        public void TestAShimmer3RIsNeverFlagged()
        {
            var device = new CrcLinkDevice(Shimmer3R, 1, 1, 22, ShimmerBluetooth.BTCRCMode.OFF);
            var warnings = CollectStaleWarnings(device);
            string blocks = StaleLnBlock + OtherShimmer3Blocks;
            // A Shimmer3R sends alt accel and alt mag too
            device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(blocks + OtherShimmer3Blocks.Substring(0, 84));
            device.StartReading();
            try
            {
                device.ReadCalibrationParameters("All");
                ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, "after a Shimmer3R's calibration reply");
                Assert.AreEqual(0, warnings.Count);
                Assert.IsFalse(device.IsLnAccelCalibrationStaleDefault);
            }
            finally
            {
                device.StopReadingAndWait();
            }
        }

        /// <summary>Through the whole connect sequence, which reads the calibration itself.</summary>
        [TestMethod]
        public void TestConnectingToAUnitWithTheStaleRecordWarnsOnce()
        {
            var device = new ShimmerLogAndStreamS3Simulator("", "COM99");
            var warnings = CollectStaleWarnings(device);
            device.AllCalibrationBlocks = UtilShimmer.HexStringToByteArray(StaleLnBlock + OtherShimmer3Blocks);
            device.StartConnectThread();
            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
            while (!device.IsConnected() && DateTime.UtcNow < deadline)
            {
                System.Threading.Thread.Sleep(100);
            }
            Assert.IsTrue(device.IsConnected(), "The simulator did not connect");
            Assert.AreEqual(1, warnings.Count, "one warning for the connection");
            Assert.IsTrue(device.IsLnAccelCalibrationStaleDefault, "flagged");
            AssertMatrix(StaleSensitivity, device.SensitivityMatrixAccel, "LN accel sensitivity unchanged");
            AssertMatrix(StaleOffset, device.OffsetVectorAccel, "LN accel offset unchanged");
        }

        // ---------------------------------------------------------------- SD headers

        [TestMethod]
        public void TestAnSdHeaderWithTheStaleRecordWarnsAndKeepsIt()
        {
            string path = BuildShimmer3SdFile(UtilShimmer.HexStringToByteArray(StaleLnBlock));
            try
            {
                var sdLog = new ShimmerSDLog(path);
                Assert.IsTrue(sdLog.IsLnAccelCalibrationStaleDefault, "flagged");
                CollectionAssert.AreEqual(new[] { ShimmerBluetooth.STALE_LN_ACCEL_DEFAULT_WARNING }, sdLog.CalibrationWarnings.ToArray(), "one warning");
                AssertMatrix(StaleSensitivity, sdLog.SensitivityMatrixAccel, "LN accel sensitivity unchanged");
                AssertMatrix(StaleOffset, sdLog.OffsetVectorAccel, "LN accel offset unchanged");
            }
            finally
            {
                DeleteFile(path);
            }
        }

        [TestMethod]
        public void TestAnSdHeaderWithoutItSaysNothing()
        {
            foreach (var block in new[] { Today2047LnBlock, RealLnBlock, BlankLnBlock })
            {
                string path = BuildShimmer3SdFile(UtilShimmer.HexStringToByteArray(block));
                try
                {
                    var sdLog = new ShimmerSDLog(path);
                    Assert.IsFalse(sdLog.IsLnAccelCalibrationStaleDefault, "not flagged for " + block);
                    Assert.AreEqual(0, sdLog.CalibrationWarnings.Count, "no warning for " + block);
                }
                finally
                {
                    DeleteFile(path);
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static List<string> CollectStaleWarnings(ShimmerBluetooth device)
        {
            var warnings = new List<string>();
            device.UICallback += (sender, args) =>
            {
                var e = (CustomEventArgs)args;
                if (e.getIndicator() == (int)ShimmerBluetooth.ShimmerIdentifier.MSG_IDENTIFIER_NOTIFICATION_MESSAGE
                    && ShimmerBluetooth.STALE_LN_ACCEL_DEFAULT_WARNING.Equals(e.getObject()))
                {
                    lock (warnings)
                    {
                        warnings.Add((string)e.getObject());
                    }
                }
            };
            return warnings;
        }

        /// <summary>
        /// A Shimmer3 SD file with only the LN accel enabled, the given LN accel calibration block in the header
        /// at 139, and a few rows. ShimmerSDLog takes the file number from the path's last three characters.
        /// </summary>
        static string BuildShimmer3SdFile(byte[] lnAccelCalib)
        {
            byte[] h = new byte[256];
            const int divider = 640; // 51.2 Hz
            h[0] = (byte)(divider & 0xFF);
            h[1] = (byte)((divider >> 8) & 0xFF);
            h[2] = 1; // buffer size
            h[3] = (byte)ShimmerSDLog.SDLogHeader.ACCEL_LN;
            h[30] = 0x00; h[31] = 0x03; // Shimmer3
            h[32] = 1; h[33] = 1;
            // LogAndStream v1.01.003
            h[34] = 0x00; h[35] = (byte)ShimmerBluetooth.FW_IDENTIFIER_LOGANDSTREAM;
            h[36] = 0x00; h[37] = 1;
            h[38] = 1;
            h[39] = 3;
            Array.Copy(lnAccelCalib, 0, h, 139, lnAccelCalib.Length);
            // 214-216: expansion board, SR31-6-0
            h[214] = 31; h[215] = 6; h[216] = 0;

            string dir = Path.Combine(Path.GetTempPath(), "shimmer_sdlog_stale_kxtc9_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "000");
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                fs.Write(h, 0, h.Length);
                for (int i = 0; i < 5; i++)
                {
                    int ticks = 0x1000 + (i * divider);
                    byte[] row = { (byte)ticks, (byte)(ticks >> 8), (byte)(ticks >> 16), 0xFF, 0x07, 0xFF, 0x07, 0xFF, 0x07 };
                    fs.Write(row, 0, row.Length);
                }
            }
            return path;
        }

        static void DeleteFile(string path)
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(path), true);
            }
            catch (IOException)
            {
                // A temp file left behind must not fail a test.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        static void AssertMatrix(double[,] expected, double[,] actual, string what)
        {
            Assert.AreEqual(expected.GetLength(0), actual.GetLength(0), what);
            Assert.AreEqual(expected.GetLength(1), actual.GetLength(1), what);
            for (int i = 0; i < expected.GetLength(0); i++)
            {
                for (int j = 0; j < expected.GetLength(1); j++)
                {
                    Assert.AreEqual(expected[i, j], actual[i, j], what + " [" + i + "," + j + "]");
                }
            }
        }
    }
}
