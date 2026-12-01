using System;
using System.IO;
using InTheHand.Bluetooth;
using System.Collections.Concurrent;
using System.Threading;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using ShimmerAPI.Utilities;
using ShimmerAPI.Radios;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShimmerAPI
{
    public class ShimmerLogAndStream32FeetBLE : ShimmerLogAndStream
    {
        private BluetoothDevice bluetoothDevice { get; set; }
        private GattService ServiceTXRX { get; set; }
        private GattCharacteristic UartTX { get; set; }
        private GattCharacteristic UartRX { get; set; }
        protected String macAddress { get; set; }
        /// <summary>What the notifications delivered, for ReadByte. A new one for each link: see OpenConnection.</summary>
        LinkByteBuffer received = new LinkByteBuffer();
        /// <summary>
        /// Holds Windows' short connection interval for this link: once released, the link goes back to
        /// Windows' default. Kept as an IDisposable, so a Windows without the request never loads its type.
        /// </summary>
        IDisposable connectionParametersRequest;
        /// <summary>
        /// The most bytes one write carries to this link's module: <see cref="BleWritePieces.Shimmer3RMaxWrite"/>
        /// on a Shimmer3R (DEV-1645), no limit of its own on a Shimmer3. Set when the service is found.
        /// </summary>
        int maxWrite = int.MaxValue;
        /// <summary>The writes, one after another, so the pieces of two never interleave.</summary>
        Task writing = Task.CompletedTask;
        readonly object writeGate = new object();
        private static bool Debug = false;
        /// <summary>
        ///
        /// </summary>
        /// <param name="devID"></param>
        /// <param name="bMacAddress"> for example 114f439f84aa</param>
        /// <param name="hwVersion">The device to look for first. A device that turns out to be the other one,
        /// Shimmer3 or Shimmer3R, still connects.</param>
        public ShimmerLogAndStream32FeetBLE(String devID, String bMacAddress, ShimmerVersion hwVersion)
          : base(devID)
        {
            HardwareVersion = (int)hwVersion;
            macAddress = bMacAddress;
        }

        public override string GetShimmerAddress()
        {
            return macAddress;
        }

        public override void SetShimmerAddress(string address)
        {
            macAddress = address;
        }

        protected override void CloseConnection()
        {
            try
            {
                // None when Windows does not know the address. The read thread closes the link as it
                // stops, which it now does after a failed connect too (DEV-1314)
                if (bluetoothDevice != null)
                {
                    bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
                    ReleaseConnectionParameters();
                    bluetoothDevice.Gatt.Disconnect();
                }
            }
            finally
            {
                // Wakes a ReadByte that is waiting, so the read thread stops rather than wait for a
                // byte that cannot come. Last, so Disconnect stops the thread straight after
                received.Close();
            }
        }

        protected override void FlushConnection()
        {

        }

        protected override void FlushInputConnection()
        {

        }

        protected override bool IsConnectionOpen()
        {
            if(bluetoothDevice == null)
            {
                return false;
            }
            return bluetoothDevice.Gatt.IsConnected;
        }

        private void ConnectFail()
        {
            
            CloseConnection();
            SetState(SHIMMER_STATE_NONE);
        }

        protected override void OpenConnection()
        {
            try
            {
                SetState(SHIMMER_STATE_CONNECTING);
                // A closed buffer stays closed, and a previous link's bytes are not this link's
                received = new LinkByteBuffer();
                bluetoothDevice = BluetoothDevice.FromIdAsync(macAddress).GetAwaiter().GetResult();
                if (bluetoothDevice == null)
                {
                    Console.WriteLine("Radio Plugin 32Feet: Windows knows no BLE device " + macAddress);
                    ConnectFail();
                    return;
                }
                bluetoothDevice.Gatt.ConnectAsync().GetAwaiter().GetResult();
                Console.WriteLine("current mtu value " + bluetoothDevice.Gatt.Mtu);

                // The version given only says which device's service to ask for first. A Shimmer3 given
                // as a Shimmer3R, as Shimmer Capture gives every BLE address, has the other one (DEV-1314).
                // The connect sequence then reads the real version from the device.
                int otherVersion = HardwareVersion == (int)ShimmerVersion.SHIMMER3R ? (int)ShimmerVersion.SHIMMER3 : (int)ShimmerVersion.SHIMMER3R;
                BluetoothUuid TxID, RxID;
                if (!FindUartService(HardwareVersion, out TxID, out RxID) && !FindUartService(otherVersion, out TxID, out RxID))
                {
                    Console.WriteLine("Service TXRX null");
                    ConnectFail();
                    return;
                }
                if (HardwareVersion == (int)ShimmerVersion.SHIMMER3)
                {
                    RequestShortConnectionInterval();
                }

                UartTX = ServiceTXRX.GetCharacteristicAsync(TxID).GetAwaiter().GetResult();
                if (UartTX == null)
                {
                    Console.WriteLine("UARTTX null");
                    ConnectFail();
                    return;
                }
                UartRX = ServiceTXRX.GetCharacteristicAsync(RxID).GetAwaiter().GetResult();
                if (UartRX == null)
                {
                    Console.WriteLine("UARTRX null");
                    ConnectFail();
                    return;
                }
                UartRX.CharacteristicValueChanged += Gc_ValueChanged;
                UartRX.StartNotificationsAsync().GetAwaiter().GetResult();
                bluetoothDevice.GattServerDisconnected += Device_GattServerDisconnected;
                Console.WriteLine("current mtu value" + bluetoothDevice.Gatt.Mtu);
            }
            catch (Exception ex)
            {
                if (bluetoothDevice != null)
                {
                    bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
                    ReleaseConnectionParameters();
                    bluetoothDevice.Gatt.Disconnect();
                }
                Console.WriteLine("Radio Plugin 32Feet Exception " + ex.Message);
            }
        }

        /// <summary>
        /// Asks the connected device for the given device's UART service: a Shimmer3's RN4678 service or
        /// a Shimmer3R's. If it has it, this link takes that service, its characteristics and that
        /// hardware version. Any version but a Shimmer3R's asks for a Shimmer3's.
        /// </summary>
        private bool FindUartService(int hardwareVersion, out BluetoothUuid txID, out BluetoothUuid rxID)
        {
            bool shimmer3R = hardwareVersion == (int)ShimmerVersion.SHIMMER3R;
            BluetoothUuid serviceID = BluetoothUuid.FromGuid(new Guid(shimmer3R ? "65333333-A115-11E2-9E9A-0800200CA100" : "49535343-fe7d-4ae5-8fa9-9fafd205e455"));
            txID = BluetoothUuid.FromGuid(new Guid(shimmer3R ? "65333333-A115-11E2-9E9A-0800200CA102" : "49535343-8841-43f4-a8d4-ecbe34729bb3"));
            rxID = BluetoothUuid.FromGuid(new Guid(shimmer3R ? "65333333-A115-11E2-9E9A-0800200CA101" : "49535343-1e4d-4bd9-ba61-23c647249616"));
            GattService service = bluetoothDevice.Gatt.GetPrimaryServiceAsync(serviceID).GetAwaiter().GetResult();
            if (service == null)
            {
                return false;
            }
            ServiceTXRX = service;
            HardwareVersion = shimmer3R ? (int)ShimmerVersion.SHIMMER3R : (int)ShimmerVersion.SHIMMER3;
            maxWrite = shimmer3R ? BleWritePieces.Shimmer3RMaxWrite : int.MaxValue;
            return true;
        }

        /// <summary>
        /// Asks Windows for its short connection interval (ThroughputOptimized), which Windows 11 allows.
        /// On Windows' default interval a Shimmer3's RN4678 carries less than a 256 Hz stream needs, so it
        /// drops samples in bursts (DEV-1272). Where Windows lacks the request or refuses it, the link keeps
        /// the default interval. A Shimmer3R is not asked: it gets a better link on its own, and the
        /// request raised its longest silence from about 23 ms to 45-50 ms.
        /// </summary>
        private void RequestShortConnectionInterval()
        {
            try
            {
                if (!Windows.Foundation.Metadata.ApiInformation.IsMethodPresent("Windows.Devices.Bluetooth.BluetoothLEDevice", "RequestPreferredConnectionParameters"))
                {
                    Console.WriteLine("Radio Plugin 32Feet: this Windows cannot request a connection interval");
                    return;
                }
                RequestThroughputOptimizedConnectionParameters();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Radio Plugin 32Feet connection interval request failed: " + ex.Message);
            }
        }

        /// <summary>Only called where Windows has the request, so its types load only there.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RequestThroughputOptimizedConnectionParameters()
        {
            Windows.Devices.Bluetooth.BluetoothLEDevice device = bluetoothDevice;
            var request = device.RequestPreferredConnectionParameters(Windows.Devices.Bluetooth.BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
            connectionParametersRequest = request;
            Console.WriteLine("Radio Plugin 32Feet connection interval request: " + request.Status);
        }

        private void ReleaseConnectionParameters()
        {
            IDisposable request = connectionParametersRequest;
            connectionParametersRequest = null;
            if (request != null)
            {
                try
                {
                    request.Dispose();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Radio Plugin 32Feet connection interval release failed: " + ex.Message);
                }
            }
        }

        private void Device_GattServerDisconnected(object sender, EventArgs e)
        {
            //connection lost
            /*
            Console.WriteLine("Connection Lost. Please reconnect.");
            bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
            bluetoothDevice.Gatt.Disconnect();
            */
            bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
            bluetoothDevice.Gatt.Disconnect();
            CustomEventArgs newEventArgs = new CustomEventArgs((int)ShimmerIdentifier.MSG_IDENTIFIER_NOTIFICATION_MESSAGE, "Connection lost");
            OnNewEvent(newEventArgs);
            Disconnect();
            
        }

        private void Gc_ValueChanged(object sender, GattCharacteristicValueChangedEventArgs args)
        {
            
            if (Debug)
            {
                Console.WriteLine("RXB:" + BitConverter.ToString(args.Value).Replace("-", ""));
            }
            received.Add(args.Value);
        }

        /// <summary>
        /// The next byte the device sent, waiting up to ReadTimeout for one and then throwing
        /// TimeoutException, as the serial port's read does. It used to spin until a byte arrived, with no
        /// timeout and no check of the link: the read thread took a whole CPU core while connected, and
        /// never stopped after Disconnect, so each link left a core spinning until the process ended
        /// (DEV-1270). ReadData's timeout handling, the idle status poll and "Connection lost", now
        /// works over BLE as it does over a serial port.
        /// </summary>
        protected override int ReadByte()
        {
            return received.Read(ReadTimeout);
        }

        /// <summary>
        /// Writes without waiting for the write to finish. This is async void, so an exception from the
        /// write would reach no caller and end the process instead: a write to a link that has gone, such
        /// as ReadData's status poll in the moment Disconnect tears the link down, is logged and dropped.
        /// To a Shimmer3R a write goes in pieces of at most <see cref="BleWritePieces.Shimmer3RMaxWrite"/>
        /// bytes: its IF820 on module firmware v1.4.16.16 never answers a write of 64 bytes or more
        /// (DEV-1645). Writes are queued, each starting once the one before it has finished, so the
        /// pieces of two never interleave.
        /// </summary>
        protected override async void WriteBytes(byte[] b, int index, int length)
        {
            if (GetState() != SHIMMER_STATE_NONE)
            {
                try
                {
                    var tx = UartTX;
                    var pieces = BleWritePieces.Split(b, maxWrite);
                    Task mine;
                    lock (writeGate)
                    {
                        mine = writing = WriteInOrderAsync(writing, tx, pieces);
                    }
                    await mine;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Radio Plugin 32Feet write failed: " + ex.Message);
                }
            }
        }

        /// <summary>Waits for the write before, failed or not, then writes each piece in turn.</summary>
        static async Task WriteInOrderAsync(Task before, GattCharacteristic tx, IList<byte[]> pieces)
        {
            try
            {
                await before;
            }
            catch
            {
                // Its own WriteBytes has logged it.
            }
            foreach (var piece in pieces)
            {
                await tx.WriteValueWithoutResponseAsync(piece);
            }
        }
    }
}
