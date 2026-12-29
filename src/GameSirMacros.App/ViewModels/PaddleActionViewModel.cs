using CommunityToolkit.Mvvm.ComponentModel;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.ViewModels;

/// <summary>One back button's action in Windows, outside games.</summary>
public sealed class PaddleActionViewModel(MacroRuntime runtime, BackButton button) : ObservableObject
{
    /// <summary>Same order as <see cref="PaddleAction"/>.</summary>
    static readonly string[] Names =
    {
        "Só a tecla do Nexus", "Tocar ou pausar", "Próxima faixa", "Faixa anterior", "Aumentar volume", "Diminuir volume", "Sem som",
        "Trocar de janela", "Visão de tarefas", "Mostrar a área de trabalho", "Recortar a tela", "Abrir a Game Bar",
    };
    public string[] Options => Names;
    public string Label => button.ToString();

    PaddleAction Stored { get { var w = runtime.Settings.WindowsPaddles; return button switch { BackButton.L4 => w.L4, BackButton.L5 => w.L5, BackButton.R4 => w.R4, _ => w.R5 }; } }
    public int Index
    {
        get => (int)Stored;
        set
        {
            if (value < 0 || value >= Names.Length || value == Index) return;
            runtime.Settings.WindowsPaddles.Set(button, (PaddleAction)value);
            runtime.SaveSoon();
            OnPropertyChanged();
        }
    }
}
