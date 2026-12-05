using System.Diagnostics;
using System.Text;

namespace Honest.AppRouter.Infrastructure;

/// <summary>Результат запуска внешнего процесса.</summary>
public sealed class ProcessResult
{
    public int ExitCode { get; set; } = -1;

    public string StandardOutput { get; set; } = string.Empty;

    public string StandardError { get; set; } = string.Empty;

    public bool TimedOut { get; set; }

    public Exception? Exception { get; set; }

    public bool Success => ExitCode == 0 && !TimedOut && Exception == null;

    public string Combined => string.Join(Environment.NewLine,
        new[] { StandardOutput, StandardError }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>Обёртка над запуском консольных утилит (xray -test, icacls, netsh).</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs = 20000,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var result = new ProcessResult();
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(fileName) ?? Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = new Process { StartInfo = startInfo };
            var stdOut = new StringBuilder();
            var stdErr = new StringBuilder();

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) stdOut.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) stdErr.AppendLine(e.Data);
            };

            if (!process.Start())
            {
                result.Exception = new InvalidOperationException("Не удалось запустить процесс.");
                return result;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result.TimedOut = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // процесс уже завершился
                }
            }

            result.ExitCode = process.HasExited ? process.ExitCode : -1;
            result.StandardOutput = stdOut.ToString().Trim();
            result.StandardError = stdErr.ToString().Trim();
        }
        catch (Exception ex)
        {
            result.Exception = ex;
        }

        return result;
    }
}
