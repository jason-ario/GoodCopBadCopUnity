#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace GoodCopBadCop.PhonePlay
{
    public sealed class PhonePlayStream : MonoBehaviour
    {
        public const string AddressKey = "GCBC.PhonePlay.Address";
        public static bool IsActive => SessionState.GetString(AddressKey, "") != "";
        public static DebugStartPoint StartPoint => (DebugStartPoint)SessionState.GetInt(AddressKey + ".Point", 0);
        public static int StartDay => SessionState.GetInt(AddressKey + ".Day", 1);
        public static DebugDayStartMode StartMode => (DebugDayStartMode)SessionState.GetInt(AddressKey + ".Mode", 0);

        public static void SetStart(DebugStartPoint point, int day, DebugDayStartMode mode)
        {
            SessionState.SetInt(AddressKey + ".Point", (int)point);
            SessionState.SetInt(AddressKey + ".Day", day);
            SessionState.SetInt(AddressKey + ".Mode", (int)mode);
        }

        public string Address { get; private set; }
        public Vector2 ReceivedLook { get; private set; }
        public string Status => error ?? (pin == null ? "Starting…" : pin + (live ? "   •   Connected" : "   •   Waiting for phone"));
        volatile string error, pin;
        Process server;
        Gamepad pad;
        bool live;
        readonly object gate = new();
        readonly Queue<string> transitions = new();
        string pending, lastMask;
        long received;
        readonly object pipeGate = new();
        // Two encoding slots allow overlap without accumulating a queue of old frames.
        readonly byte[][] buffers = new byte[2][];
        readonly int[] busy = new int[2];
        int reading, frameId, lastSent;
        bool asyncRead;
        volatile bool closing, fast, endRequested;
        System.Threading.Timer audioTimer;
        volatile int sampleRate;
        volatile bool pipeFailed;
        AudioListener listener;
        volatile PhonePlayAudioTap tap;
        double nextListenerSearch;
        RenderTexture full, small;
        Texture2D pixels;

        public void Begin(string address)
        {
            Address = address;
            var info = new ProcessStartInfo("node.exe", "server.mjs " + address)
            {
                WorkingDirectory = Path.GetFullPath("Tools/PhonePlay"),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            try
            {
                server = Process.Start(info);
                server.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    if (e.Data == "END_SESSION") { endRequested = true; return; }
                    if (e.Data.StartsWith("PIN ")) { pin = e.Data; return; }
                    if (e.Data == "FAST" || e.Data == "HD") { fast = e.Data == "FAST"; return; }
                    lock (gate)
                    {
                        // Preserve short button taps between game frames, coalesce stick motion.
                        var mask = e.Data.Substring(0, e.Data.IndexOf(','));
                        if (lastMask != mask)
                        {
                            if (transitions.Count == 8) transitions.Dequeue();
                            transitions.Enqueue(e.Data);
                            lastMask = mask;
                        }
                        pending = e.Data;
                        received = Stopwatch.GetTimestamp();
                    }
                };
                server.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) error ??= e.Data; };
                server.BeginOutputReadLine();
                server.BeginErrorReadLine();
                var pipe = server.StandardInput.BaseStream;
                audioTimer = new System.Threading.Timer(SendAudio, pipe, 20, 20);
                asyncRead = SystemInfo.supportsAsyncGPUReadback;
                InputSystem.onBeforeUpdate += PumpInput;
                StartCoroutine(Capture());
            }
            catch (Exception e) { error = e.Message; Shutdown(); }
        }

        // Browser standard gamepad order. Analog triggers are separate from the button mask.
        static readonly GamepadButton[] Buttons =
        {
            GamepadButton.South, GamepadButton.East, GamepadButton.West, GamepadButton.North,
            GamepadButton.LeftShoulder, GamepadButton.RightShoulder, default, default,
            GamepadButton.Select, GamepadButton.Start, GamepadButton.LeftStick, GamepadButton.RightStick,
            GamepadButton.DpadUp, GamepadButton.DpadDown, GamepadButton.DpadLeft, GamepadButton.DpadRight
        };

        public static GamepadState Decode(string packet)
        {
            var v = packet.Split(',').Select(int.Parse).ToArray();
            float Axis(int index) => Mathf.Clamp(v[index] / 1000f, -1, 1);
            var state = new GamepadState
            {
                leftStick = new Vector2(Axis(1), -Axis(2)), rightStick = new Vector2(Axis(3), -Axis(4)),
                leftTrigger = Mathf.Clamp01(Axis(5)), rightTrigger = Mathf.Clamp01(Axis(6))
            };
            for (int i = 0; i < Buttons.Length; ++i)
                if (i != 6 && i != 7 && (v[0] & (1 << i)) != 0) state = state.WithButton(Buttons[i]);
            return state;
        }

        void Update()
        {
            if (server == null) return;
            // The process callback runs off-thread. Use the normal Editor exit and cleanup path.
            if (endRequested && !closing && IsActive && EditorApplication.isPlaying)
            {
                endRequested = false;
                EditorApplication.ExitPlaymode();
                return;
            }
            if (server.HasExited || pipeFailed)
            {
                error ??= "Phone server stopped. Check Node.js and port 8443.";
                Shutdown();
                return;
            }
            if (pad != null && pad.added) ReceivedLook = pad.rightStick.ReadUnprocessedValue();
            lock (gate)
            {
                live = received != 0 && Stopwatch.GetTimestamp() - received < Stopwatch.Frequency / 2;
                if (!live)
                {
                    transitions.Clear();
                    lastMask = pending = null;
                }
            }
            if (!live) { Release(); return; }
            TrackListener();
            pad ??= InputSystem.AddDevice<Gamepad>("PhoneGamepad");
        }

        // Include packets that arrived since the last Update in this frame's input pass.
        void PumpInput()
        {
            if (pad == null || (InputState.currentUpdateType & (InputUpdateType.Dynamic | InputUpdateType.Fixed)) == 0)
                return;
            string packet;
            lock (gate)
            {
                if (Stopwatch.GetTimestamp() - received >= Stopwatch.Frequency / 2) return;
                packet = transitions.Count > 0 ? transitions.Dequeue() : pending;
                if (packet == pending) pending = null;
            }
            if (packet != null) InputSystem.QueueStateEvent(pad, Decode(packet));
        }

        void TrackListener()
        {
            sampleRate = AudioSettings.outputSampleRate;
            if (!listener || !listener.isActiveAndEnabled || !tap)
            {
                if (tap) Destroy(tap);
                tap = null;
                if (Time.realtimeSinceStartupAsDouble < nextListenerSearch) return;
                nextListenerSearch = Time.realtimeSinceStartupAsDouble + .5;
                listener = FindObjectsByType<AudioListener>()
                    .FirstOrDefault(item => item.isActiveAndEnabled);
                if (!listener) return;
                tap = listener.gameObject.AddComponent<PhonePlayAudioTap>();
            }
        }

        // Keep audio flowing through frame hitches. Never call Unity APIs on this thread.
        void SendAudio(object state)
        {
            if (ReferenceEquals(tap, null) || !System.Threading.Monitor.TryEnter(pipeGate)) return;
            try
            {
                var pcm = tap?.Drain(sampleRate);
                if (pcm != null) Send((Stream)state, pcm, true);
            }
            catch (IOException) { pipeFailed = true; }
            catch (ObjectDisposedException) { pipeFailed = true; }
            finally { System.Threading.Monitor.Exit(pipeGate); }
        }

        // Positive lengths are JPEG. Negative lengths are the sample rate followed by stereo PCM16.
        static void Send(Stream pipe, byte[] data, bool audio)
        {
            pipe.Write(BitConverter.GetBytes(audio ? -data.Length : data.Length), 0, 4);
            pipe.Write(data, 0, data.Length);
            pipe.Flush();
        }

        IEnumerator Capture()
        {
            var end = new WaitForEndOfFrame();
            const double interval = 1d / 30;
            double next = 0;
            while (true)
            {
                yield return end;
                double now = Time.realtimeSinceStartupAsDouble;
                if (!live || now < next || reading >= 3) continue;
                int w = Screen.width, h = Screen.height;
                if (w <= 0 || h <= 0) continue;
                bool low = fast;
                float scale = Mathf.Min(low ? 960f / w : 1280f / w, low ? 540f / h : 720f / h);
                int width = Mathf.Max(1, Mathf.RoundToInt(w * scale));
                int height = Mathf.Max(1, Mathf.RoundToInt(h * scale));
                if (!full || full.width != w || full.height != h || small.width != width || small.height != height)
                {
                    if (reading != 0) continue;
                    FreeTextures();
                    full = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
                    small = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
                }
                // Carry fractional frame time forward instead of rounding to the next game frame.
                next = Math.Max(next + interval, now + interval * .25);
                int id = ++frameId;
                int quality = low ? 56 : 65;
                var previous = RenderTexture.active;
                try
                {
                    ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
                    if (SystemInfo.graphicsUVStartsAtTop)
                        Graphics.Blit(full, small, new Vector2(1, -1), Vector2.up);
                    else
                        Graphics.Blit(full, small);
                    if (asyncRead)
                    {
                        reading++;
                        AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request =>
                        {
                            reading--;
                            if (closing || !live) return;
                            if (request.hasError) { asyncRead = false; return; }
                            QueueFrame(request.GetData<byte>(), width, height, quality, id);
                        });
                    }
                    else
                    {
                        if (!pixels) pixels = new Texture2D(width, height, TextureFormat.RGBA32, false);
                        RenderTexture.active = small;
                        pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                        QueueFrame(pixels.GetRawTextureData<byte>(), width, height, quality, id);
                    }
                }
                finally { RenderTexture.active = previous; }
            }
        }

        void QueueFrame(Unity.Collections.NativeArray<byte> raw, int width, int height, int quality, int id)
        {
            int slot = Volatile.Read(ref busy[0]) == 0 ? 0 : Volatile.Read(ref busy[1]) == 0 ? 1 : -1;
            if (slot < 0) return;
            // The GPU readback memory expires after the callback. Reuse one managed array per worker.
            if (buffers[slot]?.Length != raw.Length) buffers[slot] = new byte[raw.Length];
            var rgba = buffers[slot];
            raw.CopyTo(rgba);
            var pipe = server.StandardInput.BaseStream;
            Volatile.Write(ref busy[slot], 1);
            Task.Run(() =>
            {
                try
                {
                    var jpeg = ImageConversion.EncodeArrayToJPG(rgba, GraphicsFormat.R8G8B8A8_UNorm,
                        (uint)width, (uint)height, 0, quality);
                    lock (pipeGate)
                    {
                        if (closing || id <= lastSent) return;
                        lastSent = id;
                        Send(pipe, jpeg, false);
                    }
                }
                catch (Exception e)
                {
                    if (!closing) { error = e.Message; pipeFailed = true; }
                }
                finally { Volatile.Write(ref busy[slot], 0); }
            });
        }

        void FreeTextures()
        {
            if (full) Destroy(full);
            if (small) Destroy(small);
            if (pixels) Destroy(pixels);
            pixels = null;
        }

        void Release()
        {
            if (tap) Destroy(tap);
            tap = null;
            listener = null;
            if (pad != null && pad.added) InputSystem.RemoveDevice(pad);
            pad = null;
        }

        void OnDisable() => Shutdown();

        public void Shutdown()
        {
            if (server == null) return;
            closing = true;
            InputSystem.onBeforeUpdate -= PumpInput;
            StopAllCoroutines();
            audioTimer?.Dispose();
            Release();
            FreeTextures();
            try { server.StandardInput.Close(); }
            catch (IOException) { /* Child already gone. */ }
            server.Dispose();
            server = null;
        }
    }
}
#endif
