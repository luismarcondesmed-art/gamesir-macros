using System.Windows.Input;
using System.Windows.Media;

namespace GameSirMacros.App.ViewModels;

public sealed record PaletteItem(string Glyph, string Tooltip, Brush Brush, ICommand Command, object Parameter);
