using System.IO.Pipes;
using System.ServiceProcess;
using System.Text;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Helper;

/// <summary>
/// App side of the helper pipe. The connection stays open while the app runs: the service turns
/// cloaking off as soon as it closes, so a crash can never leave the controller hidden.
/// </summary>
public sealed class HelperClient(ILogger<HelperClient> log, string? pipeName = null) : IDisposable
{
    readonly object gate = new();
    NamedPipeClientStream? pipe;
    StreamReader? reader;
    StreamWriter? writer;

    public static bool ServiceInstalled
    {
        get
        {
            try { using var sc = new ServiceController(HelperService.Name); _ = sc.Status; return true; }
            catch { return false; }
        }
    }

    public static string ServiceState
    {
        get
        {
            try { using var sc = new ServiceController(HelperService.Name); return sc.Status.ToString(); }
            catch { return "não instalado"; }
        }
    }

    /// <summary>Sends one command; returns the reply or null when the service is unreachable.</summary>
    public string? Send(string command)
    {
        lock (gate)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (pipe is not { IsConnected: true })
                    {
                        Close();
                        var p = new NamedPipeClientStream(".", pipeName ?? HelperService.PipeName, PipeDirection.InOut, PipeOptions.None);
                        p.Connect(1500);
                        pipe = p;
                        reader = new StreamReader(p, Encoding.UTF8, false, 256, leaveOpen: true);
                        writer = new StreamWriter(p, new UTF8Encoding(false), 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                        log.LogInformation("Conectado ao serviço GameSir Macros Helper");
                    }
                    writer!.WriteLine(command);
                    var reply = reader!.ReadLine();
                    if (reply is null) throw new IOException("serviço fechou a conexão");
                    return reply;
                }
                catch (Exception ex)
                {
                    Close();
                    if (attempt == 1) { log.LogDebug(ex, "Serviço auxiliar indisponível ({Cmd})", command); return null; }
                }
            }
            return null;
        }
    }

    void Close()
    {
        try { reader?.Dispose(); writer?.Dispose(); pipe?.Dispose(); } catch { }
        reader = null; writer = null; pipe = null;
    }

    public void Dispose() { lock (gate) Close(); }
}
