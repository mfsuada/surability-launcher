using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SurabilityLauncher.Core.Platform;

/// <summary>
/// Starts a Unity game with Unity Doorstop loaded from the profile instead of relying on the game folder's
/// <c>winhttp.dll</c> proxy being picked up by the DLL search order (which newer Windows builds can bypass by
/// resolving <c>WINHTTP.dll</c> from System32).
///
/// The game is created suspended, its main thread is parked on the exe entry point (all static imports such as
/// UnityPlayer.dll are mapped, Mono is not initialised yet), Doorstop is loaded with <c>LoadLibraryW</c> in a remote
/// thread, and the entry point is restored. Doorstop then hooks UnityPlayer's GetProcAddress as usual.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsDoorstopInjector
{
    public sealed record Result(int ProcessId, bool Injected, string Detail);

    public static Result Start(string exePath, IReadOnlyList<string> args, string workingDir,
        IReadOnlyDictionary<string, string> extraEnv, string doorstopDll, TimeSpan timeout)
    {
        if (!File.Exists(doorstopDll)) throw new FileNotFoundException("Doorstop (winhttp.dll) tidak ada di profil.", doorstopDll);

        var cmdLine = new StringBuilder(Quote(exePath));
        foreach (var a in args) cmdLine.Append(' ').Append(Quote(a));
        var env = BuildEnvironmentBlock(extraEnv);

        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        if (!CreateProcessW(exePath, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT, env, workingDir, ref si, out var pi))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess valheim.exe gagal");

        var resumed = false;
        try
        {
            var entry = GetEntryPoint(pi.hProcess);
            var original = new byte[2];
            ReadMem(pi.hProcess, entry, original);
            Protect(pi.hProcess, entry, PAGE_EXECUTE_READWRITE, out var oldProtect);
            WriteMem(pi.hProcess, entry, new byte[] { 0xEB, 0xFE }); // jmp $ — park the thread at the entry point
            FlushInstructionCache(pi.hProcess, entry, (UIntPtr)2);

            ResumeThread(pi.hThread);
            if (!WaitForRip(pi.hThread, entry, timeout))
            {
                // Couldn't catch the entry point: undo the patch and let the game run unmodded rather than hang it.
                RestoreEntry(pi, entry, original, oldProtect);
                resumed = true;
                return new Result(pi.dwProcessId, false, "Entry point tidak tercapai dalam batas waktu.");
            }

            var detail = LoadLibraryRemote(pi.hProcess, doorstopDll, timeout);
            RestoreEntry(pi, entry, original, oldProtect);
            resumed = true;
            return new Result(pi.dwProcessId, detail == null, detail ?? "Doorstop dimuat dari profil.");
        }
        catch
        {
            if (!resumed)
            {
                TerminateProcess(pi.hProcess, 1);
            }
            throw;
        }
        finally
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
    }

    private static void RestoreEntry(PROCESS_INFORMATION pi, IntPtr entry, byte[] original, uint oldProtect)
    {
        WriteMem(pi.hProcess, entry, original);
        Protect(pi.hProcess, entry, oldProtect, out _);
        FlushInstructionCache(pi.hProcess, entry, (UIntPtr)2);
        // The thread is suspended once by WaitForRip; resume it (and any leftover suspend count) so the game continues.
        while (ResumeThread(pi.hThread) > 1) { }
    }

    /// <summary>Waits until the main thread spins on the entry point; leaves it suspended when it returns true.</summary>
    private static bool WaitForRip(IntPtr thread, IntPtr entry, TimeSpan timeout)
    {
        var raw = Marshal.AllocHGlobal(ContextSize + 16);
        try
        {
            var ctx = new IntPtr((raw.ToInt64() + 15) & ~15L); // CONTEXT must be 16-byte aligned
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(15);
                if (SuspendThread(thread) == uint.MaxValue) return false;
                for (var i = 0; i < ContextSize; i++) Marshal.WriteByte(ctx, i, 0);
                Marshal.WriteInt32(ctx, ContextFlagsOffset, CONTEXT_CONTROL);
                if (GetThreadContext(thread, ctx) && Marshal.ReadInt64(ctx, RipOffset) == entry.ToInt64()) return true;
                ResumeThread(thread);
            }
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(raw);
        }
    }

    /// <summary>Returns null on success, otherwise a reason.</summary>
    private static string? LoadLibraryRemote(IntPtr process, string dllPath, TimeSpan timeout)
    {
        var bytes = Encoding.Unicode.GetBytes(dllPath + "\0");
        var remote = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)bytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (remote == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualAllocEx gagal");
        var free = true;
        try
        {
            WriteMem(process, remote, bytes);
            // kernel32 is mapped at the same address in every process of a boot session.
            var loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            var thread = CreateRemoteThread(process, IntPtr.Zero, UIntPtr.Zero, loadLibrary, remote, 0, out _);
            if (thread == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRemoteThread gagal");
            try
            {
                if (WaitForSingleObject(thread, (uint)timeout.TotalMilliseconds) != 0)
                {
                    free = false; // the remote thread may still read the path; leak a few bytes instead of racing it
                    return "LoadLibrary Doorstop tidak selesai dalam batas waktu.";
                }
                GetExitCodeThread(thread, out var code);
                return code == 0 ? "LoadLibrary Doorstop gagal (diblokir Windows/antivirus?)." : null;
            }
            finally
            {
                CloseHandle(thread);
            }
        }
        finally
        {
            if (free) VirtualFreeEx(process, remote, UIntPtr.Zero, MEM_RELEASE);
        }
    }

    private static IntPtr GetEntryPoint(IntPtr process)
    {
        var pbi = new PROCESS_BASIC_INFORMATION();
        var status = NtQueryInformationProcess(process, 0, ref pbi, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _);
        if (status != 0) throw new InvalidOperationException($"NtQueryInformationProcess gagal (0x{status:X8}).");
        var buf = new byte[8];
        ReadMem(process, pbi.PebBaseAddress + 0x10, buf); // PEB.ImageBaseAddress (x64)
        var imageBase = new IntPtr(BitConverter.ToInt64(buf, 0));
        var dos = new byte[0x40];
        ReadMem(process, imageBase, dos);
        var ntOffset = BitConverter.ToInt32(dos, 0x3C);
        var nt = new byte[0x40];
        ReadMem(process, imageBase + ntOffset, nt);
        if (BitConverter.ToUInt32(nt, 0) != 0x00004550) throw new InvalidDataException("Header PE valheim.exe tidak valid.");
        var magic = BitConverter.ToUInt16(nt, 0x18);
        if (magic != 0x20B) throw new InvalidDataException("valheim.exe bukan 64-bit.");
        var entryRva = BitConverter.ToUInt32(nt, 0x28); // OptionalHeader.AddressOfEntryPoint
        return imageBase + (int)entryRva;
    }

    private static string Quote(string arg) =>
        arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string> extra)
    {
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";
        // A Doorstop-launched parent would leave these behind and make Doorstop skip itself.
        vars.Remove("DOORSTOP_DISABLE");
        vars.Remove("DOORSTOP_INITIALIZED");
        foreach (var kv in extra) vars[kv.Key] = kv.Value;
        var sb = new StringBuilder();
        foreach (var kv in vars) sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');
        return sb.ToString();
    }

    private static void ReadMem(IntPtr process, IntPtr address, byte[] buffer)
    {
        if (!ReadProcessMemory(process, address, buffer, (UIntPtr)buffer.Length, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "ReadProcessMemory gagal");
    }

    private static void WriteMem(IntPtr process, IntPtr address, byte[] buffer)
    {
        if (!WriteProcessMemory(process, address, buffer, (UIntPtr)buffer.Length, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "WriteProcessMemory gagal");
    }

    private static void Protect(IntPtr process, IntPtr address, uint protect, out uint old)
    {
        if (!VirtualProtectEx(process, address, (UIntPtr)2, protect, out old))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "VirtualProtectEx gagal");
    }

    private const uint CREATE_SUSPENDED = 0x4;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x400;
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04, PAGE_EXECUTE_READWRITE = 0x40;
    private const int CONTEXT_CONTROL = 0x00100001; // CONTEXT_AMD64 | CONTEXT_CONTROL
    private const int ContextSize = 1232, ContextFlagsOffset = 0x30, RipOffset = 0xF8;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        string env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int len, out int ret);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, UIntPtr size, uint protect, out uint old);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, UIntPtr size, uint type);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SuspendThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetThreadContext(IntPtr thread, IntPtr ctx);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr h, IntPtr attr, UIntPtr stack, IntPtr start, IntPtr param, uint flags, out uint tid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(IntPtr h, out uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr h, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
