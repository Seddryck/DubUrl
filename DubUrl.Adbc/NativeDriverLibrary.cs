using System.Reflection;
using System.Runtime.InteropServices;
using Apache.Arrow.Adbc.DriverManager;
using System.Text;

namespace DubUrl.Adbc;

internal static class NativeDriverLibrary
{
    public static string? Find(IEnumerable<string> names, string? entryPoint, Assembly assembly)
    {
        foreach (var name in names)
        {
            var path = Find(name, entryPoint, assembly);
            if (path is not null)
                return path;
        }
        return null;
    }

    private static string? Find(string name, string? entryPoint, Assembly assembly)
    {
        if (!NativeLibrary.TryLoad(name, assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.AssemblyDirectory, out var handle))
            return null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var buffer = new StringBuilder(32768);
                var length = GetModuleFileName(handle, buffer, buffer.Capacity);
                if (length == 0 || length >= buffer.Capacity)
                    throw new InvalidOperationException("Cannot resolve native driver path.");
                return buffer.ToString();
            }
            var symbol = NativeLibrary.GetExport(handle, entryPoint ?? AdbcDriverManager.DeriveEntrypoint(name));
            DlInfo info;
            int result;
            if (OperatingSystem.IsMacOS())
                result = MacDlAddr(symbol, out info);
            else
            {
                try { result = LibcDlAddr(symbol, out info); }
                catch (Exception exception) when (exception is EntryPointNotFoundException or DllNotFoundException)
                { result = LinuxDlAddr(symbol, out info); }
            }
            var path = result == 0 ? null : Marshal.PtrToStringUTF8(info.Filename);
            if (string.IsNullOrEmpty(path))
                throw new InvalidOperationException("Cannot resolve native driver path.");
            return Path.GetFullPath(path);
        }
        finally { NativeLibrary.Free(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DlInfo { public IntPtr Filename, BaseAddress, SymbolName, SymbolAddress; }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", CharSet = CharSet.Unicode)]
    private static extern int GetModuleFileName(IntPtr module, StringBuilder filename, int size);
    [DllImport("libc", EntryPoint = "dladdr")]
    private static extern int LibcDlAddr(IntPtr address, out DlInfo info);
    [DllImport("libdl.so.2", EntryPoint = "dladdr")]
    private static extern int LinuxDlAddr(IntPtr address, out DlInfo info);
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr")]
    private static extern int MacDlAddr(IntPtr address, out DlInfo info);
}
