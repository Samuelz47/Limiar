using Limiar.Engine.Betting;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Rng;

namespace Limiar.Bots;

/// <summary>
/// Política dos bots (01 §9): função <b>stateless</b> <c>Decide(BotContext) → intenção</c>. A instância
/// só guarda os parâmetros imutáveis de <c>bots.json</c>; a mesma entrada com a mesma semente dá
/// sempre a mesma decisão (BOT-02). A intenção passa pela mesma validação dos humanos (regra de ouro 8).
/// </summary>
public sealed class BotPolicy(BotParameters parameters)
{
    private const int ChanceResolution = 1_000_000;

    public BotParameters Parameters { get; } = parameters ?? throw new ArgumentNullException(nameof(parameters));

    /// <summary>
    /// Decide a intenção do bot no estado visto em <see cref="BotContext.View"/>. <c>null</c> = nada a
    /// decidir agora (não é a vez dele, já escolheu a carta, ou a fase não pede ação).
    /// </summary>
    public BotDecision? Decide(BotContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var view = ctx.View ?? throw new ArgumentException("BotContext sem SeatView.", nameof(ctx));
        if (view.ViewerSeat is not { } seat)
            throw new ArgumentException("O bot precisa da projeção do próprio assento, não da visão pública.", nameof(ctx));
        if (view.You is not { } you)
            return null; // não está nesta mão (entrou no meio dela)

        return view.Phase switch
        {
            HandPhase.ChoosingReveal when !you.HasChosenReveal => ChooseRevealFor(ctx, seat),
            HandPhase.HitOrStay when view.IsYourTurn => DrawFor(ctx, seat),
            HandPhase.Betting when view.IsYourTurn => BetFor(ctx, seat),
            _ => null,
        };
    }

    // ---------------------------------------------------------------- Revelação (01 §9.3)

    private BotDecision ChooseRevealFor(BotContext ctx, int seat)
    {
        // Só as 3 iniciais, ordenadas por valor e depois por slot (determinístico); a maior, com empate, é a de menor slot.
        var initial = ctx.View.You!.Cards
            .OfType<OwnClosedCard>()
            .OrderBy(c => c.Card.Value).ThenBy(c => c.Slot)
            .ToList();
        if (initial.Count != HandRules.InitialCards)
            return new BotDecision(new ChooseReveal(seat, 0), true, "reveal: o bot não vê as 3 cartas iniciais fechadas");

        var lowest = initial[0].Slot;
        var median = initial[1].Slot;
        var highest = initial.OrderByDescending(c => c.Card.Value).ThenBy(c => c.Slot).First().Slot;

        var slot = ctx.Profile switch
        {
            BotProfile.Conservative => median,
            BotProfile.Aggressive => highest,
            BotProfile.Bluffer => BlufferReveal(ctx, lowest, highest),
            _ => throw new ArgumentOutOfRangeException(nameof(ctx), ctx.Profile, "Perfil desconhecido."),
        };
        return new BotDecision(new ChooseReveal(seat, slot));
    }

    private int BlufferReveal(BotContext ctx, int lowest, int highest)
    {
        var rule = Parameters.Reveal.Bluffer;
        var h = HandReading.Read(ctx.View, Parameters.Strength).Strength;
        var hide = h >= rule.HideThreshold; // forte: esconde força mostrando a menor
        if (Chance(ctx.Random, rule.InvertChance))
            hide = !hide;
        return hide ? lowest : highest;
    }

    // ---------------------------------------------------------------- Compras (01 §9.3)

    private BotDecision DrawFor(BotContext ctx, int seat)
    {
        var view = ctx.View;
        var r = HandReading.Read(view, Parameters.Strength);
        var draw = Parameters.DrawFor(ctx.Profile);

        HitDecision decision;
        if (r.Total == r.Limit)
        {
            decision = HitDecision.Stay;
        }
        else if (r.Total < r.Limit)
        {
            var threshold = draw.BustThreshold + (r.AnyValidEstimateAbove ? draw.EstBonus : 0.0);
            decision = r.PBust <= threshold ? HitDecision.Hit : HitDecision.Stay;
        }
        else
        {
            var over = Parameters.Draw.OverLimitHit;
            decision = r.Total - r.Limit <= over.MaxOver && r.PNeg >= over.MinPNeg ? HitDecision.Hit : HitDecision.Stay;
        }

        // Ruído ε: Hit ↔ Stay.
        if (Chance(ctx.Random, Parameters.NoiseEpsilon))
            decision = decision == HitDecision.Hit ? HitDecision.Stay : HitDecision.Hit;

        var you = view.You!;
        string? illegal = null;
        if (you.Folded || you.Stayed)
            illegal = "hitOrStay: o bot já desistiu ou já parou";
        else if (decision == HitDecision.Hit && view.DeckCount == 0)
            illegal = "hitOrStay: Hit com baralho vazio";

        return illegal is null
            ? new BotDecision(new HitOrStay(seat, view.TurnId, decision))
            : new BotDecision(new HitOrStay(seat, view.TurnId, HitDecision.Stay), true, illegal); // timeout = Stay (01 §7)
    }

    // ---------------------------------------------------------------- Apostas (01 §9.3)

    private BotDecision BetFor(BotContext ctx, int seat)
    {
        var view = ctx.View;
        if (ctx.Legal is not { } legal)
        {
            // Sem o objeto Legal não há como validar nada; a ação de timeout é a única segura.
            var timeout = TimeoutAction(view);
            return new BotDecision(new PlaceBet(seat, view.TurnId, timeout), true, "betting: turno de aposta sem Legal");
        }

        var cmd = ChooseBet(ctx, seat, legal);
        if (IsLegal(cmd, legal, out var why))
            return new BotDecision(cmd);

        var fallback = legal.CanCheck ? BetAction.Check : BetAction.Fold; // ação de timeout (01 §7)
        return new BotDecision(new PlaceBet(seat, view.TurnId, fallback), true, $"betting: {cmd.Action} {cmd.Amount} ilegal ({why})");
    }

    private PlaceBet ChooseBet(BotContext ctx, int seat, LegalActions legal)
    {
        var view = ctx.View;
        var you = view.You!;
        var p = Parameters.BettingFor(ctx.Profile);
        var h = HandReading.Read(view, Parameters.Strength).Strength;

        var currentBet = view.Players.Max(x => x.RoundContrib);
        var toCall = Math.Max(0, currentBet - you.RoundContrib);
        var potTotal = view.Players.Sum(x => x.HandContrib); // potes + apostas da rodada em curso (01 §9.2)
        var ante = view.Ante;

        PlaceBet Cmd(BetAction action, long? amount = null) => new(seat, view.TurnId, action, amount);

        // All-in por força: a linha mais exigente da tabela vale antes das outras.
        if (h >= p.AllInMinH && legal.AllInAmount is not null)
            return Cmd(BetAction.AllIn);

        if (toCall == 0)
        {
            var fraction = p.Bet.Where(t => h >= t.MinH).OrderByDescending(t => t.MinH).Select(t => (double?)t.PotFraction).FirstOrDefault();
            if (fraction is null && p.BluffBet is { } bluff && h < bluff.MaxH && Chance(ctx.Random, bluff.Chance))
                fraction = bluff.PotFraction;
            if (fraction is { } f)
                return Aggress(Cmd, you, legal, Round(f * potTotal, ante), legal.MinBet, BetAction.Bet);
            return Cmd(BetAction.Check);
        }

        // toCall > 0: aumentar → pagar → desistir.
        BetAction action;
        long? raiseTo = null;
        if (h >= p.Raise.MinH)
        {
            action = BetAction.Raise;
            raiseTo = Round(p.Raise.Multiplier * currentBet, ante);
        }
        else if (p.BluffRaise is { } bluffRaise && h < bluffRaise.MaxH
                 && ActiveOpponents(view) <= bluffRaise.MaxActiveOpponents && Chance(ctx.Random, bluffRaise.Chance))
        {
            action = BetAction.Raise;
            raiseTo = Round(bluffRaise.Multiplier * currentBet, ante);
        }
        else
        {
            var po = (double)toCall / (potTotal + toCall);
            action = h >= po + p.CallMargin ? BetAction.Call : BetAction.Fold;
        }

        // Ruído ε: Fold ↔ Call ↔ raise mínimo (nunca all-in aleatório).
        var noisy = false;
        if (Chance(ctx.Random, Parameters.NoiseEpsilon))
        {
            var callIsAllIn = legal.CallAmount >= you.Stack;
            var minRaiseOk = legal.MinRaiseTo is { } m && m < legal.MaxRaiseTo;
            switch (action)
            {
                case BetAction.Fold when !callIsAllIn:
                    action = BetAction.Call;
                    noisy = true;
                    break;
                case BetAction.Call:
                    var neighbours = new List<BetAction>(2) { BetAction.Fold };
                    if (minRaiseOk)
                        neighbours.Add(BetAction.Raise);
                    action = neighbours[ctx.Random.NextInt(neighbours.Count)];
                    raiseTo = action == BetAction.Raise ? legal.MinRaiseTo : null;
                    noisy = true;
                    break;
                case BetAction.Raise when !callIsAllIn:
                    action = BetAction.Call;
                    raiseTo = null;
                    noisy = true;
                    break;
            }
        }

        if (action == BetAction.Raise)
            return noisy
                ? Cmd(BetAction.Raise, raiseTo) // raise mínimo do ruído: sem a regra de comprometimento
                : Aggress(Cmd, you, legal, raiseTo!.Value, legal.MinRaiseTo, BetAction.Raise);
        return Cmd(action);
    }

    /// <summary>
    /// Bet/Raise com as regras de segurança de 01 §9.3: valor (já arredondado ao ante) limitado a
    /// <c>[mínimo legal, stack]</c>; se não há mínimo legal (stack curto ou ação fechada) ou se compromete
    /// mais que <c>allInStackCommitFraction</c> do stack, vira <c>AllIn</c> quando permitido.
    /// </summary>
    private PlaceBet Aggress(Func<BetAction, long?, PlaceBet> cmd, PlayerView you, LegalActions legal,
        long target, long? minLegal, BetAction action)
    {
        if (minLegal is not { } min || legal.MaxRaiseTo is not { } max)
        {
            // Não dá para apostar/aumentar o valor mínimo: o stack inteiro é a única agressão possível.
            if (legal.AllInAmount is { } allIn && allIn > legal.CallAmount)
                return cmd(BetAction.AllIn, null);
            return cmd(legal.CanCheck ? BetAction.Check : BetAction.Call, null);
        }

        var to = Math.Clamp(target, min, max);
        var added = to - you.RoundContrib;
        if (to >= max || added > Parameters.Betting.AllInStackCommitFraction * you.Stack)
            return cmd(BetAction.AllIn, null);
        return cmd(action, to);
    }

    /// <summary>Oponentes que ainda podem responder a um blefe: não desistentes e não all-in.</summary>
    private static int ActiveOpponents(SeatView view) => view.Players.Count(x => !x.IsYou && !x.Folded && !x.AllIn);

    /// <summary>Arredonda para o múltiplo do ante mais próximo (meio → para cima).</summary>
    private static long Round(double amount, long ante) =>
        (long)Math.Round(amount / ante, MidpointRounding.AwayFromZero) * ante;

    private static BetAction TimeoutAction(SeatView view)
    {
        var you = view.You!;
        return view.Players.Max(x => x.RoundContrib) > you.RoundContrib ? BetAction.Fold : BetAction.Check;
    }

    /// <summary>Mesmas regras de <c>BettingRound.Validate</c>, expressas só pelo objeto <c>Legal</c> (03 §3.5).</summary>
    public static bool IsLegal(PlaceBet cmd, LegalActions legal, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(legal);
        reason = cmd.Action switch
        {
            BetAction.Check when !legal.CanCheck => "check com toCall > 0",
            BetAction.Fold when !legal.CanFold => "fold com check possível (D-006)",
            BetAction.Call when legal.CallAmount == 0 => "nada a pagar",
            BetAction.AllIn when legal.AllInAmount is null => "all-in fechado por all-in incompleto",
            BetAction.Bet when legal.MinBet is null || cmd.Amount is null || cmd.Amount < legal.MinBet || cmd.Amount > legal.MaxRaiseTo
                => "valor de bet fora de [minBet, maxRaiseTo]",
            BetAction.Raise when legal.MinRaiseTo is null || cmd.Amount is null || cmd.Amount < legal.MinRaiseTo || cmd.Amount > legal.MaxRaiseTo
                => "valor de raise fora de [minRaiseTo, maxRaiseTo]",
            BetAction.Check or BetAction.Fold or BetAction.Call or BetAction.AllIn when cmd.Amount is not null
                => "amount só existe em bet/raise",
            _ => null,
        };
        return reason is null;
    }

    private static bool Chance(IRandomSource rng, double probability)
    {
        if (probability <= 0)
            return false;
        if (probability >= 1)
            return true;
        return rng.NextInt(ChanceResolution) < probability * ChanceResolution;
    }
}
