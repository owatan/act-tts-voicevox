using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace ActVoicevox
{
    internal static class Wave
    {
        // VOICEVOX returns a RIFF stream with a known PCM length even when streaming.
        internal static byte[] Read(Stream stream, Action<byte[], int, int> output, CancellationToken stop)
        {
            var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("RIFF");
            reader.ReadUInt32();
            if (reader.ReadUInt32() != 0x45564157) throw new InvalidDataException("WAVE");
            bool format = false;
            for (int i = 0; i < 32; i++)
            {
                uint tag = reader.ReadUInt32();
                int size = reader.ReadInt32();
                if (size < 0 || size > 8 * 1024 * 1024) throw new InvalidDataException("WAV size");
                if (tag == 0x61746164)
                {
                    if (!format || size == 0 || size % 2 != 0) throw new InvalidDataException("PCM");
                    var pcm = new byte[size];
                    int received = 0, sent = 0;
                    while (received < size)
                    {
                        stop.ThrowIfCancellationRequested();
                        int count = stream.Read(pcm, received, Math.Min(16384, size - received));
                        if (count == 0) throw new EndOfStreamException();
                        received += count;
                        // TCP may split a sample. Hand off complete samples in blocks of at least 40 ms.
                        int ready = received & ~1;
                        if (ready - sent >= 1920 || received == size)
                        {
                            if (output != null) output(pcm, sent, ready - sent);
                            sent = ready;
                        }
                    }
                    return pcm;
                }
                if (size > 65536) throw new InvalidDataException("WAV header");
                if (tag == 0x20746d66)
                {
                    if (size < 16 || reader.ReadInt16() != 1 || reader.ReadInt16() != 1 ||
                        reader.ReadInt32() != 24000 || reader.ReadInt32() != 48000 ||
                        reader.ReadInt16() != 2 || reader.ReadInt16() != 16)
                        throw new InvalidDataException("24 kHz mono PCM16 expected");
                    format = true;
                    size -= 16;
                }
                size += size & 1;
                if (reader.ReadBytes(size).Length != size) throw new EndOfStreamException();
            }
            throw new InvalidDataException("WAV data");
        }
    }

    internal interface IAudio : IDisposable
    {
        void Open();
        void Write(byte[] data, int offset, int count);
        void Drain(CancellationToken stop);
    }

    // One worker owns the device and all native buffers. Windows keeps each header
    // and its samples until waveOutUnprepareHeader succeeds.
    internal sealed class WaveOut : IAudio
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct Format
        {
            internal ushort Tag, Channels;
            internal uint Rate, BytesPerSecond;
            internal ushort Alignment, Bits, Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            internal IntPtr Data;
            internal uint Length, Recorded;
            internal UIntPtr User;
            internal uint Flags, Loops;
            internal IntPtr Next, Reserved;
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(out IntPtr device, uint id, ref Format format,
            IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr device);

        private static readonly int HeaderSize = Marshal.SizeOf(typeof(Header));
        private readonly Queue<IntPtr> pending = new Queue<IntPtr>();
        private readonly AutoResetEvent completed = new AutoResetEvent(false);
        private IntPtr device;

        private static void Check(int error)
        {
            if (error != 0) throw new IOException("waveOut error " + error);
        }

        public void Open()
        {
            if (device != IntPtr.Zero) return;
            var format = new Format { Tag = 1, Channels = 1, Rate = 24000, BytesPerSecond = 48000,
                Alignment = 2, Bits = 16 };
            IntPtr handle;
            Check(waveOutOpen(out handle, uint.MaxValue, ref format,
                completed.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000)); // CALLBACK_EVENT
            device = handle;
        }

        public void Write(byte[] data, int offset, int count)
        {
            Open();
            IntPtr block = Marshal.AllocHGlobal(HeaderSize + count);
            var header = new Header { Data = block + HeaderSize, Length = (uint)count };
            Marshal.StructureToPtr(header, block, false);
            Marshal.Copy(data, offset, header.Data, count);
            int result = waveOutPrepareHeader(device, block, HeaderSize);
            if (result != 0)
            {
                Marshal.FreeHGlobal(block);
                Check(result);
            }
            pending.Enqueue(block);
            Check(waveOutWrite(device, block, HeaderSize));
        }

        public void Drain(CancellationToken stop)
        {
            var signals = new[] { completed, stop.WaitHandle };
            while (pending.Count != 0)
            {
                stop.ThrowIfCancellationRequested();
                int result = waveOutUnprepareHeader(device, pending.Peek(), HeaderSize);
                if (result == 33) // WAVERR_STILLPLAYING
                {
                    WaitHandle.WaitAny(signals, 100);
                    continue;
                }
                Check(result);
                Marshal.FreeHGlobal(pending.Dequeue());
            }
        }

        public void Dispose()
        {
            if (device != IntPtr.Zero)
            {
                waveOutReset(device);
                while (pending.Count > 0)
                {
                    var block = pending.Dequeue();
                    if (waveOutUnprepareHeader(device, block, HeaderSize) == 0) Marshal.FreeHGlobal(block);
                }
                waveOutClose(device);
                device = IntPtr.Zero;
            }
            completed.Dispose();
        }
    }
}
