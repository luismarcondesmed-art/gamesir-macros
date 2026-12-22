using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>What the panel over the game needs to know; gathered by the agent at each refresh.</summary>
public sealed record OverlayInput
{
    public string Profile { get; init; } = "";
    public bool MacrosEnabled { get; init; } = true;
    /// <summary>Macros may run now (a game is in front, or "only in games" is off).</summary>
    public bool GateOpen { get; init; } = true;
    public string? Game { get; init; }
    public bool Testing { get; init; }
    public string? AutoProfileGame { get; init; }
    /// <summary>The app is out of the controller's path, in words; null when all is well.</summary>
    public string? Alert { get; init; }
    public BackButton? Shift { get; init; }
    public bool ShiftHeld { get; init; }
    public bool Recording { get; init; }
    public IReadOnlyList<string> Running { get; init; } = Array.Empty<string>();
}

public enum OverlayTone { Ok, Waiting, Alert }

/// <summary>One title and, in the detailed panel, the lines under it.</summary>
public sealed record OverlayView(string Title, IReadOnlyList<string> Lines, OverlayTone Tone)
{
    public bool SameAs(OverlayView? o) => o is not null && o.Title == Title && o.Tone == Tone && o.Lines.SequenceEqual(Lines);
}

/// <summary>Text and position of the panel over the game. No window code here, so it can be tested.</summary>
public static class OverlayModel
{
    static OverlayTone ToneOf(OverlayInput i) => i.Recording || i.Alert is not null ? OverlayTone.Alert
        : !i.MacrosEnabled || !i.GateOpen ? OverlayTone.Waiting : OverlayTone.Ok;

    /// <summary>The small pill: only the most important thing, in one short line.</summary>
    public static OverlayView Compact(OverlayInput i)
    {
        string title = i.Recording ? "Gravando" : i.Alert is not null ? i.Alert : !i.MacrosEnabled ? "Macros pausadas"
            : i.ShiftHeld ? $"{i.Profile} · Shift" : i.Profile;
        return new OverlayView(Short(title, 44), Array.Empty<string>(), ToneOf(i));
    }

    /// <summary>The full panel (fixed with Ctrl+Shift+G, or always when the user asks for details).</summary>
    public static OverlayView Detailed(OverlayInput i)
    {
        var l = new List<string>();
        if (i.Alert is not null) l.Add(i.Alert);
        if (i.Testing) l.Add("Modo de teste (janela do app)");
        else if (i.Game is not null) l.Add("Jogo: " + i.Game);
        else if (!i.GateOpen) l.Add("Nenhum jogo · macros em espera");
        if (i.AutoProfileGame is not null) l.Add("Perfil automático");
        if (!i.MacrosEnabled) l.Add("Macros pausadas");
        if (i.Shift is BackButton sb) l.Add(i.ShiftHeld ? $"Camada Shift ativa ({sb})" : $"Shift: segure {sb}");
        if (i.Recording) l.Add("Gravando: aperte o botão traseiro de novo para terminar");
        foreach (var r in i.Running.Take(3)) l.Add("▶ " + r);
        if (l.Count == 0) l.Add("Pronto");
        return new OverlayView(Short(i.Profile, 60), l.Select(t => Short(t, 60)).ToList(), ToneOf(i));
    }

    static string Short(string t, int max) => t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";

    /// <summary>Top-left corner of a panel of <paramref name="w"/>×<paramref name="h"/> inside the area, kept inside it.</summary>
    public static (int X, int Y) Place(OverlayPosition where, int left, int top, int width, int height, int w, int h, int margin)
    {
        int x = where switch
        {
            OverlayPosition.TopLeft or OverlayPosition.BottomLeft => left + margin,
            OverlayPosition.TopCenter => left + (width - w) / 2,
            _ => left + width - w - margin,
        };
        int y = where is OverlayPosition.BottomLeft or OverlayPosition.BottomRight ? top + height - h - margin : top + margin;
        return (Math.Max(left, Math.Min(x, left + width - w)), Math.Max(top, Math.Min(y, top + height - h)));
    }
}
