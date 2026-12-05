namespace Limiar.Contracts;

/// <summary>Serializados em camelCase (`allIn`, `sessionReplaced`) por <see cref="ContractJson"/>.</summary>
public enum BetAction { Check, Call, Bet, Raise, AllIn, Fold }

public enum HitDecision { Hit, Stay }

public enum SeatStatus { Empty, Waiting, Active, Folded, Stayed, AllIn, SittingOut }

public enum CardOrigin { Reveal, Hit, Showdown }

public enum HitPhaseEndReason { AllStayed, DeckEmpty }

public enum RemovalReason { Afk, Left, Broke, SessionReplaced }
