using Microsoft.Win32;
using System.Globalization;
using System.Runtime.InteropServices;

namespace MCBench.Services;

public sealed record MachineEnvironment(
    string OperatingSystem,
    string Processor,
    string Architecture,
    double PhysicalMemoryGiB);

public static class EnvironmentProbe
{
    public static MachineEnvironment Read()
    {
        var version = Environment.OSVersion.Version;
        var os = $"{Environment.OSVersion.Platform} {version.Major}.{version.Minor} (build {version.Build})";
        var processor = Convert.ToString(
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null),
            CultureInfo.InvariantCulture) ?? "Unknown processor";

        var memory = new MemoryStatusEx();
        var memoryGiB = GlobalMemoryStatusEx(memory)
            ? Math.Round(memory.TotalPhysical / 1024d / 1024d / 1024d, 1)
            : 0;

        return new MachineEnvironment(os, processor.Trim(), RuntimeInformation.OSArchitecture.ToString(), memoryGiB);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MemoryStatusEx
    {
        public uint Length = (uint)Marshal.SizeOf<MemoryStatusEx>();
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);
}
