using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EventGhostDotNet.Plugins.ProcessWatcher;

internal static class ProcessRestartInfo
{
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle processHandle, int informationClass, IntPtr information,
        int informationLength, out int returnLength);

    internal static ProcessStartInfo Capture(Process process)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Le redémarrage des processus existants nécessite Windows.");

        var executable = process.MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(executable))
            throw new InvalidOperationException($"Impossible de déterminer l'exécutable du PID {process.Id}.");

        var commandLine = ReadCommandLine(process);
        return ProcessWatcherModule.CreateStartInfo(executable, ExtractArguments(commandLine));
    }

    private static string ReadCommandLine(Process process)
    {
        var status = NtQueryInformationProcess(process.SafeHandle, ProcessCommandLineInformation,
            IntPtr.Zero, 0, out var size);
        if (status is not (StatusInfoLengthMismatch or StatusBufferTooSmall) ||
            size < Marshal.SizeOf<UnicodeString>())
            throw new InvalidOperationException(
                $"Impossible de lire la ligne de commande du PID {process.Id} (code 0x{status:X8}).");

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            status = NtQueryInformationProcess(process.SafeHandle, ProcessCommandLineInformation,
                buffer, size, out _);
            if (status != 0)
                throw new InvalidOperationException(
                    $"Impossible de lire la ligne de commande du PID {process.Id} (code 0x{status:X8}).");
            var value = Marshal.PtrToStructure<UnicodeString>(buffer);
            var offset = value.Buffer.ToInt64() - buffer.ToInt64();
            if (value.Length == 0 || value.Length % 2 != 0 || offset < 0 ||
                offset > size || value.Length > size - offset)
                throw new InvalidOperationException($"Ligne de commande invalide pour le PID {process.Id}.");
            return Marshal.PtrToStringUni(value.Buffer, value.Length / 2)
                ?? throw new InvalidOperationException($"Ligne de commande vide pour le PID {process.Id}.");
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static string ExtractArguments(string commandLine)
    {
        var index = 0;
        while (index < commandLine.Length && char.IsWhiteSpace(commandLine[index]))
            index++;
        if (index == commandLine.Length)
            throw new InvalidOperationException("La ligne de commande du processus est vide.");

        var quoted = false;
        while (index < commandLine.Length)
        {
            var character = commandLine[index];
            if (character == '"')
                quoted = !quoted;
            else if (!quoted && char.IsWhiteSpace(character))
                break;
            index++;
        }
        if (quoted)
            throw new InvalidOperationException("La ligne de commande du processus est invalide.");
        return commandLine[index..].TrimStart();
    }
}
