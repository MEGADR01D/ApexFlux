using System;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Engine;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Native Windows 10 (20348+) / Windows 11 WASAPI Process Loopback audio capture
    /// using <c>ActivateAudioInterfaceAsync</c> + <c>AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS</c>
    /// in <c>PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE</c> mode (no virtual cables).
    ///
    /// <para>Strict COM lifecycle hygiene:</para>
    /// <list type="bullet">
    /// <item>Releases <c>IActivateAudioInterfaceAsyncOperation</c> immediately once
    /// <c>IAudioClient</c> is retrieved.</item>
    /// <item>Cleanly stops, resets, and releases <c>IAudioCaptureClient</c> and
    /// <c>IAudioClient</c> before re-activating on a new target PID.</item>
    /// </list>
    /// </summary>
    internal sealed class WasapiProcessLoopbackCapture : IDisposable
    {
        public delegate void AudioBufferCallback(ReadOnlySpan<float> interleavedFloatSamples, int channels, int sampleRate, uint targetPid);

        private const string VirtualAudioDeviceProcessLoopback = "VAD\\Process_Loopback";
        private const int AudioClientActivationTypeProcessLoopback = 1;
        private const int ProcessLoopbackModeIncludeTargetProcessTree = 0;

        private const int AudclntShareModeShared = 0;
        private const uint AudclntStreamFlagsLoopback = 0x00020000;
        private const uint AudclntStreamFlagsEventCallback = 0x00040000;
        private const uint AudclntBufferFlagsSilent = 0x2;

        private const ushort WaveFormatIeeeFloat = 0x0003;
        private const int SampleRate = 48000;
        private const ushort Channels = 2;
        private const ushort BitsPerSample = 32;

        private static readonly Guid IidIAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IidIAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

        private readonly object _lifecycleGate = new();
        private readonly AudioBufferCallback _onBuffer;

        private uint _targetPid;
        private volatile bool _running;
        private volatile bool _disposed;
        private Thread _captureThread;
        private ManualResetEventSlim _stopSignal;

        public uint TargetPid
        {
            get { lock (_lifecycleGate) return _targetPid; }
        }

        public bool IsRunning => _running;

        public WasapiProcessLoopbackCapture(AudioBufferCallback onBuffer)
        {
            _onBuffer = onBuffer ?? throw new ArgumentNullException(nameof(onBuffer));
        }

        /// <summary>
        /// Starts (or switches) process-tree loopback capture to <paramref name="pid"/>.
        /// Passing 0 stops any active capture cleanly.
        /// </summary>
        public bool SwitchTargetProcess(uint pid)
        {
            lock (_lifecycleGate)
            {
                if (_disposed) return false;
                if (pid == _targetPid && _running) return true;

                StopLocked();
                _targetPid = pid;
                if (pid == 0) return true;

                _stopSignal = new ManualResetEventSlim(false);
                _running = true;
                var stopSignal = _stopSignal;
                uint capturePid = pid;

                _captureThread = new Thread(() => CaptureLoop(capturePid, stopSignal))
                {
                    IsBackground = true,
                    Name = $"ApexFluxWasapiPid{capturePid}",
                    Priority = ThreadPriority.AboveNormal,
                };
                _captureThread.Start();
                return true;
            }
        }

        public void Stop()
        {
            lock (_lifecycleGate) StopLocked();
        }

        public void Dispose()
        {
            lock (_lifecycleGate)
            {
                if (_disposed) return;
                _disposed = true;
                StopLocked();
            }
        }

        private void StopLocked()
        {
            _running = false;
            _targetPid = 0;
            try { _stopSignal?.Set(); } catch { }
            if (_captureThread != null && _captureThread.IsAlive && _captureThread != Thread.CurrentThread)
            {
                _captureThread.Join(1500);
            }
            _captureThread = null;
            _stopSignal?.Dispose();
            _stopSignal = null;
        }

        private unsafe void CaptureLoop(uint pid, ManualResetEventSlim stopSignal)
        {
            IAudioClient audioClient = null;
            IAudioCaptureClient captureClient = null;
            AutoResetEvent sampleReadyEvent = null;
            IntPtr paramsPtr = IntPtr.Zero;
            IntPtr propVariantPtr = IntPtr.Zero;
            IntPtr waveFormatPtr = IntPtr.Zero;

            try
            {
                // ActivateAudioInterfaceAsync requires MTA or STA COM apartment;
                // .NET Thread defaults to MTA on Windows, which is ideal here.
                var activationParams = new AudioClientActivationParams
                {
                    ActivationType = AudioClientActivationTypeProcessLoopback,
                    ProcessLoopbackParams = new AudioClientProcessLoopbackParams
                    {
                        TargetProcessId = pid,
                        ProcessLoopbackMode = ProcessLoopbackModeIncludeTargetProcessTree,
                    },
                };

                int paramsSize = Marshal.SizeOf<AudioClientActivationParams>();
                paramsPtr = Marshal.AllocCoTaskMem(paramsSize);
                Marshal.StructureToPtr(activationParams, paramsPtr, false);

                var pv = new PropVariantBlob
                {
                    Vt = 65, // VT_BLOB
                    BlobSize = (uint)paramsSize,
                    BlobData = paramsPtr,
                };
                propVariantPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<PropVariantBlob>());
                Marshal.StructureToPtr(pv, propVariantPtr, false);

                var completion = new ActivationCompletionHandler();
                Guid iid = IidIAudioClient;
                int hr = ActivateAudioInterfaceAsync(
                    VirtualAudioDeviceProcessLoopback,
                    ref iid,
                    propVariantPtr,
                    completion,
                    out IActivateAudioInterfaceAsyncOperation asyncOp);

                // Release IActivateAudioInterfaceAsyncOperation immediately once activation completes
                // (or fails) to uphold strict COM lifecycle hygiene.
                if (hr < 0)
                {
                    if (asyncOp != null) SafeReleaseCom(ref asyncOp);
                    SdlDiagLog.WriteLine($"APEXFLUX WASAPI activate failed hr=0x{hr:X8} pid={pid}");
                    return;
                }

                try
                {
                    if (!completion.Wait(2000, stopSignal))
                    {
                        SdlDiagLog.WriteLine($"APEXFLUX WASAPI activate timed out pid={pid}");
                        return;
                    }
                    if (completion.ActivateHr < 0 || completion.AudioClient == null)
                    {
                        SdlDiagLog.WriteLine($"APEXFLUX WASAPI activate result failed hr=0x{completion.ActivateHr:X8} pid={pid}");
                        return;
                    }
                    audioClient = completion.AudioClient;
                }
                finally
                {
                    if (asyncOp != null) SafeReleaseCom(ref asyncOp);
                }

                // Configure 48 kHz stereo 32-bit IEEE float format for process loopback.
                var wfx = new WaveFormatEx
                {
                    FormatTag = WaveFormatIeeeFloat,
                    Channels = Channels,
                    SamplesPerSec = SampleRate,
                    BitsPerSample = BitsPerSample,
                    BlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                    AvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                    ExtraSize = 0,
                };
                waveFormatPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WaveFormatEx>());
                Marshal.StructureToPtr(wfx, waveFormatPtr, false);

                // 20 ms buffer duration (in 100-ns units: 200,000).
                const long bufferDuration100Ns = 200_000;
                hr = audioClient.Initialize(
                    AudclntShareModeShared,
                    AudclntStreamFlagsLoopback | AudclntStreamFlagsEventCallback,
                    bufferDuration100Ns,
                    0,
                    waveFormatPtr,
                    IntPtr.Zero);
                if (hr < 0)
                {
                    SdlDiagLog.WriteLine($"APEXFLUX WASAPI Initialize failed hr=0x{hr:X8} pid={pid}");
                    return;
                }

                sampleReadyEvent = new AutoResetEvent(false);
                hr = audioClient.SetEventHandle(sampleReadyEvent.SafeWaitHandle.DangerousGetHandle());
                if (hr < 0)
                {
                    SdlDiagLog.WriteLine($"APEXFLUX WASAPI SetEventHandle failed hr=0x{hr:X8} pid={pid}");
                    return;
                }

                Guid captureIid = IidIAudioCaptureClient;
                hr = audioClient.GetService(ref captureIid, out object captureObj);
                if (hr < 0 || captureObj is not IAudioCaptureClient cc)
                {
                    SdlDiagLog.WriteLine($"APEXFLUX WASAPI GetService failed hr=0x{hr:X8} pid={pid}");
                    return;
                }
                captureClient = cc;

                hr = audioClient.Start();
                if (hr < 0)
                {
                    SdlDiagLog.WriteLine($"APEXFLUX WASAPI Start failed hr=0x{hr:X8} pid={pid}");
                    return;
                }

                SdlDiagLog.WriteLine($"APEXFLUX WASAPI Process Loopback active on pid={pid}");

                var waitHandles = new WaitHandle[] { stopSignal.WaitHandle, sampleReadyEvent };
                float[] scratch = new float[SampleRate / 10 * Channels]; // 100 ms max scratch

                while (_running && !stopSignal.IsSet)
                {
                    int signaled = WaitHandle.WaitAny(waitHandles, 50);
                    if (signaled == 0 || !_running || stopSignal.IsSet) break;

                    while (_running && !stopSignal.IsSet)
                    {
                        hr = captureClient.GetNextPacketSize(out uint packetFrames);
                        if (hr < 0 || packetFrames == 0) break;

                        hr = captureClient.GetBuffer(
                            out IntPtr dataPtr,
                            out uint numFrames,
                            out uint flags,
                            out _,
                            out _);
                        if (hr < 0) break;

                        try
                        {
                            int sampleCount = (int)numFrames * Channels;
                            if (sampleCount > 0)
                            {
                                if (scratch.Length < sampleCount)
                                    scratch = new float[sampleCount];

                                if ((flags & AudclntBufferFlagsSilent) != 0 || dataPtr == IntPtr.Zero)
                                {
                                    Array.Clear(scratch, 0, sampleCount);
                                }
                                else
                                {
                                    new ReadOnlySpan<float>((void*)dataPtr, sampleCount).CopyTo(scratch);
                                }

                                _onBuffer(scratch.AsSpan(0, sampleCount), Channels, SampleRate, pid);
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(numFrames);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                SdlDiagLog.WriteLine($"APEXFLUX WASAPI capture fault pid={pid}: {ex.GetType().Name}");
            }
            finally
            {
                // Strict COM teardown order: Stop -> Reset -> Release IAudioCaptureClient -> Release IAudioClient.
                if (audioClient != null)
                {
                    try { audioClient.Stop(); } catch { }
                    try { audioClient.Reset(); } catch { }
                }
                if (captureClient != null) SafeReleaseCom(ref captureClient);
                if (audioClient != null) SafeReleaseCom(ref audioClient);
                sampleReadyEvent?.Dispose();
                if (waveFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(waveFormatPtr);
                if (propVariantPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(propVariantPtr);
                if (paramsPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(paramsPtr);
            }
        }

        private static void SafeReleaseCom<T>(ref T comObj) where T : class
        {
            if (comObj == null) return;
            try
            {
                if (Marshal.IsComObject(comObj))
                    Marshal.ReleaseComObject(comObj);
            }
            catch { }
            comObj = null;
        }

        // ── Win32 / COM Interop Declarations ──────────────────────────────────

        [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            ref Guid riid,
            IntPtr activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IActivateAudioInterfaceAsyncOperation activationOperation);

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioClientProcessLoopbackParams
        {
            public uint TargetProcessId;
            public int ProcessLoopbackMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioClientActivationParams
        {
            public int ActivationType;
            public AudioClientProcessLoopbackParams ProcessLoopbackParams;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariantBlob
        {
            public ushort Vt;
            public ushort Reserved1;
            public ushort Reserved2;
            public ushort Reserved3;
            public uint BlobSize;
            public IntPtr BlobData;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormatEx
        {
            public ushort FormatTag;
            public ushort Channels;
            public uint SamplesPerSec;
            public uint AvgBytesPerSec;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort ExtraSize;
        }

        [ComImport]
        [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceAsyncOperation
        {
            [PreserveSig]
            int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
        }

        [ComImport]
        [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceCompletionHandler
        {
            [PreserveSig]
            int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
        }

        [ComImport]
        [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint numBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport]
        [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint dwFlags, out ulong pu64DevicePosition, out ulong pu64QpcPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
        }

        [ComVisible(true)]
        private sealed class ActivationCompletionHandler : IActivateAudioInterfaceCompletionHandler
        {
            private readonly ManualResetEventSlim _done = new(false);
            public int ActivateHr { get; private set; } = unchecked((int)0x80004005);
            public IAudioClient AudioClient { get; private set; }

            public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
            {
                try
                {
                    if (activateOperation != null)
                    {
                        int hr = activateOperation.GetActivateResult(out int activateHr, out object iface);
                        ActivateHr = hr < 0 ? hr : activateHr;
                        if (ActivateHr >= 0 && iface is IAudioClient client)
                            AudioClient = client;
                        else if (iface != null && Marshal.IsComObject(iface))
                            Marshal.ReleaseComObject(iface);

                        // Release the async operation reference passed to the callback immediately.
                        if (Marshal.IsComObject(activateOperation))
                            Marshal.ReleaseComObject(activateOperation);
                    }
                }
                catch (Exception ex)
                {
                    ActivateHr = ex.HResult;
                }
                finally
                {
                    _done.Set();
                }
                return 0;
            }

            public bool Wait(int timeoutMs, ManualResetEventSlim cancel)
            {
                int signaled = WaitHandle.WaitAny(new[] { cancel.WaitHandle, _done.WaitHandle }, timeoutMs);
                return signaled == 1;
            }
        }
    }
}
