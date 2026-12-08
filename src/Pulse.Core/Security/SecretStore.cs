using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pulse.Core.Security;

/// <summary>
/// Small secrets (a broker password, an API token) kept apart from the settings file, encrypted
/// for the current Windows user with DPAPI: only this user on this PC can read them back, and
/// they never show in settings.json or in the control pipe's output. Thread-safe.
/// </summary>
public sealed unsafe partial class SecretStore
{
    public const string MqttPassword = "homeAssistant.mqttPassword";
    public const string HomeAssistantToken = "homeAssistant.token";
    public const string InstagramCookies = "downloader.instagramCookies";

    private static readonly byte[] Entropy = "Pulse.SecretStore.v1"u8.ToArray();
    private readonly object _gate = new();
    private Dictionary<string, string>? _values;

    public SecretStore(string path) => FilePath = path;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulse", "secrets.dat");

    public string FilePath { get; }

    /// <summary>Any thread: a secret was set or removed (its name).</summary>
    public event Action<string>? Changed;

    public string? Get(string name)
    {
        lock (_gate) return Values().TryGetValue(name, out var v) ? v : null;
    }

    public bool Has(string name) => !string.IsNullOrEmpty(Get(name));

    /// <summary>Stores the secret; null or empty removes it.</summary>
    public void Set(string name, string? value)
    {
        lock (_gate)
        {
            var values = Values();
            bool changed = string.IsNullOrEmpty(value) ? values.Remove(name) : !values.TryGetValue(name, out var old) || old != value;
            if (!changed) return;
            if (!string.IsNullOrEmpty(value)) values[name] = value;
            Save(values);
        }
        Changed?.Invoke(name);
    }

    private Dictionary<string, string> Values()
    {
        if (_values is not null) return _values;
        _values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(FilePath))
            {
                var plain = Unprotect(File.ReadAllBytes(FilePath));
                _values = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? _values;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            Log.Warn($"Secrets: {FilePath} could not be read ({ex.Message}); starting empty");
        }
        return _values;
    }

    private void Save(Dictionary<string, string> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, Protect(JsonSerializer.SerializeToUtf8Bytes(values)));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public static byte[] Protect(byte[] plain) => Run(plain, protect: true);

    public static byte[] Unprotect(byte[] cipher) => Run(cipher, protect: false);

    private static byte[] Run(byte[] input, bool protect)
    {
        fixed (byte* inPtr = input)
        fixed (byte* entropyPtr = Entropy)
        {
            var inBlob = new DataBlob { cbData = input.Length, pbData = (nint)inPtr };
            var entropy = new DataBlob { cbData = Entropy.Length, pbData = (nint)entropyPtr };
            var outBlob = default(DataBlob);
            bool ok = protect
                ? CryptProtectData(&inBlob, null, &entropy, 0, 0, CryptProtectUiForbidden, &outBlob)
                : CryptUnprotectData(&inBlob, 0, &entropy, 0, 0, CryptProtectUiForbidden, &outBlob);
            if (!ok) throw new CryptographicException($"DPAPI {(protect ? "protect" : "unprotect")} failed (error {Marshal.GetLastPInvokeError()})");
            try { return new ReadOnlySpan<byte>((void*)outBlob.pbData, outBlob.cbData).ToArray(); }
            finally { LocalFree(outBlob.pbData); }
        }
    }

    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public nint pbData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(DataBlob* dataIn, string? description, DataBlob* entropy, nint reserved, nint prompt, int flags, DataBlob* dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(DataBlob* dataIn, nint description, DataBlob* entropy, nint reserved, nint prompt, int flags, DataBlob* dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
