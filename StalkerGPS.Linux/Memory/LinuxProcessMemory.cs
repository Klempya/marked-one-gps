// Marked One GPS — Linux port of Stalker Vodka GPS
// Original project: https://github.com/Razzmatazzz/stalker-gps — © Razzmatazzz, GPL-2.0
// Linux port: implemented by Mistral Large 4 (Mistral AI) — © 2026 the Marked One GPS contributors,
// GNU GPL-2.0 (see LICENSE at the repo root)
// Changes (2026-12-13): ReadProcessMemory/VirtualQueryEx replaced by /proc/<pid>/mem (pread)
// and /proc/<pid>/maps, to read the memory of the game running under Steam/Proton.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace StalkerGPS.Memory;

/// <summary>
/// Read-only access to another process's memory on Linux, via /proc/&lt;pid&gt;/mem (pread).
/// Drop-in replacement for the Windows ReadProcessMemory implementation: S.T.A.L.K.E.R. 2 running
/// under Steam/Proton is still an ordinary Linux process, so its memory can be read the same way.
/// The module base and sections come from /proc/&lt;pid&gt;/maps and the PE header mapped at that
/// base (the game is a Windows PE even under Wine); the writable regions come from the "rw" lines
/// of /proc/&lt;pid&gt;/maps, which is the equivalent of VirtualQueryEx's committed + writable filter.
/// </summary>
/// <remarks>
/// Reading another process's memory needs ptrace access. With the common
/// kernel.yama.ptrace_scope=1, only a process's own children can be read, so reading the game
/// (which is not started by this app) requires either ptrace_scope=0
/// (sudo sysctl -w kernel.yama.ptrace_scope=0) or running this app as root (sudo).
/// </remarks>
public sealed partial class ProcessMemory : IDisposable
{
    private const int O_RDONLY = 0x0;
    private const int O_CLOEXEC = 0x80000;
    private const int EPERM = 1;
    private const int EACCES = 13;

    private int _fd = -1;

    public Process Process { get; }
    public nint ModuleBase { get; }
    public long ModuleSize { get; }

    private ProcessMemory(Process process, int fd, nint moduleBase, long moduleSize)
    {
        Process = process;
        _fd = fd;
        ModuleBase = moduleBase;
        ModuleSize = moduleSize;
    }

    /// <summary>Whether <paramref name="address"/> is inside the game's own module (its code and static data).</summary>
    public bool IsInModule(long address) => address >= ModuleBase && address < ModuleBase + ModuleSize;

    /// <summary>Opens the first running process matching one of <paramref name="processNames"/> (without ".exe").</summary>
    public static ProcessMemory? TryOpen(IEnumerable<string> processNames, out string? error)
    {
        error = null;
        var wanted = processNames
            .Select(n => n.Trim())
            .Where(n => n.Length > 0)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n : n + ".exe")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string? lastError = null;
        foreach (int pid in CandidatePids())
        {
            string? exeName = ReadExePath(pid) is { } exePath ? FileName(exePath) : null;
            var args = ReadCmdline(pid);
            string? comm = ReadComm(pid);

            // Match on the executable's file name, on any command-line argument's file name, or
            // on the comm (truncated to 15 chars). Under Proton, /proc/pid/exe is the wine
            // preloader and the command line holds Windows paths ("S:\...\Stalker2-...exe"),
            // so file names are extracted after either separator.
            bool match = (exeName is not null && wanted.Contains(exeName))
                || (args is not null && args.Any(a => wanted.Contains(FileName(a))))
                || (comm is not null && (wanted.Contains(comm) || wanted.Contains(comm + ".exe")));
            if (!match)
                continue;

            int fd = open($"/proc/{pid}/mem", O_RDONLY | O_CLOEXEC);
            if (fd < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                lastError = errno is EPERM or EACCES
                    ? $"Cannot open /proc/{pid}/mem (permission denied). Reading the game's memory needs ptrace access: "
                      + "run 'sudo sysctl -w kernel.yama.ptrace_scope=0' once, or start this app with sudo."
                    : $"Cannot open /proc/{pid}/mem (errno {errno}).";
                continue;
            }

            Process process;
            try
            {
                process = Process.GetProcessById(pid);
            }
            catch
            {
                close(fd);
                lastError = $"Process {pid} exited.";
                continue;
            }

            if (!TryGetModule(fd, pid, wanted, out var moduleBase, out var moduleSize))
            {
                close(fd);
                process.Dispose();
                lastError = $"Could not find the game's module in /proc/{pid}/maps.";
                continue;
            }

            return new ProcessMemory(process, fd, moduleBase, moduleSize);
        }

        error = lastError ?? "Game process not found.";
        return null;
    }

    public bool HasExited
    {
        get
        {
            try
            {
                string stat = File.ReadAllText($"/proc/{Process.Id}/stat");
                // The state letter follows the comm field, which is wrapped in parentheses and
                // may itself contain spaces; the last ')' ends it.
                int closeParen = stat.LastIndexOf(')');
                return closeParen < 0 || stat[closeParen + 2] == 'Z';
            }
            catch
            {
                return true;
            }
        }
    }

    public bool TryRead(nint address, byte[] buffer)
    {
        if (_fd < 0)
            return false;
        return pread(_fd, buffer, (nuint)buffer.Length, (long)address) == buffer.Length;
    }

    public unsafe bool TryRead(nint address, Span<byte> buffer)
    {
        if (_fd < 0)
            return false;
        fixed (byte* p = buffer)
            return pread(_fd, p, (nuint)buffer.Length, (long)address) == buffer.Length;
    }

    /// <summary>Reads <paramref name="size"/> bytes, or returns null if any part is unreadable.</summary>
    public byte[]? ReadBytes(nint address, int size)
    {
        var buffer = new byte[size];
        return TryRead(address, buffer) ? buffer : null;
    }

    public long ReadInt64(nint address) => ReadBytes(address, 8) is { } b ? BitConverter.ToInt64(b) : 0;

    public int ReadInt32(nint address) => ReadBytes(address, 4) is { } b ? BitConverter.ToInt32(b) : 0;

    public nint ReadPointer(nint address) => (nint)ReadInt64(address);

    public bool TryReadPointer(nint address, out nint value)
    {
        value = ReadPointer(address);
        return value != 0;
    }

    /// <summary>Lists the main module's PE sections (absolute address, size, characteristics).</summary>
    public IReadOnlyList<ModuleSection> GetSections()
    {
        var header = ReadBytes(ModuleBase, 0x1000);
        if (header is null)
            return [];

        int pe = BitConverter.ToInt32(header, 0x3C);
        if (pe <= 0 || pe + 24 + 240 > header.Length || BitConverter.ToUInt32(header, pe) != 0x00004550) // "PE\0\0"
            return [];
        int count = BitConverter.ToUInt16(header, pe + 6);
        int first = pe + 24 + BitConverter.ToUInt16(header, pe + 20);
        var sections = new List<ModuleSection>(count);
        for (int i = 0; i < count && first + i * 40 + 40 <= header.Length; i++)
        {
            int o = first + i * 40;
            sections.Add(new ModuleSection(
                Encoding.ASCII.GetString(header, o, 8).TrimEnd('\0'),
                ModuleBase + BitConverter.ToInt32(header, o + 12),
                BitConverter.ToInt32(header, o + 8),
                BitConverter.ToUInt32(header, o + 36)));
        }
        return sections;
    }

    /// <summary>Lists the process's writable memory (the heap, where game state lives).</summary>
    public List<MemoryRegion> GetWritableRegions()
    {
        var regions = new List<MemoryRegion>();
        try
        {
            foreach (var line in File.ReadLines($"/proc/{Process.Id}/maps"))
            {
                // "start-end perms offset dev inode [path]"; the path may contain spaces.
                if (!TryParseMapLine(line, out long start, out long end, out string perms, out _))
                    continue;
                if (perms.Length < 2 || perms[1] != 'w' || end <= start)
                    continue;
                regions.Add(new MemoryRegion((nint)start, end - start, (nint)start));
            }
        }
        catch (IOException)
        {
            // The process exited while we were reading its maps.
        }
        return regions;
    }

    /// <summary>
    /// Resolves a Cheat Engine style pointer chain: <c>[[[module + baseOffset] + o0] + o1] ... + oLast</c>.
    /// Returns the final address (the last offset is added, not dereferenced).
    /// </summary>
    public bool TryResolveChain(long baseOffset, IReadOnlyList<long> offsets, out nint address)
    {
        address = 0;
        if (!TryReadPointer(ModuleBase + (nint)baseOffset, out var current))
            return false;

        for (var i = 0; i < offsets.Count - 1; i++)
        {
            if (!TryReadPointer(current + (nint)offsets[i], out current))
                return false;
        }

        address = offsets.Count > 0 ? current + (nint)offsets[^1] : current;
        return true;
    }

    /// <summary>Reads three consecutive doubles (UE5 FVector, which uses doubles).</summary>
    public bool TryReadVector3d(nint address, out (double X, double Y, double Z) vector)
    {
        var buffer = new byte[24];
        if (TryRead(address, buffer))
        {
            vector = (BitConverter.ToDouble(buffer, 0), BitConverter.ToDouble(buffer, 8), BitConverter.ToDouble(buffer, 16));
            return true;
        }
        vector = default;
        return false;
    }

    public void Dispose()
    {
        if (_fd >= 0)
        {
            close(_fd);
            _fd = -1;
        }
        Process.Dispose();
    }

    /// <summary>
    /// The game's module base and size from /proc/&lt;pid&gt;/maps and the PE header mapped at the
    /// base. Under Wine/Proton the PE is mapped from the game's .exe file (whose Unix path appears
    /// in the maps), even though /proc/&lt;pid&gt;/exe is the wine preloader, so the module is found
    /// by the mapped file's name.
    /// </summary>
    private static bool TryGetModule(int fd, int pid, HashSet<string> wanted, out nint moduleBase, out long moduleSize)
    {
        moduleBase = 0;
        moduleSize = 0;

        long minStart = long.MaxValue, maxEnd = 0;
        foreach (var line in File.ReadLines($"/proc/{pid}/maps"))
        {
            if (!TryParseMapLine(line, out long start, out long end, out _, out string path))
                continue;
            string file = path.Trim();
            if (file.EndsWith(" (deleted)", StringComparison.Ordinal))
                file = file[..^10].Trim();
            if (!wanted.Contains(FileName(file)))
                continue;
            minStart = Math.Min(minStart, start);
            maxEnd = Math.Max(maxEnd, end);
        }
        if (minStart == long.MaxValue)
            return false;

        moduleBase = (nint)minStart;
        // The PE header mapped at the base holds SizeOfImage, the same value Windows reports as
        // MainModule.ModuleMemorySize.
        var header = new byte[0x1000];
        bool headerRead = pread(fd, header, (nuint)header.Length, (long)moduleBase) == header.Length;
        if (headerRead && header[0] == 'M' && header[1] == 'Z')
        {
            int pe = BitConverter.ToInt32(header, 0x3C);
            if (pe > 0 && pe + 24 + 60 <= header.Length && BitConverter.ToUInt32(header, pe) == 0x00004550)
            {
                uint sizeOfImage = BitConverter.ToUInt32(header, pe + 24 + 56);
                if (sizeOfImage > 0)
                {
                    moduleSize = sizeOfImage;
                    return true;
                }
            }
        }
        moduleSize = maxEnd - minStart;
        return moduleSize > 0;
    }

    /// <summary>Parses one /proc/&lt;pid&gt;/maps line: "start-end perms offset dev inode [path]".</summary>
    private static bool TryParseMapLine(string line, out long start, out long end, out string perms, out string path)
    {
        start = 0;
        end = 0;
        perms = "";
        path = "";
        int dash = line.IndexOf('-');
        int sp1 = dash < 0 ? -1 : line.IndexOf(' ', dash); // space after the end address
        int sp2 = sp1 < 0 ? -1 : line.IndexOf(' ', sp1 + 1); // space after the permissions
        if (dash <= 0 || sp1 < 0 || sp2 < 0)
            return false;
        if (!long.TryParse(line[..dash], System.Globalization.NumberStyles.HexNumber, null, out start)
            || !long.TryParse(line[(dash + 1)..sp1], System.Globalization.NumberStyles.HexNumber, null, out end))
            return false;
        perms = line[(sp1 + 1)..sp2];
        // Skip offset, dev and inode: three more space-separated fields.
        int rest = sp2 + 1;
        for (int i = 0; i < 3 && rest < line.Length; i++)
        {
            int next = line.IndexOf(' ', rest);
            rest = next < 0 ? line.Length : next + 1;
        }
        path = rest < line.Length ? line[rest..] : "";
        return true;
    }

    private static IEnumerable<int> CandidatePids()
    {
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            var name = Path.GetFileName(dir);
            if (int.TryParse(name, out int pid))
                yield return pid;
        }
    }

    /// <summary>The file name of a path, after either kind of separator (Unix or Windows "S:\...").</summary>
    private static string FileName(string path)
    {
        int i = path.LastIndexOfAny('/', '\\');
        return i >= 0 ? path[(i + 1)..] : path;
    }

    private static string? ReadExePath(int pid)
    {
        try
        {
            return File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: true)?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private static string[]? ReadCmdline(int pid)
    {
        try
        {
            var bytes = File.ReadAllBytes($"/proc/{pid}/cmdline");
            if (bytes.Length == 0)
                return null;
            return Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadComm(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid}/comm").Trim();
        }
        catch
        {
            return null;
        }
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string pathname, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int close(int fd);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint pread(int fd, [Out] byte[] buffer, nuint count, long offset);

    [LibraryImport("libc", SetLastError = true)]
    private static unsafe partial nint pread(int fd, byte* buffer, nuint count, long offset);
}

/// <summary>A block of mapped memory; on Linux each maps line is its own allocation.</summary>
public readonly record struct MemoryRegion(nint Address, long Size, nint AllocationBase);
