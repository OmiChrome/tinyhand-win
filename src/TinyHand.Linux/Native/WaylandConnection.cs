using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyHand.Native;

/// <summary>One request argument. Object ids and unsigned values go in as uint.</summary>
internal readonly struct WlArg
{
    public readonly uint Value;
    public readonly string? Text;
    public readonly bool IsFd;

    private WlArg(uint value, string? text, bool fd) => (Value, Text, IsFd) = (value, text, fd);
    public static implicit operator WlArg(uint v) => new(v, null, false);
    public static implicit operator WlArg(int v) => new((uint)v, null, false);
    public static implicit operator WlArg(string s) => new(0, s, false);
    public static WlArg Fd(int fd) => new((uint)fd, null, true);
}

/// <summary>Reads the arguments of one event.</summary>
internal ref struct WlReader(ReadOnlySpan<byte> data, Queue<int> fds)
{
    private ReadOnlySpan<byte> data = data;

    public uint U()
    {
        uint v = MemoryMarshal.Read<uint>(data);
        data = data[4..];
        return v;
    }

    public int I() => (int)U();

    /// <summary>24.8 fixed point.</summary>
    public double F() => I() / 256.0;

    public int Fd() => fds.Count > 0 ? fds.Dequeue() : -1;

    public string S()
    {
        int n = (int)U();
        if (n == 0)
        {
            return "";
        }
        var s = Encoding.UTF8.GetString(data[..(n - 1)]);
        data = data[(n + 3 & ~3)..];
        return s;
    }
}

internal delegate void WlHandler(int opcode, WlReader args);

/// <summary>
/// A small Wayland client speaking the wire protocol directly, so TinyHand needs no generated
/// bindings and no libwayland. Single threaded: everything happens on the overlay thread.
/// </summary>
internal sealed class WaylandConnection : IDisposable
{
    public const uint Display = 1;

    private readonly Socket socket;
    private readonly int fd;
    private readonly Dictionary<uint, WlHandler?> objects = new();
    private readonly Stack<uint> freeIds = new();
    private uint nextId = 2;
    private readonly List<byte> output = new();
    private readonly List<int> outputFds = new();
    private byte[] input = new byte[64 * 1024];
    private int inputLength;
    private readonly Queue<int> inputFds = new();

    public int FileDescriptor => fd;
    public bool Broken { get; private set; }

    public WaylandConnection()
    {
        var name = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } d ? d : "wayland-0";
        var path = Path.IsPathRooted(name)
            ? name
            : Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/run/user/0", name);
        socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(path));
        fd = (int)socket.SafeHandle.DangerousGetHandle();
        objects[Display] = OnDisplay;
    }

    public uint NewId(WlHandler? handler = null)
    {
        uint id = freeIds.Count > 0 ? freeIds.Pop() : nextId++;
        objects[id] = handler;
        return id;
    }

    /// <summary>The object was destroyed: ignore its late events. The id is reused once the server agrees.</summary>
    public void Forget(uint id)
    {
        if (objects.ContainsKey(id))
        {
            objects[id] = null;
        }
    }

    public void Send(uint target, int opcode, params ReadOnlySpan<WlArg> args)
    {
        int start = output.Count;
        Put(target);
        Put(0);
        foreach (var a in args)
        {
            if (a.IsFd)
            {
                outputFds.Add((int)a.Value);
            }
            else if (a.Text != null)
            {
                var bytes = Encoding.UTF8.GetBytes(a.Text);
                Put((uint)bytes.Length + 1);
                output.AddRange(bytes);
                output.Add(0);
                while ((output.Count & 3) != 0)
                {
                    output.Add(0);
                }
            }
            else
            {
                Put(a.Value);
            }
        }
        uint header = (uint)(output.Count - start) << 16 | (uint)opcode;
        MemoryMarshal.Write(CollectionsMarshal.AsSpan(output)[(start + 4)..], in header);
    }

    private void Put(uint v)
    {
        Span<byte> b = stackalloc byte[4];
        MemoryMarshal.Write(b, in v);
        output.AddRange(b);
    }

    public void Flush()
    {
        var data = CollectionsMarshal.AsSpan(output);
        var fds = CollectionsMarshal.AsSpan(outputFds);
        while (data.Length > 0 && !Broken)
        {
            nint n = Libc.Send(fd, data, fds);
            if (n < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == Libc.EINTR)
                {
                    continue;
                }
                if (error == Libc.EAGAIN)
                {
                    socket.Poll(100_000, SelectMode.SelectWrite);
                    continue;
                }
                Dispatch(); // the compositor says why before it hangs up
                Fail($"write failed (errno {error})");
                break;
            }
            data = data[(int)n..];
            fds = default;
        }
        output.Clear();
        outputFds.Clear();
    }

    /// <summary>Read and handle everything that has arrived.</summary>
    public void Dispatch()
    {
        while (!Broken)
        {
            if (inputLength == input.Length)
            {
                Array.Resize(ref input, input.Length * 2);
            }
            nint n = Libc.Receive(fd, input.AsSpan(inputLength), inputFds);
            if (n == 0)
            {
                Fail("the compositor closed the connection");
                return;
            }
            if (n < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == Libc.EINTR)
                {
                    continue;
                }
                if (error != Libc.EAGAIN)
                {
                    Fail($"read failed (errno {error})");
                }
                return;
            }
            inputLength += (int)n;
            int at = 0;
            while (inputLength - at >= 8)
            {
                uint id = MemoryMarshal.Read<uint>(input.AsSpan(at));
                uint head = MemoryMarshal.Read<uint>(input.AsSpan(at + 4));
                int size = (int)(head >> 16);
                if (inputLength - at < size)
                {
                    break;
                }
                if (objects.TryGetValue(id, out var handler) && handler != null)
                {
                    handler((int)(head & 0xFFFF), new WlReader(input.AsSpan(at + 8, size - 8), inputFds));
                }
                at += size;
            }
            input.AsSpan(at, inputLength - at).CopyTo(input);
            inputLength -= at;
        }
    }

    /// <summary>Send everything and wait until the compositor has answered it.</summary>
    public void Roundtrip()
    {
        bool done = false;
        Sync(() => done = true);
        Flush();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!done && !Broken && DateTime.UtcNow < until)
        {
            socket.Poll(200_000, SelectMode.SelectRead);
            Dispatch();
        }
    }

    public void Sync(Action done) => Send(Display, 0, NewId((_, _) => done()));

    private void OnDisplay(int opcode, WlReader a)
    {
        if (opcode == 0)
        {
            uint obj = a.U();
            uint code = a.U();
            Fail($"protocol error on object {obj}, code {code}: {a.S()}");
        }
        else if (opcode == 1)
        {
            uint id = a.U();
            objects.Remove(id);
            freeIds.Push(id);
        }
    }

    private void Fail(string why)
    {
        if (!Broken)
        {
            Broken = true;
            Log.Write($"wayland: {why}");
        }
    }

    public void Dispose()
    {
        Broken = true;
        socket.Dispose();
    }
}
