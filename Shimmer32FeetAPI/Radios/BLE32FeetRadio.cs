using InTheHand.Bluetooth;
using ShimmerAPI;
using ShimmerAPI.Radios;
using ShimmerAPI.Utilities;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Shimmer32FeetAPI.Radios
{
    public class BLE32FeetRadio : AbstractRadio
    {
        public enum DeviceType
        {
            Shimmer3BLE,
            Shimmer3R
        }

        public BLE32FeetRadio(string macAddress, DeviceType devType)
        {
            MacAddress = macAddress;
            deviceType = devType;
        }

        DeviceType deviceType;

        private BluetoothDevice bluetoothDevice { get; set; }
        private GattService ServiceTXRX { get; set; }
        private GattCharacteristic UartTX { get; set; }
        private GattCharacteristic UartRX { get; set; }
        String MacAddress;
        /// <summary>The writes, one after another, so the pieces of two never interleave.</summary>
        Task writing = Task.CompletedTask;
        readonly object writeGate = new object();
        protected void OpenConnection()
        {
            try
            {
                CurrentRadioStatus = RadioStatus.Connecting;
                RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
                //SetState(SHIMMER_STATE_CONNECTING);
                bluetoothDevice = BluetoothDevice.FromIdAsync(MacAddress).GetAwaiter().GetResult();
                if (bluetoothDevice == null)
                {
                    CurrentRadioStatus = RadioStatus.Disconnected;
                    RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
                    return;
                }
                bluetoothDevice.Gatt.ConnectAsync().GetAwaiter().GetResult();
                Console.WriteLine("current mtu value " + bluetoothDevice.Gatt.Mtu);
                BluetoothUuid TxID = BluetoothUuid.FromGuid(new Guid("49535343-8841-43f4-a8d4-ecbe34729bb3"));
                BluetoothUuid RxID = BluetoothUuid.FromGuid(new Guid("49535343-1e4d-4bd9-ba61-23c647249616"));
                BluetoothUuid ServiceID = BluetoothUuid.FromGuid(new Guid("49535343-fe7d-4ae5-8fa9-9fafd205e455"));
                if (deviceType.Equals(DeviceType.Shimmer3BLE))
                {
                    TxID = BluetoothUuid.FromGuid(new Guid("49535343-8841-43f4-a8d4-ecbe34729bb3"));
                    RxID = BluetoothUuid.FromGuid(new Guid("49535343-1e4d-4bd9-ba61-23c647249616"));
                    ServiceID = BluetoothUuid.FromGuid(new Guid("49535343-fe7d-4ae5-8fa9-9fafd205e455"));
                } else if (deviceType.Equals(DeviceType.Shimmer3R)){
                    RxID = BluetoothUuid.FromGuid(new Guid("65333333-A115-11E2-9E9A-0800200CA101"));
                    TxID = BluetoothUuid.FromGuid(new Guid("65333333-A115-11E2-9E9A-0800200CA102"));
                    ServiceID = BluetoothUuid.FromGuid(new Guid("65333333-A115-11E2-9E9A-0800200CA100"));
                }
                ServiceTXRX = bluetoothDevice.Gatt.GetPrimaryServiceAsync(ServiceID).GetAwaiter().GetResult();
                if (ServiceTXRX != null)
                {
                    UartTX = ServiceTXRX.GetCharacteristicAsync(TxID).GetAwaiter().GetResult();
                    if (UartTX == null)
                    {
                        Console.WriteLine("UARTTX null");
                        //return false;
                    }
                    UartRX = ServiceTXRX.GetCharacteristicAsync(RxID).GetAwaiter().GetResult();
                    if (UartRX == null)
                    {
                        Console.WriteLine("UARTRX null");
                       // return false;
                    }
                    UartRX.CharacteristicValueChanged += Gc_ValueChanged;
                    UartRX.StartNotificationsAsync().GetAwaiter().GetResult();
                    bluetoothDevice.GattServerDisconnected += Device_GattServerDisconnected;
                    Console.WriteLine("current mtu value" + bluetoothDevice.Gatt.Mtu);
                    CurrentRadioStatus = RadioStatus.Connected;
                    RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
                }
                else
                {
                    CurrentRadioStatus = RadioStatus.Disconnected;
                    RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
                    Console.WriteLine("Service TXRX null");
                    //return false;
                }

            }
            catch (Exception ex)
            {
                if (bluetoothDevice != null)
                {
                    bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
                    bluetoothDevice.Gatt.Disconnect();
                }
                CurrentRadioStatus = RadioStatus.Disconnected;
                RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
                Console.WriteLine("Radio Plugin 32Feet Exception " + ex.Message);
                //return false;
            }
            //return true;

        }

        public override bool Connect()
        {
            Thread thread = new Thread(OpenConnection);
            // Start the thread
            thread.Start();
            return true;
            
            /*
            try
            {
                //SetState(SHIMMER_STATE_CONNECTING);
                bluetoothDevice = BluetoothDevice.FromIdAsync(MacAddress).GetAwaiter().GetResult();
                bluetoothDevice.Gatt.ConnectAsync().GetAwaiter().GetResult();
                Console.WriteLine("current mtu value " + bluetoothDevice.Gatt.Mtu);
                BluetoothUuid TxID = BluetoothUuid.FromGuid(new Guid("49535343-8841-43f4-a8d4-ecbe34729bb3"));
                BluetoothUuid RxID = BluetoothUuid.FromGuid(new Guid("49535343-1e4d-4bd9-ba61-23c647249616"));
                BluetoothUuid ServiceID = BluetoothUuid.FromGuid(new Guid("49535343-fe7d-4ae5-8fa9-9fafd205e455"));
                ServiceTXRX = bluetoothDevice.Gatt.GetPrimaryServiceAsync(ServiceID).GetAwaiter().GetResult();
                if (ServiceTXRX != null)
                {
                    UartTX = ServiceTXRX.GetCharacteristicAsync(TxID).GetAwaiter().GetResult();
                    if (UartTX == null)
                    {
                        Console.WriteLine("UARTTX null");
                        return false;
                    }
                    UartRX = ServiceTXRX.GetCharacteristicAsync(RxID).GetAwaiter().GetResult();
                    if (UartRX == null)
                    {
                        Console.WriteLine("UARTRX null");
                        return false;
                    }
                    UartRX.CharacteristicValueChanged += Gc_ValueChanged;
                    UartRX.StartNotificationsAsync().GetAwaiter().GetResult();
                    bluetoothDevice.GattServerDisconnected += Device_GattServerDisconnected;
                    Console.WriteLine("current mtu value" + bluetoothDevice.Gatt.Mtu);
                }
                else
                {
                    Console.WriteLine("Service TXRX null");
                    return false;
                }

            }
            catch (Exception ex)
            {
                if (bluetoothDevice != null)
                {
                    bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
                    bluetoothDevice.Gatt.Disconnect();
                }
                Console.WriteLine("Radio Plugin 32Feet Exception " + ex.Message);
                return false;
            }
            return true;
            */
        }

        public override bool Disconnect()
        {
            bluetoothDevice.GattServerDisconnected -= Device_GattServerDisconnected;
            try
            {
                bluetoothDevice.Gatt.Disconnect();
            } catch
            {
                return false;
            }
            CurrentRadioStatus = RadioStatus.Disconnected;
            RadioStatusChanged?.Invoke(this, CurrentRadioStatus);
            return true;
        }

        /// <summary>
        /// Starts the write and returns. To a Shimmer3R it goes in pieces of at most
        /// <see cref="BleWritePieces.Shimmer3RMaxWrite"/> bytes: its IF820 on module firmware v1.4.16.16
        /// never answers a write of 64 bytes or more (DEV-1645). Writes are queued, so the pieces of two
        /// never interleave.
        /// </summary>
        public override bool WriteBytes(byte[] bytes)
        {
            try
            {
                var tx = UartTX;
                var pieces = BleWritePieces.Split(bytes, deviceType == DeviceType.Shimmer3R ? BleWritePieces.Shimmer3RMaxWrite : int.MaxValue);
                lock (writeGate)
                {
                    writing = WriteInOrderAsync(writing, tx, pieces);
                }
            } catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return false;
            }
            return true;
        }

        /// <summary>Waits for the write before, failed or not, then writes each piece in turn.</summary>
        static async Task WriteInOrderAsync(Task before, GattCharacteristic tx, IList<byte[]> pieces)
        {
            try
            {
                await before;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            foreach (var piece in pieces)
            {
                await tx.WriteValueWithoutResponseAsync(piece);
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
            //CustomEventArgs newEventArgs = new CustomEventArgs((int)ShimmerIdentifier.MSG_IDENTIFIER_NOTIFICATION_MESSAGE, "Connection lost");
            //OnNewEvent(newEventArgs);
            Disconnect();

        }


        private void Gc_ValueChanged(object sender, GattCharacteristicValueChangedEventArgs args)
        {
            SendBytesReceived(args.Value);
        }

    }


}
