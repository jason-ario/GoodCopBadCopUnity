#if UNITY_EDITOR
using System;
using System.Threading;
using UnityEngine;

namespace GoodCopBadCop.PhonePlay
{
    // Added only to the active listener in Play Mode. Never change the PC mix or
    // wait for the network on Unity's audio thread.
    public sealed class PhonePlayAudioTap : MonoBehaviour
    {
        readonly byte[] buffer = new byte[32768];
        int count;

        void OnAudioFilterRead(float[] data, int channels)
        {
            if (channels < 1 || !Monitor.TryEnter(buffer)) return;
            try
            {
                int bytes = data.Length / channels * 4;
                if (bytes > buffer.Length) return;
                if (count + bytes > buffer.Length) count = 0;
                for (int i = 0; i < data.Length; i += channels)
                {
                    Append(data[i]);
                    Append(data[channels == 1 ? i : i + 1]);
                }
            }
            finally { Monitor.Exit(buffer); }
        }

        void Append(float value)
        {
            short sample = ToPcm(value);
            buffer[count++] = (byte)sample;
            buffer[count++] = (byte)(sample >> 8);
        }

        public static short ToPcm(float value) => (short)(Math.Max(-1f, Math.Min(1f, value)) * 32767);

        public byte[] Drain(int sampleRate)
        {
            lock (buffer)
            {
                if (count == 0) return null;
                var packet = new byte[count + 4];
                Buffer.BlockCopy(BitConverter.GetBytes(sampleRate), 0, packet, 0, 4);
                Buffer.BlockCopy(buffer, 0, packet, 4, count);
                count = 0;
                return packet;
            }
        }
    }
}
#endif
