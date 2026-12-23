using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TinyHand;

/// <summary>
/// Plays the short tap sound through the PulseAudio protocol, which PipeWire speaks too. The streams
/// stay open ("warm") while the pointer is on, because opening one takes long enough to hear. Without
/// libpulse it falls back to the player programs that come with PipeWire, PulseAudio or ALSA.
/// </summary>
internal sealed unsafe partial class TapSound : IDisposable
{
    private const int Voices = 4;               // taps in quick succession overlap instead of cutting off
    private static readonly TimeSpan IdleRelease = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<TapSoundChoice, byte[]> Loaded = new();

    private readonly BlockingCollection<Action> work = new();
    private readonly IntPtr[] voices = new IntPtr[Voices];
    private int next;
    private volatile bool held;
    private bool noPulse;
    private volatile int choice;

    public volatile bool Enabled = true;

    public TapSound(TapSoundChoice choice)
    {
        this.choice = (int)choice;
        new Thread(Run) { IsBackground = true, Name = "TinyHand sound" }.Start();
    }

    public TapSoundChoice Choice
    {
        get => (TapSoundChoice)choice;
        set => choice = (int)value;
    }

    /// <summary>Open the audio output now so the first tap plays without delay.</summary>
    public void Warm() => work.Add(Open);

    /// <summary>While held (the pointer is on) the output stays open; released 30 s after letting go.</summary>
    public void Hold(bool value)
    {
        held = value;
        work.Add(value && Enabled ? Open : () => { });
    }

    public void Play()
    {
        if (Enabled)
        {
            var c = Choice;
            work.Add(() => PlayNow(c));
        }
    }

    private void Run()
    {
        while (true)
        {
            try
            {
                if (!work.TryTake(out var job, held ? Timeout.InfiniteTimeSpan : IdleRelease))
                {
                    Close();
                    job = work.Take();
                }
                job();
            }
            catch (InvalidOperationException)
            {
                Close();
                return; // disposed
            }
            catch (Exception e)
            {
                Log.Write($"sound error: {e.Message}");
            }
        }
    }

    private void Open()
    {
        if (noPulse || voices[0] != IntPtr.Zero)
        {
            return;
        }
        // All tap sounds are 44.1 kHz 16-bit mono PCM.
        var format = new SampleSpec { Format = 3 /* s16le */, Rate = 44100, Channels = 1 };
        // Room for a whole tap (they are under 0.15 s) but no more: with a long buffer PulseAudio first runs
        // a second ahead and the first tap is lost. And start playing almost at once instead of filling up
        // first; not 0, or the clock runs on between taps and new sound counts as already missed.
        var buffer = new BufferAttr { MaxLength = uint.MaxValue, TargetLength = 17640, PreBuffer = 512, MinRequest = uint.MaxValue, Fragment = uint.MaxValue };
        try
        {
            for (int i = 0; i < Voices; i++)
            {
                int error;
                voices[i] = pa_simple_new(null, "TinyHand", 1, null, "Tap", &format, null, &buffer, &error);
                if (voices[i] == IntPtr.Zero)
                {
                    Log.Write($"audio output unavailable (error {error})");
                    Close();
                    return;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            noPulse = true;
            Log.Write("libpulse-simple not found; taps play through an external player");
        }
    }

    private void PlayNow(TapSoundChoice c)
    {
        Open();
        if (noPulse)
        {
            PlayWithProgram(c);
            return;
        }
        var voice = voices[next];
        var pcm = Get(c);
        if (voice == IntPtr.Zero || pcm.Length == 0)
        {
            return;
        }
        next = (next + 1) % Voices;
        int error;
        fixed (byte* p = pcm)
        {
            if (pa_simple_write(voice, p, (nuint)pcm.Length, &error) < 0)
            {
                // The sound server was restarted: open again and play this one.
                Log.Write($"tap sound failed (error {error}); reopening");
                Close();
                Open();
                if (voices[0] != IntPtr.Zero)
                {
                    pa_simple_write(voices[0], p, (nuint)pcm.Length, &error);
                }
            }
        }
    }

    private void Close()
    {
        for (int i = 0; i < Voices; i++)
        {
            if (voices[i] != IntPtr.Zero)
            {
                pa_simple_free(voices[i]);
                voices[i] = IntPtr.Zero;
            }
        }
    }

    private static string? player;

    private static void PlayWithProgram(TapSoundChoice c)
    {
        player ??= new[] { "pw-play", "paplay", "aplay" }.FirstOrDefault(Input.Tools.Exists) ?? "";
        if (player.Length == 0 || Paths.Asset(Path.Combine("sounds", c.FileName())) is not { } path)
        {
            return;
        }
        using var _ = Process.Start(new ProcessStartInfo(player, new[] { path }) { RedirectStandardError = true, RedirectStandardOutput = true });
    }

    /// <summary>The PCM samples of a tap WAV (data chunk only). Sound thread only, per instance; loading twice is harmless.</summary>
    private static byte[] Get(TapSoundChoice c)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(c, out var hit))
            {
                return hit;
            }
            var path = Paths.Asset(Path.Combine("sounds", c.FileName()));
            var pcm = path == null ? null : DataChunk(File.ReadAllBytes(path));
            if (pcm == null)
            {
                Log.Write($"sound {c.FileName()} missing or unreadable");
            }
            return Loaded[c] = pcm ?? Array.Empty<byte>();
        }
    }

    private static byte[]? DataChunk(byte[] wav)
    {
        for (int i = 12; i + 8 <= wav.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(wav, i, 4);
            int size = BitConverter.ToInt32(wav, i + 4);
            if (id == "data")
            {
                return wav.AsSpan(i + 8, Math.Min(size, wav.Length - i - 8)).ToArray();
            }
            i += 8 + size + (size & 1);
        }
        return null;
    }

    public void Dispose() => work.CompleteAdding();

    // ---- libpulse-simple ---------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr
    {
        public uint MaxLength, TargetLength, PreBuffer, MinRequest, Fragment;
    }

    private const string Pulse = "libpulse-simple.so.0";

    [LibraryImport(Pulse, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr pa_simple_new(string? server, string name, int direction, string? device, string stream,
        SampleSpec* format, void* map, BufferAttr* attributes, int* error);
    [LibraryImport(Pulse)]
    private static partial int pa_simple_write(IntPtr s, void* data, nuint bytes, int* error);
    [LibraryImport(Pulse)]
    private static partial void pa_simple_free(IntPtr s);
}
