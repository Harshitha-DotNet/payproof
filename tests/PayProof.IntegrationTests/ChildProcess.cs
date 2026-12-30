using System.Collections.Concurrent;
using System.Diagnostics;

namespace PayProof.IntegrationTests;

/// <summary>A worker or bank running as its own operating system process.</summary>
public sealed class ChildProcess : IDisposable
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _output = new();

    public ChildProcess(string project, IReadOnlyDictionary<string, string> environment)
    {
        // .../tests/PayProof.IntegrationTests/bin/Debug/net10.0/ -> same configuration of the other project
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = here.Parent!.Name;
        var root = here.Parent.Parent!.Parent!.Parent!.Parent!.FullName;
        var folder = Path.Combine(root, "src", project, "bin", configuration, "net10.0");

        var start = new ProcessStartInfo("dotnet", Path.Combine(folder, $"{project}.dll"))
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var (key, value) in environment) start.Environment[key] = value;
        _process = Process.Start(start)!;
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) _output.Enqueue(e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _output.Enqueue(e.Data); };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public string Output => string.Join('\n', _output);

    /// <summary>SIGKILL: no shutdown code runs, exactly like a power cut.</summary>
    public void Kill()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _process.WaitForExit();
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }
}
