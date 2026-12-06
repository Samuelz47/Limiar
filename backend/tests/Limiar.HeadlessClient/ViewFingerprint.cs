using System.Text;
using System.Text.Json;
using Limiar.Engine.Projection;

namespace Limiar.HeadlessClient;

/// <summary>
/// Texto canônico de uma <see cref="SeatView"/> para comparar duas reconstruções (eventos × snapshot, ou eventos ×
/// <c>SeatViewProjector</c> do motor). Fora do texto, de propósito, o que o <c>TableSnapshot</c> não carrega:
/// <c>FirstToActSeat</c>, <c>ActionOrder</c>, <c>RevealAuto</c> e <c>Stayed</c> (o status do snapshot é um só: um
/// all-in que também parou aparece como <c>allIn</c>).
/// </summary>
public static class ViewFingerprint
{
    public static string Of(SeatView v, JsonElement? legal = null) => Of(v, legal?.GetRawText(), strict: false);

    /// <summary>
    /// <paramref name="strict"/> inclui também <c>FirstToActSeat</c>, <c>ActionOrder</c>, <c>RevealAuto</c> e <c>Stayed</c> (só o modelo
    /// por eventos os conhece), para comparar com o <c>SeatViewProjector</c> do motor.
    /// </summary>
    public static string Of(SeatView v, string? legalRaw, bool strict)
    {
        var sb = new StringBuilder();
        sb.Append($"hand={v.HandId:N}#{v.HandNumber} me={v.ViewerSeat} phase={v.Phase} round={v.BettingRound} ante={v.Ante} btn={v.ButtonSeat} ")
          .Append($"limit={v.Limit} deck={v.DeckCount} toAct={v.ToActSeat} turn={v.TurnId} deadline={v.TurnDeadlineMs}");
        if (strict) sb.Append($" first={v.FirstToActSeat} order=[{string.Join(",", v.ActionOrder)}]");
        if (legalRaw is not null) sb.Append($" legal={legalRaw}");
        foreach (var p in v.Players.OrderBy(p => p.Seat))
        {
            sb.Append($" | s{p.Seat}{(p.IsYou ? "*" : "")} stack={p.Stack} hc={p.HandContrib} rc={p.RoundContrib} ")
              .Append($"f={B(p.Folded)} a={B(p.AllIn)} ch={B(p.HasChosenReveal)} slot={p.ChosenSlot}");
            if (strict) sb.Append($" st={B(p.Stayed)} auto={B(p.RevealAuto)}");
            sb.Append(" cards=");
            foreach (var c in p.Cards)
                sb.Append(c switch
                {
                    HiddenCard => "H ",
                    OwnClosedCard o => $"C{o.Card.Value}:{o.Slot} ",
                    OpenCard o => $"O{o.Card.Value}:{o.Origin}:{o.Slot} ",
                    _ => "? ",
                });
        }
        return sb.ToString();
    }

    private static string B(bool b) => b ? "1" : "0";
}
