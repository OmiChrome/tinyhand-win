using System.Runtime.InteropServices;

namespace TinyHand.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct PollFd
{
    public int fd;
    public short events;
    public short revents;
}

internal static unsafe partial class Libc
{
    public const short POLLIN = 1;
    public const short POLLERR = 8;
    public const short POLLHUP = 16;
    public const int EINTR = 4;
    public const int EAGAIN = 11;
    private const int SOL_SOCKET = 1;
    private const int SCM_RIGHTS = 1;
    private const int MSG_NOSIGNAL = 0x4000;
    private const int MSG_DONTWAIT = 0x40;
    private const int MSG_CMSG_CLOEXEC = 0x40000000;

    [LibraryImport("libc", SetLastError = true)]
    public static partial int poll(PollFd* fds, nuint count, int timeout);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int eventfd(uint initial, int flags);
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint read(int fd, void* buf, nuint count);
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint write(int fd, void* buf, nuint count);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int close(int fd);
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int open(string path, int flags);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int ioctl(int fd, nuint request, void* arg);
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int memfd_create(string name, uint flags);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int ftruncate(int fd, nint length);
    [LibraryImport("libc", SetLastError = true)]
    public static partial void* mmap(void* addr, nuint length, int prot, int flags, int fd, nint offset);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int munmap(void* addr, nuint length);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int shmget(int key, nuint size, int flags);
    [LibraryImport("libc", SetLastError = true)]
    public static partial void* shmat(int id, void* addr, int flags);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int shmdt(void* addr);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int shmctl(int id, int cmd, void* buf);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoVec
    {
        public void* Base;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgHdr
    {
        public void* Name;
        public uint NameLength;
        public IoVec* Iov;
        public nuint IovLength;
        public void* Control;
        public nuint ControlLength;
        public int Flags;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint sendmsg(int fd, MsgHdr* msg, int flags);
    [LibraryImport("libc", SetLastError = true)]
    private static partial nint recvmsg(int fd, MsgHdr* msg, int flags);

    /// <summary>Send bytes, with file descriptors attached to the first one.</summary>
    public static nint Send(int fd, ReadOnlySpan<byte> data, ReadOnlySpan<int> fds)
    {
        byte* control = stackalloc byte[16 + 4 * 28 + 8];
        fixed (byte* p = data)
        {
            var iov = new IoVec { Base = p, Length = (nuint)data.Length };
            var msg = new MsgHdr { Iov = &iov, IovLength = 1 };
            if (fds.Length > 0)
            {
                *(nuint*)control = (nuint)(16 + 4 * fds.Length);
                ((int*)control)[2] = SOL_SOCKET;
                ((int*)control)[3] = SCM_RIGHTS;
                for (int i = 0; i < fds.Length; i++)
                {
                    ((int*)control)[4 + i] = fds[i];
                }
                msg.Control = control;
                msg.ControlLength = (nuint)(16 + (4 * fds.Length + 7 & ~7));
            }
            return sendmsg(fd, &msg, MSG_NOSIGNAL);
        }
    }

    /// <summary>Read whatever has arrived, without blocking. Returns 0 at end of stream, -1 on error.</summary>
    public static nint Receive(int fd, Span<byte> into, Queue<int> fds)
    {
        byte* control = stackalloc byte[256];
        fixed (byte* p = into)
        {
            var iov = new IoVec { Base = p, Length = (nuint)into.Length };
            var msg = new MsgHdr { Iov = &iov, IovLength = 1, Control = control, ControlLength = 256 };
            nint n = recvmsg(fd, &msg, MSG_DONTWAIT | MSG_CMSG_CLOEXEC);
            if (n > 0)
            {
                nuint at = 0;
                while (at + 16 <= msg.ControlLength)
                {
                    nuint len = *(nuint*)(control + at);
                    if (len < 16)
                    {
                        break;
                    }
                    if (((int*)(control + at))[2] == SOL_SOCKET && ((int*)(control + at))[3] == SCM_RIGHTS)
                    {
                        for (nuint o = 16; o + 4 <= len; o += 4)
                        {
                            fds.Enqueue(*(int*)(control + at + o));
                        }
                    }
                    at += len + 7 & ~(nuint)7;
                }
            }
            return n;
        }
    }
}
