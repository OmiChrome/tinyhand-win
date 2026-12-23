using System.Net.Sockets;
using System.Text;

namespace TinyHand;

/// <summary>
/// Keeps TinyHand to one running copy and lets later launches ("tinyhand toggle") talk to it,
/// through a socket in the user's private runtime folder. One line in, one line out.
/// </summary>
internal sealed class Ipc : IDisposable
{
    private static readonly string Folder =
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } dir && Directory.Exists(dir) ? dir : Paths.LocalData;

    /// <summary>One copy per screen session, so a nested or second session gets its own.</summary>
    private static readonly string Name = "tinyhand-" + new string(
        (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } w ? w : Environment.GetEnvironmentVariable("DISPLAY") ?? "none")
        .Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    private static string SocketPath => Path.Combine(Folder, Name + ".sock");

    private readonly Socket listener;
    private readonly FileStream hold;
    private volatile Func<string, string>? received;
    private readonly ManualResetEventSlim ready = new();

    /// <summary>Handles a command on a background thread and returns the answer to print.</summary>
    public Func<string, string>? Received
    {
        set
        {
            received = value;
            ready.Set();
        }
    }

    private Ipc(Socket listener, FileStream hold)
    {
        this.listener = listener;
        this.hold = hold;
        new Thread(Serve) { IsBackground = true, Name = "TinyHand commands" }.Start();
    }

    /// <summary>Send a command to the running copy. Null when there is none.</summary>
    public static string? Send(string command)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 5000 };
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            socket.Send(Encoding.UTF8.GetBytes(command + "\n"));
            return ReadLine(socket);
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>Null when another copy got there first.</summary>
    public static Ipc? Listen()
    {
        FileStream hold;
        try
        {
            hold = new FileStream(Path.Combine(Folder, Name + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        File.Delete(SocketPath); // left over from a crash: the lock says nobody is using it
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(16);
        return new Ipc(listener, hold);
    }

    private void Serve()
    {
        ready.Wait();
        while (true)
        {
            try
            {
                using var client = listener.Accept();
                client.ReceiveTimeout = 2000;
                var answer = received!(ReadLine(client));
                client.Send(Encoding.UTF8.GetBytes(answer + "\n"));
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
            {
                return;
            }
            catch (Exception e)
            {
                Log.Write($"command failed: {e.Message}");
            }
        }
    }

    private static string ReadLine(Socket socket)
    {
        var buffer = new byte[1024];
        int used = 0;
        while (used < buffer.Length)
        {
            int n = socket.Receive(buffer, used, buffer.Length - used, SocketFlags.None);
            if (n <= 0)
            {
                break;
            }
            used += n;
            if (buffer.AsSpan(0, used).Contains((byte)'\n'))
            {
                break;
            }
        }
        return Encoding.UTF8.GetString(buffer, 0, used).Trim();
    }

    public void Dispose()
    {
        File.Delete(SocketPath);
        listener.Dispose();
        hold.Dispose();
    }
}
