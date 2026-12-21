using System.Runtime.InteropServices;
using Lector.Integration.Support;

namespace Lector.Integration.Windows;

/// <summary>Formato de mezcla del endpoint capturado y resultado de la captura loopback.</summary>
internal sealed record LoopbackCaptureResult(
    float[] MonoSamples,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    string FormatDescription,
    long ReceivedFrames,
    long SilentFrames,
    long MissingFrames,
    int Packets,
    int DiscontinuityPackets,
    int PositionResets,
    bool Truncated)
{
    /// <summary>Duración de la línea de tiempo reconstruida (incluye huecos rellenados con silencio).</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(MonoSamples.Length / (double)SampleRate);

    /// <summary>Duración de los fotogramas realmente entregados por el motor de audio.</summary>
    public TimeSpan ReceivedDuration => TimeSpan.FromSeconds(ReceivedFrames / (double)SampleRate);
}

/// <summary>
/// Captura loopback WASAPI (<c>AUDCLNT_STREAMFLAGS_LOOPBACK</c>) del endpoint de
/// reproducción por defecto, en modo compartido y con el formato de mezcla del
/// sistema. Es infraestructura de pruebas de integración de Windows (clase D/E):
/// no forma parte de la aplicación. Permite comprobar de forma objetiva que el
/// audio reproducido por las implementaciones reales llega al dispositivo de
/// salida. No evalúa calidad perceptual.
///
/// Los paquetes marcados como discontinuos por el motor o con saltos en
/// <c>devicePosition</c> se registran en el resultado y los fotogramas ausentes se
/// rellenan con silencio (hasta 3 s por hueco) para no ocultar interrupciones.
/// Requiere un endpoint de salida activo; si no existe, <see cref="Start"/> falla.
/// </summary>
internal sealed class WasapiLoopbackCapture : IDisposable
{
    private const int ClsCtxAll = 23;
    private const int ShareModeShared = 0;
    private const int FlagLoopback = 0x00020000;
    private const uint BufferFlagDataDiscontinuity = 0x1;
    private const uint BufferFlagSilent = 0x2;
    private const int MaxGapFillSeconds = 3;
    private const long MaxRawBytes = 64L * 1024 * 1024;

    private static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly MemoryStream _raw = new();
    private readonly byte[] _silenceChunk = new byte[64 * 1024];

    private Exception? _startFailure;
    private Exception? _captureFailure;
    private int _started;
    private int _stopRequested;
    private int _disposed;
    private int _sampleRate;
    private int _channels;
    private int _bitsPerSample;
    private int _blockAlign;
    private int _formatTag;
    private string _formatDescription = "desconocido";
    private long _receivedFrames;
    private long _silentFrames;
    private long _missingFrames;
    private int _packets;
    private int _discontinuityPackets;
    private int _positionResets;
    private bool _truncated;

    public WasapiLoopbackCapture()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "wasapi-loopback-capture"
        };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public int SampleRate => _sampleRate;
    public int Channels => _channels;
    public int BitsPerSample => _bitsPerSample;

    /// <summary>Inicia la captura y espera a que el cliente WASAPI esté inicializado.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("La captura loopback ya fue iniciada.");
        _thread.Start();
        if (!_ready.Task.Wait(StartTimeout))
            throw new TimeoutException($"La captura loopback no arrancó en {StartTimeout.TotalSeconds:F0} s.");
        if (_startFailure is not null)
            throw new InvalidOperationException("No se pudo iniciar la captura loopback: " + _startFailure.Message,
                _startFailure);
    }

    /// <summary>Detiene la captura, espera al hilo y devuelve las muestras y métricas obtenidas.</summary>
    public LoopbackCaptureResult Stop()
    {
        if (Volatile.Read(ref _started) == 0)
            throw new InvalidOperationException("La captura loopback no fue iniciada.");
        Volatile.Write(ref _stopRequested, 1);
        _stopSignal.Set();
        if (_thread.IsAlive && !_thread.Join(StopTimeout))
            throw new TimeoutException($"La captura loopback no terminó en {StopTimeout.TotalSeconds:F0} s.");
        if (_captureFailure is not null)
            throw new InvalidOperationException("La captura loopback falló: " + _captureFailure.Message, _captureFailure);

        var raw = _raw.ToArray();
        var mono = ToMono(raw, _formatTag, _bitsPerSample, _channels, _blockAlign);
        return new LoopbackCaptureResult(
            mono,
            _sampleRate,
            _channels,
            _bitsPerSample,
            _formatDescription,
            _receivedFrames,
            _silentFrames,
            _missingFrames,
            _packets,
            _discontinuityPackets,
            _positionResets,
            _truncated);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Volatile.Write(ref _stopRequested, 1);
        _stopSignal.Set();
        try
        {
            if (Volatile.Read(ref _started) != 0 && _thread.IsAlive)
                _thread.Join(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // Dispose nunca propaga: la liberación se registra en Stop().
        }

        _stopSignal.Dispose();
        _raw.Dispose();
    }

    private void Run()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? capture = null;
        IntPtr formatPtr = IntPtr.Zero;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidEnumerator)
                ?? throw new InvalidOperationException("No se pudo resolver el CLSID del enumerador de audio.");
            enumerator = (IMMDeviceEnumerator)(Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("No se pudo crear el enumerador de audio."));
            Check(enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device),
                "GetDefaultAudioEndpoint");
            var clientIid = IidAudioClient;
            Check(device.Activate(ref clientIid, ClsCtxAll, IntPtr.Zero, out var clientObject),
                "Activate(IAudioClient)");
            audioClient = (IAudioClient)(clientObject
                ?? throw new InvalidOperationException("Activate devolvió un cliente nulo."));
            Check(audioClient.GetMixFormat(out formatPtr), "GetMixFormat");
            ReadFormat(formatPtr);
            if (!IsSupportedFormat(_formatTag, _bitsPerSample))
                throw new NotSupportedException($"Formato de mezcla no soportado: {_formatDescription}.");

            Check(audioClient.Initialize(ShareModeShared, FlagLoopback, 0, 0, formatPtr, IntPtr.Zero),
                "Initialize(loopback)");
            var captureIid = IidAudioCaptureClient;
            Check(audioClient.GetService(ref captureIid, out var captureObject), "GetService(IAudioCaptureClient)");
            capture = (IAudioCaptureClient)(captureObject
                ?? throw new InvalidOperationException("GetService devolvió un cliente nulo."));
            Check(audioClient.Start(), "Start");
            _ready.TrySetResult();

            var buffer = new byte[64 * 1024];
            var hasPosition = false;
            ulong expectedPosition = 0;
            var maxGapFillFrames = (ulong)Math.Max(1, _sampleRate * MaxGapFillSeconds);

            while (Volatile.Read(ref _stopRequested) == 0 && !_truncated)
            {
                var gotAny = Drain(capture, ref buffer, ref hasPosition, ref expectedPosition, maxGapFillFrames);
                if (!gotAny)
                    _stopSignal.Wait(2);
            }

            // Último drenado: recoge los paquetes ya disponibles al pedir la parada.
            while (!_truncated && Drain(capture, ref buffer, ref hasPosition, ref expectedPosition, maxGapFillFrames))
            {
            }

            audioClient.Stop();
        }
        catch (Exception ex)
        {
            if (!_ready.Task.IsCompleted)
            {
                _startFailure = ex;
                _ready.TrySetResult();
            }
            else
            {
                _captureFailure = ex;
            }
        }
        finally
        {
            if (formatPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(formatPtr);
            if (capture is not null)
                Marshal.ReleaseComObject(capture);
            if (audioClient is not null)
                Marshal.ReleaseComObject(audioClient);
            if (device is not null)
                Marshal.ReleaseComObject(device);
            if (enumerator is not null)
                Marshal.ReleaseComObject(enumerator);
        }
    }

    private bool Drain(IAudioCaptureClient capture, ref byte[] buffer, ref bool hasPosition,
        ref ulong expectedPosition, ulong maxGapFillFrames)
    {
        var gotAny = false;
        while (!_truncated)
        {
            Check(capture.GetNextPacketSize(out var nextFrames), "GetNextPacketSize");
            if (nextFrames == 0)
                break;
            Check(capture.GetBuffer(out var data, out var frames, out var flags, out var devicePosition, out _),
                "GetBuffer");
            gotAny = true;
            _packets++;

            // Hueco en la línea de tiempo del endpoint: se contabiliza y se
            // representa con silencio para no concatenar audio de forma engañosa.
            if (hasPosition)
            {
                if (devicePosition > expectedPosition)
                {
                    var gap = devicePosition - expectedPosition;
                    _missingFrames += (long)gap;
                    var fill = Math.Min(gap, maxGapFillFrames);
                    WriteSilence((long)fill * _blockAlign);
                }
                else if (devicePosition < expectedPosition)
                {
                    _positionResets++;
                }
            }

            hasPosition = true;
            expectedPosition = devicePosition + frames;

            var bytes = checked((int)frames * _blockAlign);
            if ((flags & BufferFlagSilent) != 0 || data == IntPtr.Zero)
            {
                _silentFrames += frames;
                _receivedFrames += frames;
                WriteSilence(bytes);
            }
            else
            {
                if ((flags & BufferFlagDataDiscontinuity) != 0)
                    _discontinuityPackets++;
                if (bytes > buffer.Length)
                    buffer = new byte[bytes];
                Marshal.Copy(data, buffer, 0, bytes);
                if (_raw.Length + bytes > MaxRawBytes)
                {
                    _truncated = true;
                }
                else
                {
                    _raw.Write(buffer, 0, bytes);
                    _receivedFrames += frames;
                }
            }

            Check(capture.ReleaseBuffer(frames), "ReleaseBuffer");
        }

        if (_raw.Length >= MaxRawBytes)
            _truncated = true;
        return gotAny;
    }

    private void WriteSilence(long bytes)
    {
        while (bytes > 0 && !_truncated)
        {
            var count = (int)Math.Min(bytes, _silenceChunk.Length);
            if (_raw.Length + count > MaxRawBytes)
            {
                _truncated = true;
                return;
            }

            _raw.Write(_silenceChunk, 0, count);
            bytes -= count;
        }
    }

    private void ReadFormat(IntPtr formatPtr)
    {
        var tag = Marshal.ReadInt16(formatPtr, 0);
        var channels = Marshal.ReadInt16(formatPtr, 2);
        var sampleRate = Marshal.ReadInt32(formatPtr, 4);
        var blockAlign = Marshal.ReadInt16(formatPtr, 12);
        var bits = Marshal.ReadInt16(formatPtr, 14);
        var resolvedTag = tag & 0xFFFF;
        if (resolvedTag == 0xFFFE)
        {
            var extraSize = Marshal.ReadInt16(formatPtr, 16);
            if (extraSize >= 22)
                resolvedTag = (ushort)Marshal.ReadInt16(formatPtr, 24);
        }

        if (channels <= 0 || sampleRate <= 0 || blockAlign <= 0 || bits <= 0)
            throw new InvalidOperationException(
                $"Formato de mezcla inválido: tag=0x{resolvedTag:X} ch={channels} rate={sampleRate} bits={bits} align={blockAlign}.");
        _formatTag = resolvedTag;
        _channels = channels;
        _sampleRate = sampleRate;
        _bitsPerSample = bits;
        _blockAlign = blockAlign;
        _formatDescription = $"tag=0x{resolvedTag:X} ch={channels} rate={sampleRate} bits={bits} blockAlign={blockAlign}";
    }

    private static bool IsSupportedFormat(int tag, int bits) =>
        (tag == 3 && bits == 32) || (tag == 1 && bits is 16 or 24 or 32);

    private static float[] ToMono(byte[] raw, int formatTag, int bits, int channels, int blockAlign)
    {
        var frames = raw.Length / blockAlign;
        if (formatTag == 3)
            return PcmCapture.FromFloat32Interleaved(raw, channels);

        var mono = new float[frames];
        for (var frame = 0; frame < frames; frame++)
        {
            double sum = 0;
            var frameOffset = frame * blockAlign;
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = frameOffset + channel * (bits / 8);
                double value = 0;
                if (bits == 16)
                    value = BitConverter.ToInt16(raw, offset) / 32768.0;
                else if (bits == 24)
                {
                    var sample = raw[offset] | (raw[offset + 1] << 8) | (raw[offset + 2] << 16);
                    if ((sample & 0x800000) != 0)
                        sample |= unchecked((int)0xFF000000);
                    value = sample / 8388608.0;
                }
                else if (bits == 32)
                    value = BitConverter.ToInt32(raw, offset) / 2147483648.0;

                sum += value;
            }

            mono[frame] = (float)(sum / channels);
        }

        return mono;
    }

    private static void Check(int hr, string operation)
    {
        if (hr < 0)
            throw new COMException($"{operation} falló: 0x{hr:X8}", hr);
    }

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    private enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? instance);

        [PreserveSig]
        int OpenPropertyStore(int stgmAccess, out IntPtr properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out int state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity,
            IntPtr format, IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint bufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint numFramesPadding);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr deviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out IntPtr data, out uint numFrames, out uint flags,
            out ulong devicePosition, out ulong qpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesRead);

        [PreserveSig]
        int GetNextPacketSize(out uint numFramesInNextPacket);
    }
}
