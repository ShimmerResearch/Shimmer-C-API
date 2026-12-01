using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShimmerAPI.Radios;

namespace ShimmerBluetoothTests
{
    /// <summary>
    /// DEV-1645: the IF820's module firmware v1.4.16.16, on every Shimmer3R shipped, never answers a
    /// single BLE write of 64 bytes or more. A Shimmer3R's BLE links cut each write into pieces of at
    /// most <see cref="BleWritePieces.Shimmer3RMaxWrite"/> bytes, in order.
    /// </summary>
    [TestClass]
    public class BleWritePiecesTest
    {
        static byte[] SetInfomemPage()
        {
            var bytes = new byte[132];
            bytes[0] = 0x8C;
            bytes[1] = 128;
            for (var i = 4; i < bytes.Length; i++) bytes[i] = (byte)i;
            return bytes;
        }

        [TestMethod]
        public void TheShimmer3RLimitIsBelow64Bytes()
        {
            Assert.IsTrue(BleWritePieces.Shimmer3RMaxWrite < 64);
        }

        [TestMethod]
        public void A132ByteCommandGoesInSevenPiecesInOrder()
        {
            var bytes = SetInfomemPage();
            var pieces = BleWritePieces.Split(bytes, BleWritePieces.Shimmer3RMaxWrite);
            CollectionAssert.AreEqual(new[] { 20, 20, 20, 20, 20, 20, 12 }, pieces.Select(p => p.Length).ToArray());
            CollectionAssert.AreEqual(bytes, pieces.SelectMany(p => p).ToArray());
        }

        [TestMethod]
        public void AShortCommandGoesWhole()
        {
            var bytes = new byte[] { 0x8E, 0x80, 0x00, 0x00 };
            var pieces = BleWritePieces.Split(bytes, BleWritePieces.Shimmer3RMaxWrite);
            Assert.AreEqual(1, pieces.Count);
            CollectionAssert.AreEqual(bytes, pieces[0]);
            Assert.AreEqual(1, BleWritePieces.Split(new byte[20], BleWritePieces.Shimmer3RMaxWrite).Count);
        }

        [TestMethod]
        public void WithNoLimitACommandGoesWhole()
        {
            Assert.AreEqual(1, BleWritePieces.Split(SetInfomemPage(), int.MaxValue).Count);
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentOutOfRangeException))]
        public void APieceHoldsAtLeastOneByte()
        {
            BleWritePieces.Split(new byte[4], 0);
        }
    }
}
