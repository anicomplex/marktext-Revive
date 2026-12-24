using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MarkText.Revive.Benchmarks;

/// <summary>Where the numbers come from. A result without this is worth nothing.</summary>
internal sealed partial record Machine(string System, string Processor, int Cores, int MemoryGb, string Graphics, string Runtime, bool IsWindows)
{
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string name);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(nint module, string name);

    public static unsafe Machine Current()
    {
        string wine = "";
        if (GetProcAddress(GetModuleHandleW("ntdll.dll"), "wine_get_version") is var address && address != 0) wine = Marshal.PtrToStringUTF8(((delegate* unmanaged<nint>)address)()) ?? "?";
        string? Read(string key, string name) => Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, name, null)?.ToString();
        const string Version = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string edition = $"{Read(Version, "ProductName")} {Read(Version, "DisplayVersion")} (build {Environment.OSVersion.Version.Build}.{Read(Version, "UBR")})";
        // Windows 11 still calls itself Windows 10 in the registry.
        if (Environment.OSVersion.Version.Build >= 22000) edition = edition.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        return new Machine(wine.Length > 0 ? $"Wine {wine} on Linux — not Windows" : edition, Read(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.Trim() ?? "?", Environment.ProcessorCount,
            (int)Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30)), $"render tier {RenderCapability.Tier >> 16}, {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0}",
            $".NET {Environment.Version} {RuntimeInformation.ProcessArchitecture}", wine.Length == 0);
    }
}
