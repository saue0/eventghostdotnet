using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EventGhostDotNet.Plugins.Shared;

internal sealed class ProtectedJsonStore<T>(string directory, byte[] entropy)
    where T : class
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<T?> ReadAsync(string key)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            return ReadCore(key);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<T?> UpdateAsync(string key, Func<T?, T?> update)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("L'identifiant de coffre est obligatoire.", nameof(key));
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var existing = ReadCore(key);
            var updated = update(existing);
            if (updated is null)
                return null;

            var path = GetPath(key);
            var json = JsonSerializer.Serialize(updated, JsonOptions);
            var protectedBytes = Dpapi.Protect(Encoding.UTF8.GetBytes(json), entropy);
            Directory.CreateDirectory(directory);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temporary, protectedBytes);
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            return updated;
        }
        finally
        {
            _lock.Release();
        }
    }

    private T? ReadCore(string key)
    {
        var path = GetPath(key);
        if (!File.Exists(path))
            return null;
        try
        {
            var decrypted = Dpapi.Unprotect(File.ReadAllBytes(path), entropy);
            return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(decrypted), JsonOptions);
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException(
                $"Le secret « {Path.GetFileNameWithoutExtension(path)} » ne peut pas être déchiffré " +
                "par cet utilisateur Windows.", exception);
        }
    }

    private string GetPath(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || Path.GetFileName(key) != key)
            throw new ArgumentException("Identifiant de coffre invalide.", nameof(key));
        return Path.Combine(directory, $"{key}.secret");
    }

}

internal static class Dpapi
{
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int Size;
            public IntPtr Data;
        }

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(
            ref DataBlob input, string? description, ref DataBlob entropy,
            IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(
            ref DataBlob input, IntPtr description, ref DataBlob entropy,
            IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        public static byte[] Protect(byte[] value, byte[] entropy) =>
            Transform(value, entropy, protect: true);

        public static byte[] Unprotect(byte[] value, byte[] entropy) =>
            Transform(value, entropy, protect: false);

        private static byte[] Transform(byte[] value, byte[] entropy, bool protect)
        {
            var valuePointer = Marshal.AllocHGlobal(value.Length);
            var entropyPointer = Marshal.AllocHGlobal(entropy.Length);
            var output = default(DataBlob);
            try
            {
                Marshal.Copy(value, 0, valuePointer, value.Length);
                Marshal.Copy(entropy, 0, entropyPointer, entropy.Length);
                var inputBlob = new DataBlob { Size = value.Length, Data = valuePointer };
                var entropyBlob = new DataBlob { Size = entropy.Length, Data = entropyPointer };
                var success = protect
                    ? CryptProtectData(ref inputBlob, null, ref entropyBlob,
                        IntPtr.Zero, IntPtr.Zero, 0, out output)
                    : CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref entropyBlob,
                        IntPtr.Zero, IntPtr.Zero, 0, out output);
                if (!success)
                    throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "Windows DPAPI n'a pas pu traiter le secret.");
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                    LocalFree(output.Data);
                Marshal.FreeHGlobal(valuePointer);
                Marshal.FreeHGlobal(entropyPointer);
        }
    }
}
