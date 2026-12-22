using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace GameSirMacros.Infrastructure.Output;

/// <summary>Virtual Xbox 360 controller backed by the ViGEmBus driver.</summary>
public sealed class ViGEmVirtualPad(ILogger<ViGEmVirtualPad> log) : IVirtualPad
{
    readonly object gate = new();
    ViGEmClient? client;
    IXbox360Controller? pad;
    VirtualPadStatus status = VirtualPadStatus.Disconnected;
    long submits;
    double submitTotalMicros, maxSubmitMicros;

    public long ReportsSent => Interlocked.Read(ref submits);
    public double AvgSubmitMicros { get { var n = ReportsSent; return n == 0 ? 0 : submitTotalMicros / n; } }
    public double MaxSubmitMicros => maxSubmitMicros;

    public VirtualPadStatus Status => status;
    public string? LastError { get; private set; }
    public int? UserIndex { get; private set; }
    public event EventHandler<VirtualPadStatus>? StatusChanged;
    public event EventHandler<RumbleEventArgs>? Rumble;

    void SetStatus(VirtualPadStatus s)
    {
        if (status == s) return;
        status = s;
        log.LogInformation("Controle virtual: {Status}", s);
        StatusChanged?.Invoke(this, s);
    }

    public bool Connect()
    {
        lock (gate)
        {
            if (pad is not null) return true;
            SetStatus(VirtualPadStatus.Connecting);
            try
            {
                client ??= new ViGEmClient();
                var p = client.CreateXbox360Controller();
                p.AutoSubmitReport = false;
                p.FeedbackReceived += OnFeedback;
                p.Connect();
                pad = p;
                LastError = null;
                UserIndex = null;
                // The user index is reported asynchronously by the XUSB stack.
                for (int i = 0; i < 40 && UserIndex is null; i++)
                {
                    try { UserIndex = p.UserIndex; } catch (Exception) { Thread.Sleep(25); }
                }
                log.LogInformation("Controle virtual Xbox 360 conectado (slot XInput {Slot})", UserIndex?.ToString() ?? "desconhecido");
                SetStatus(VirtualPadStatus.Connected);
                return true;
            }
            catch (VigemBusNotFoundException)
            {
                LastError = "Driver ViGEmBus não encontrado";
                log.LogWarning("ViGEmBus não está instalado (ou o serviço está reiniciando)");
                Cleanup();
                DropClient();
                SetStatus(VirtualPadStatus.NotInstalled);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                log.LogError(ex, "Falha ao criar o controle virtual");
                Cleanup();
                // A handle to a bus that restarted (driver update, service restart) stays broken: start over with a new one.
                DropClient();
                SetStatus(VirtualPadStatus.Error);
            }
            return false;
        }
    }

    // Games resend vibration ~50×/s and pulse it several times a second: one summary line every 30 s at most (each start
    // and stop had its own line up to 4.6 and they were most of the log).
    const int RumbleLogEveryMs = 30_000;
    int lastRumble = -1, rumbleChanges, rumbleStarts, rumblePeak;
    long rumbleLoggedAt = Environment.TickCount64 - RumbleLogEveryMs;

    void OnFeedback(object? sender, Xbox360FeedbackReceivedEventArgs e)
    {
        int v = e.LargeMotor << 8 | e.SmallMotor;
        int was = Interlocked.Exchange(ref lastRumble, v);
        if (was == v) return;
        rumbleChanges++; // this callback always comes from the one ViGEm notification thread
        if (was <= 0) rumbleStarts++;
        rumblePeak = Math.Max(rumblePeak, Math.Max(e.LargeMotor, e.SmallMotor));
        long now = Environment.TickCount64;
        if (v == 0 && now - rumbleLoggedAt >= RumbleLogEveryMs)
        {
            log.LogDebug("Vibração do jogo: {Starts} acionamentos, {N} mudanças, pico {Peak} de 255", rumbleStarts, rumbleChanges, rumblePeak);
            rumbleLoggedAt = now; rumbleStarts = rumbleChanges = rumblePeak = 0;
        }
        Rumble?.Invoke(this, new RumbleEventArgs(e.LargeMotor, e.SmallMotor));
    }

    public void Submit(in PadState s)
    {
        var p = pad;
        if (p is null) return;
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // PadButtons uses the XInput/XUSB bit layout, so all buttons go in one call.
            p.SetButtonsFull((ushort)s.Buttons);
            p.SetSliderValue(Xbox360Slider.LeftTrigger, s.LeftTrigger);
            p.SetSliderValue(Xbox360Slider.RightTrigger, s.RightTrigger);
            p.SetAxisValue(Xbox360Axis.LeftThumbX, s.LeftX);
            p.SetAxisValue(Xbox360Axis.LeftThumbY, s.LeftY);
            p.SetAxisValue(Xbox360Axis.RightThumbX, s.RightX);
            p.SetAxisValue(Xbox360Axis.RightThumbY, s.RightY);
            p.SubmitReport();
            double us = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMicroseconds;
            submitTotalMicros += us;
            if (us > maxSubmitMicros) maxSubmitMicros = us;
            if (Interlocked.Increment(ref submits) == 1) log.LogInformation("Primeiro estado enviado ao controle virtual");
        }
        catch (Exception ex)
        {
            // Raced with an intentional disconnect (exit, reconnect): not an error.
            if (!ReferenceEquals(pad, p)) { log.LogDebug("Envio descartado: controle virtual já desconectado"); return; }
            LastError = ex.Message;
            log.LogError(ex, "Falha ao enviar estado ao controle virtual — reconectando");
            lock (gate)
            {
                if (!ReferenceEquals(pad, p)) return;
                Cleanup();
                DropClient();
                SetStatus(VirtualPadStatus.Error);
            }
        }
    }

    public void Disconnect()
    {
        lock (gate)
        {
            if (pad is null) return;
            log.LogInformation("Desconectando controle virtual ({N} relatórios enviados)", Interlocked.Read(ref submits));
            Cleanup();
            SetStatus(VirtualPadStatus.Disconnected);
        }
    }

    void Cleanup()
    {
        try { if (pad is not null) { pad.FeedbackReceived -= OnFeedback; pad.Disconnect(); } } catch (Exception ex) { log.LogDebug(ex, "Erro ao desconectar"); }
        pad = null;
        UserIndex = null;
    }

    void DropClient()
    {
        try { client?.Dispose(); } catch (Exception ex) { log.LogDebug(ex, "Erro ao fechar o cliente ViGEm"); }
        client = null;
    }

    public void Dispose()
    {
        Disconnect();
        lock (gate) DropClient();
    }
}
