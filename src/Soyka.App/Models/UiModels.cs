namespace Soyka.Models;

public sealed record Suggestion(string Title, string Subtitle, string Url, string Glyph, bool IsSearch);

public sealed record PanelItem(string Title, string Subtitle, string Url, string Glyph, long Id = 0, string State = "");

public sealed record PaletteCommand(string Title, string Hint, string Glyph, Action Run);

public sealed record AiChatMessage(bool IsUser, string Text)
{
    public string Display => (IsUser ? "Ты: " : "ИИ: ") + Text;
}
