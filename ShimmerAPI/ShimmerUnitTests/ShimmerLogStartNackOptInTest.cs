using System;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShimmerAPI;

namespace ShimmerBluetoothTests
{
    /// <summary>
    /// DEV-1701: LogAndStream NACKs a START_SDBT_COMMAND that cannot start a log only for a host that
    /// opts in, with SET_FEATURE [0xB7][FEATURE_LOG_START_NACK = 4][1], once per connection
    /// (log-and-stream-common#304). This API handles that NACK (DEV-1431, ShimmerLogStartRefusedTest), so
    /// it opts in while connecting, after the CRC mode is set.
    /// <para>
    /// SET_FEATURE came with Shimmer3R LogAndStream 1.0.52 and Shimmer3 LogAndStream 1.0.17. Earlier
    /// firmware does not NACK it but runs each byte after the 0xB7 as a command, so it is not sent there.
    /// Firmware that has SET_FEATURE but not feature 4 NACKs it: the opt-in is then not in force,
    /// nothing is reported as refused, and the next reply is read as usual.
    /// </para>
    /// </summary>
    [TestClass]
    public class ShimmerLogStartNackOptInTest
    {
        const int Shimmer3 = (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3;
        const int Shimmer3R = (int)ShimmerBluetooth.ShimmerVersion.SHIMMER3R;
        const byte SetFeatureCommand = 0xB7;
        const byte SetCrcCommand = 0x8B;
        const byte SetGsrRangeCommand = (byte)ShimmerBluetooth.PacketTypeShimmer2.SET_GSR_RANGE_COMMAND;
        static readonly byte[] OptIn = { 0xB7, 0x04, 0x01 };
        static readonly ShimmerBluetooth.BTCRCMode[] Modes =
            { ShimmerBluetooth.BTCRCMode.OFF, ShimmerBluetooth.BTCRCMode.ONE_BYTE, ShimmerBluetooth.BTCRCMode.TWO_BYTE };

        [TestMethod]
        public void TestTheOptInIsSetFeature4With1()
        {
            Assert.AreEqual(SetFeatureCommand, ShimmerBluetooth.SET_FEATURE_COMMAND);
            Assert.AreEqual(4, ShimmerBluetooth.FEATURE_LOG_START_NACK);
        }

        /// <summary>SET_FEATURE goes only to LogAndStream that has it, on each hardware's own version line.</summary>
        [TestMethod]
        public void TestSetFeatureIsGatedOnTheFirmwareVersion()
        {
            AssertGate(Shimmer3R, 1, 0, 51, false);
            AssertGate(Shimmer3R, 1, 0, 52, true);
            AssertGate(Shimmer3R, 1, 1, 30, true);
            AssertGate(Shimmer3, 1, 0, 16, false);
            AssertGate(Shimmer3, 1, 0, 17, true);
            AssertGate(Shimmer3, 1, 1, 14, true);
            // Shimmer3 LogAndStream 1.0.17 to 1.0.51 is not a Shimmer3R that has it
            AssertGate(Shimmer3R, 1, 0, 17, false);
        }

        [TestMethod]
        public void TestNothingIsSentToFirmwareWithoutSetFeature()
        {
            foreach (var version in new[] { new[] { Shimmer3R, 1, 0, 51 }, new[] { Shimmer3, 1, 0, 16 } })
            {
                var device = new OptInLinkDevice(version[0], version[1], version[2], version[3], ShimmerBluetooth.BTCRCMode.OFF);
                device.OptInToLogStartNack();
                Assert.AreEqual(0, device.Written.Count, "Nothing may be sent to " + device.GetFirmwareVersionFullName());
                Assert.IsFalse(device.IsLogStartNackEnabled());
            }
        }

        [TestMethod]
        public void TestNothingIsSentToFirmwareOtherThanLogAndStream()
        {
            var device = new OptInLinkDevice(Shimmer3, 1, 1, 14, ShimmerBluetooth.BTCRCMode.OFF);
            device.SetFirmwareIdentifier(ShimmerBluetooth.FW_IDENTIFIER_BTSTREAM);
            Assert.IsFalse(device.IsSetFeatureSupported());
            device.OptInToLogStartNack();
            Assert.AreEqual(0, device.Written.Count);
            Assert.IsFalse(device.IsLogStartNackEnabled());
        }

        /// <summary>
        /// ACKed with each link CRC: the opt-in is in force, nothing is reported, and the reply after it
        /// is read past the ACK's CRC.
        /// </summary>
        [TestMethod]
        public void TestAnAcknowledgedOptInIsInForce()
        {
            foreach (var mode in Modes)
            {
                var device = new OptInLinkDevice(Shimmer3R, 1, 1, 30, mode);
                var refusals = CountRefusals(device);
                device.StartReading();
                try
                {
                    device.OptInToLogStartNack();
                    CollectionAssert.AreEqual(OptIn, device.Written.Last(), mode.ToString());
                    Assert.IsTrue(device.IsLogStartNackEnabled(), "Not in force, " + mode);
                    ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, mode + " after an ACKed SET_FEATURE");
                    Assert.AreEqual(0, Volatile.Read(ref refusals[0]), "Nothing was refused, " + mode);
                    Assert.AreEqual("Connected", device.GetStateString(), mode.ToString());
                }
                finally
                {
                    device.StopReadingAndWait();
                }
            }
        }

        /// <summary>
        /// NACKed, as firmware with SET_FEATURE but not feature 4 does: not in force, not reported as a
        /// refusal, the connection carries on, and a later refusal is still reported once.
        /// </summary>
        [TestMethod]
        public void TestARefusedOptInIsNotSupportedAndTheConnectionCarriesOn()
        {
            foreach (var mode in Modes)
            {
                var device = new OptInLinkDevice(Shimmer3, 1, 0, 17, mode);
                device.Refuse.Add(SetFeatureCommand);
                var refusals = CountRefusals(device);
                device.StartReading();
                try
                {
                    device.OptInToLogStartNack();
                    CollectionAssert.AreEqual(OptIn, device.Written.Last(), mode.ToString());
                    Assert.IsFalse(device.IsLogStartNackEnabled(), "Taken to be in force, " + mode);
                    ShimmerCrcSwitchTest.AssertReadsSamplingRate(device, 320, mode + " after a NACKed SET_FEATURE");
                    Assert.AreEqual(0, Volatile.Read(ref refusals[0]), "A NACKed SET_FEATURE was reported as a refusal, " + mode);
                    Assert.AreEqual("Connected", device.GetStateString(), mode.ToString());

                    device.Refuse.Add(SetGsrRangeCommand);
                    device.WriteGSRRange(1);
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(device.ReadTimeout);
                    while (Volatile.Read(ref refusals[0]) == 0 && DateTime.UtcNow < deadline)
                    {
                        Thread.Sleep(10);
                    }
                    Assert.AreEqual(1, Volatile.Read(ref refusals[0]), "A later refusal was not reported, " + mode);
                }
                finally
                {
                    device.StopReadingAndWait();
                }
            }
        }

        /// <summary>No reply at all is not taken as an ACK.</summary>
        [TestMethod]
        public void TestNoReplyIsNotTakenForAnAck()
        {
            var device = new OptInLinkDevice(Shimmer3R, 1, 1, 30, ShimmerBluetooth.BTCRCMode.OFF);
            device.HoldReplies = true;
            device.StartReading();
            try
            {
                device.OptInToLogStartNack();
                Assert.IsFalse(device.IsLogStartNackEnabled());
            }
            finally
            {
                device.StopReadingAndWait();
            }
        }

        /// <summary>
        /// While connecting, the opt-in follows the CRC switch, so its ACK is read in the new mode, and
        /// it is sent whether or not the API sets the device up.
        /// </summary>
        [TestMethod]
        public void TestConnectingOptsInAfterTheCrcSwitch()
        {
            AssertConnectingOptsIn(true);
        }

        [TestMethod]
        public void TestConnectingOptsInWithoutSettingTheDeviceUp()
        {
            AssertConnectingOptsIn(false);
        }

        static void AssertConnectingOptsIn(bool setupDevice)
        {
            {
                var device = new OptInLinkDevice(Shimmer3R, 1, 1, 30, ShimmerBluetooth.BTCRCMode.OFF);
                device.SetUp(setupDevice, ShimmerBluetooth.BTCRCMode.ONE_BYTE);
                device.StartReading();
                try
                {
                    device.Initialize();
                    int optIn = device.Written.FindIndex(w => w.SequenceEqual(OptIn));
                    Assert.IsTrue(optIn >= 0, "Not opted in, setupDevice " + setupDevice);
                    Assert.IsTrue(device.IsLogStartNackEnabled(), "Not in force, setupDevice " + setupDevice);
                    int crc = device.Written.FindIndex(w => w[0] == SetCrcCommand);
                    if (setupDevice)
                    {
                        Assert.IsTrue(crc >= 0 && crc < optIn, "The opt-in went before the CRC switch");
                        Assert.AreEqual(ShimmerBluetooth.BTCRCMode.ONE_BYTE, device.GetCRCMode());
                    }
                    else
                    {
                        Assert.AreEqual(-1, crc, "No CRC switch without setting the device up");
                    }
                }
                finally
                {
                    device.StopReadingAndWait();
                }
            }
        }

        /// <summary>The firmware drops the opt-in at a disconnect, and so does the API.</summary>
        [TestMethod]
        public void TestADisconnectClearsTheOptIn()
        {
            var device = new OptInLinkDevice(Shimmer3R, 1, 1, 30, ShimmerBluetooth.BTCRCMode.OFF);
            device.StartReading();
            try
            {
                device.OptInToLogStartNack();
                Assert.IsTrue(device.IsLogStartNackEnabled());
            }
            finally
            {
                device.StopReadingAndWait();
            }
            device.Disconnect();
            Assert.IsFalse(device.IsLogStartNackEnabled());
        }

        static void AssertGate(int hardwareVersion, int major, int minor, int fwInternal, bool expected)
        {
            var device = new CrcFirmwareDevice(hardwareVersion, major, minor, fwInternal);
            Assert.AreEqual(expected, device.IsSetFeatureSupported(),
                (hardwareVersion == Shimmer3R ? "Shimmer3R " : "Shimmer3 ") + device.GetFirmwareVersionFullName());
        }

        /// <summary>Counts every refusal the API reports through its callback, in element 0.</summary>
        static int[] CountRefusals(CrcLinkDevice device)
        {
            var count = new int[1];
            device.UICallback += (sender, args) =>
            {
                CustomEventArgs e = (CustomEventArgs)args;
                if (e.getIndicator() == (int)ShimmerBluetooth.ShimmerIdentifier.MSG_IDENTIFIER_NOTIFICATION_MESSAGE)
                {
                    string message = e.getObject() as string;
                    if (message != null && message.Contains("refused"))
                    {
                        Interlocked.Increment(ref count[0]);
                    }
                }
            };
            return count;
        }

        /// <summary>A CrcLinkDevice that lets the tests run the opt-in, and the connect step that sends it.</summary>
        sealed class OptInLinkDevice : CrcLinkDevice
        {
            public OptInLinkDevice(int hardwareVersion, int major, int minor, int fwInternal, BTCRCMode crcMode)
                : base(hardwareVersion, major, minor, fwInternal, crcMode)
            {
            }

            public void OptInToLogStartNack()
            {
                WriteLogStartNackOptIn();
            }

            public void SetFirmwareIdentifier(int identifier)
            {
                FirmwareIdentifier = identifier;
            }

            public void SetUp(bool setupDevice, BTCRCMode crcModeToSetup)
            {
                SetupDevice = setupDevice;
                CRCModeToSetup = crcModeToSetup;
            }

            /// <summary>What Connect runs for a Shimmer3 or Shimmer3R on LogAndStream, once the versions are read.</summary>
            public void Initialize()
            {
                InitializeShimmer3SDBT();
            }
        }
    }
}
