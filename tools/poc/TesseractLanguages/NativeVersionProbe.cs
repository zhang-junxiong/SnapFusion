using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal static class NativeVersionProbe
{
    internal static void Run(string directory, string output)
    {
        if (File.Exists(output)) throw new IOException("POC_REPORT_EXISTS");
        string lept = Path.GetFullPath(Path.Combine(directory, "package/x64/leptonica-1.82.0.dll"));
        string tess = Path.GetFullPath(Path.Combine(directory, "package/x64/tesseract50.dll"));
        Verify(lept, "DFCB3E6ED0B16BC55BFDBCF53543CFE42A354B87C3E35BD3A95EEBF005D73E76");
        Verify(tess, "DE4D04EC75095374D98F5DD7A60D14D7E2E0F76589DB693ECCF7AE658BE8CB2B");
        const DllImportSearchPath search = DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
        nint leptonica = NativeLibrary.Load(lept, typeof(NativeVersionProbe).Assembly, search);
        try
        {
            nint tesseract = NativeLibrary.Load(tess, typeof(NativeVersionProbe).Assembly, search);
            try
            {
                var free = Marshal.GetDelegateForFunctionPointer<FreeMemory>(NativeLibrary.GetExport(leptonica, "lept_free"));
                string libraries = ReadOwned("getImagelibVersions");
                string version = ReadOwned("getLeptonicaVersion");
                var tessVersion = Marshal.GetDelegateForFunctionPointer<GetString>(NativeLibrary.GetExport(tesseract, "TessVersion"));
                using var process = Process.GetCurrentProcess();
                string[] runtimes = process.Modules.Cast<ProcessModule>().Select(x => x.ModuleName)
                    .Where(x => x.StartsWith("vcruntime", StringComparison.OrdinalIgnoreCase) || x.StartsWith("msvcp", StringComparison.OrdinalIgnoreCase) || x.StartsWith("vcomp", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                File.WriteAllText(output, JsonSerializer.Serialize(new
                {
                    tesseract = Marshal.PtrToStringUTF8(tessVersion()), leptonica = version, imageLibraries = libraries, runtimes,
                    scope = "Public version APIs and module names of this owned process only; no binary parsing or decompilation."
                }, new JsonSerializerOptions { WriteIndented = true }));
                string ReadOwned(string name)
                {
                    var get = Marshal.GetDelegateForFunctionPointer<GetString>(NativeLibrary.GetExport(leptonica, name));
                    nint value = get();
                    try { return Marshal.PtrToStringUTF8(value) ?? ""; }
                    finally { if (value != 0) free(value); }
                }
            }
            finally { NativeLibrary.Free(tesseract); }
        }
        finally { NativeLibrary.Free(leptonica); }
    }
    private static void Verify(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != expected) throw new InvalidDataException("POC_NATIVE_HASH");
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint GetString();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeMemory(nint value);
}
