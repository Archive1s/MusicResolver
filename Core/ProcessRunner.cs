using System.Diagnostics;
using System.IO;
using System.Text;

namespace MusicResolver.Core;

public sealed record ProcessResult(int ExitCode, string Output, string Error);

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> arguments, CancellationToken token, Action<string>? onOutput = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {fileName}.");
        process.StandardInput.Close();
        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });

        var output = ReadAsync(process.StandardOutput, onOutput);
        var error = ReadAsync(process.StandardError, null);
        await process.WaitForExitAsync(CancellationToken.None);
        var result = new ProcessResult(process.ExitCode, await output, await error);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static async Task<string> ReadAsync(StreamReader reader, Action<string>? callback)
    {
        var text = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            text.AppendLine(line);
            callback?.Invoke(line);
        }
        return text.ToString();
    }
}
