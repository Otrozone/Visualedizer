using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wasapi.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Visualedizer.WinForms;

internal sealed class ProcessLoopbackCapture : IWaveIn
{
    private readonly CancellationTokenSource stop = new();
    private Thread? worker;
    private bool disposed;

    public WaveFormat WaveFormat { get; } = new(44100, 16, 2);
    WaveFormat IWaveIn.WaveFormat
    {
        get => WaveFormat;
        set => throw new NotSupportedException("Process loopback uses a fixed audio format.");
    }

    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void StartRecording()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (worker is not null) throw new InvalidOperationException("Capture has already started.");
        var thread = new Thread(Capture) { IsBackground = true, Name = "Studio process loopback" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        worker = thread;
    }

    public void StopRecording() => stop.Cancel();

    private void Capture()
    {
        Exception? error = null;
        try
        {
            using var samplesReady = new AutoResetEvent(false);
            using var client = Activate(stop.Token);
            client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm,
                0, 0, WaveFormat, Guid.Empty);
            var capture = client.AudioCaptureClient;
            client.SetEventHandle(samplesReady.SafeWaitHandle.DangerousGetHandle());
            byte[] buffer = new byte[client.BufferSize * WaveFormat.BlockAlign];
            WaitHandle[] signals = [stop.Token.WaitHandle, samplesReady];
            client.Start();
            try
            {
                while (WaitHandle.WaitAny(signals) == 1)
                {
                    while (!stop.IsCancellationRequested && capture.GetNextPacketSize() > 0)
                    {
                        var data = capture.GetBuffer(out int frames, out var flags);
                        int bytes = frames * WaveFormat.BlockAlign;
                        try
                        {
                            if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(buffer, 0, bytes);
                            else Marshal.Copy(data, buffer, 0, bytes);
                        }
                        finally { capture.ReleaseBuffer(frames); }
                        DataAvailable?.Invoke(this, new WaveInEventArgs(buffer, bytes));
                    }
                }
            }
            finally { client.Stop(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        RecordingStopped?.Invoke(this, new StoppedEventArgs(error));
    }

    private static AudioClient Activate(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Exclude Studio's process tree to capture other apps across playback endpoints.
        var handler = new ActivationHandler(new ActivationParameters
        {
            Type = 1, // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
            ProcessId = (uint)Environment.ProcessId,
            Mode = 1 // PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE
        });
        var iid = typeof(IAudioClient).GUID;
        IActivateAudioInterfaceAsyncOperation operation;
        try
        {
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(
                @"VAD\Process_Loopback", in iid, handler.Parameters, handler, out operation));
        }
        catch
        {
            handler.ReleaseParameters();
            throw;
        }
        try
        {
            handler.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation).GetAwaiter().GetResult();
            operation.GetActivateResult(out int result, out object audioInterface);
            Marshal.ThrowExceptionForHR(result);
            return new AudioClient((IAudioClient)audioInterface);
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopRecording();
        worker?.Join();
        stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParameters
    {
        public int Type;
        public uint ProcessId;
        public int Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlobVariant
    {
        public ushort Type;
        private ushort reserved1, reserved2, reserved3;
        public int Size;
        public IntPtr Data;
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private IntPtr parameters;
        public IntPtr Parameters => parameters;
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ActivationHandler(ActivationParameters value)
        {
            // Keep the native parameters alive until Windows completes activation, even if capture is stopped.
            int variantSize = Marshal.SizeOf<BlobVariant>();
            int dataSize = Marshal.SizeOf<ActivationParameters>();
            parameters = Marshal.AllocHGlobal(variantSize + dataSize);
            IntPtr data = parameters + variantSize;
            Marshal.StructureToPtr(value, data, false);
            Marshal.StructureToPtr(new BlobVariant { Type = (ushort)VarEnum.VT_BLOB, Size = dataSize, Data = data }, parameters, false);
        }

        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            ReleaseParameters();
            Completed.TrySetResult();
        }

        public void ReleaseParameters() => Marshal.FreeHGlobal(Interlocked.Exchange(ref parameters, IntPtr.Zero));
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string deviceInterfacePath, in Guid iid, IntPtr parameters,
        IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation operation);
}
