using System;
using System.Collections.Generic;

namespace ShimmerAPI.Radios
{
    /// <summary>
    /// How a host cuts one command into BLE writes for a Shimmer3R (DEV-1645).
    /// </summary>
    /// <remarks>
    /// The IF820's module firmware v1.4.16.16, on every Shimmer3R shipped, never answers a single BLE
    /// write of 64 bytes or more: a 132-byte SET_INFOMEM sent whole goes unanswered, and that
    /// connection answers nothing more. On the bench, pieces of 20 to 63 bytes were acknowledged every
    /// time, and 64 bytes or more never, on CA102 written without response and on CA101 written with
    /// response alike. The firmware reads the pieces as one stream, as it reads Bluetooth Classic.
    /// </remarks>
    public static class BleWritePieces
    {
        /// <summary>
        /// The most bytes written to a Shimmer3R's IF820 at once: what one write carries at the
        /// smallest MTU, so every link takes it.
        /// </summary>
        public const int Shimmer3RMaxWrite = 20;

        /// <summary>
        /// <paramref name="bytes"/> in pieces of at most <paramref name="maxWrite"/> bytes, in order;
        /// the array itself when it is no longer than that.
        /// </summary>
        public static IList<byte[]> Split(byte[] bytes, int maxWrite)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (maxWrite < 1) throw new ArgumentOutOfRangeException(nameof(maxWrite), maxWrite, "a piece holds at least one byte");
            if (bytes.Length <= maxWrite) return new[] { bytes };
            var pieces = new List<byte[]>((bytes.Length + maxWrite - 1) / maxWrite);
            for (var at = 0; at < bytes.Length; at += maxWrite)
            {
                var piece = new byte[Math.Min(maxWrite, bytes.Length - at)];
                Array.Copy(bytes, at, piece, 0, piece.Length);
                pieces.Add(piece);
            }
            return pieces;
        }
    }
}
