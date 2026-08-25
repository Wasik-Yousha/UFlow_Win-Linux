namespace UFlow.Core;

/// <summary>Dictation session phases, in contract order.</summary>
public enum DictationPhase
{
    /// <summary>No session. Capture is closed, nothing pending.</summary>
    Idle,
    /// <summary>Mic is live and buffering samples.</summary>
    Recording,
    /// <summary>Capture stopped; model work and/or injection pending.</summary>
    Transcribing,
}
