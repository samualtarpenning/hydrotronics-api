namespace Hydrotronics.Application.Safety;

public enum LatchAckOutcome
{
    Cleared,
    AlreadyCleared,
    InputTripped,
    InputUnknown,
    ClearInProgress,
    KeyReuse,
    MissingKey,
    NotFound
}

public sealed record LatchAckDecision(LatchAckOutcome Outcome, bool Replayed);

public static class LatchAck
{
    public static LatchAckDecision Decide(
        bool found,
        string state,
        bool inputKnown,
        bool inputActive,
        bool deviceOffline,
        string? commandId,
        string? previousCommandId,
        string? fingerprint,
        string? previousFingerprint,
        string? previousOutcome)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return new LatchAckDecision(LatchAckOutcome.MissingKey, false);
        }

        if (!found)
        {
            return new LatchAckDecision(LatchAckOutcome.NotFound, false);
        }

        if (previousCommandId == commandId)
        {
            if (previousFingerprint != fingerprint)
            {
                return new LatchAckDecision(LatchAckOutcome.KeyReuse, false);
            }

            return new LatchAckDecision(previousOutcome switch
            {
                "cleared" => LatchAckOutcome.AlreadyCleared,
                "input_state_unknown" => LatchAckOutcome.InputUnknown,
                "clear_in_progress" => LatchAckOutcome.ClearInProgress,
                "key_reuse" => LatchAckOutcome.KeyReuse,
                _ => LatchAckOutcome.InputTripped
            }, true);
        }

        if (state == "cleared")
        {
            return new LatchAckDecision(LatchAckOutcome.AlreadyCleared, true);
        }

        if (state == "clearing" && previousCommandId != commandId)
        {
            return new LatchAckDecision(LatchAckOutcome.ClearInProgress, false);
        }

        if (deviceOffline || !inputKnown)
        {
            return new LatchAckDecision(LatchAckOutcome.InputUnknown, false);
        }

        if (inputActive)
        {
            return new LatchAckDecision(LatchAckOutcome.InputTripped, false);
        }

        return new LatchAckDecision(LatchAckOutcome.Cleared, false);
    }
}
