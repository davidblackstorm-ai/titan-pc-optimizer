namespace VoltMachyne.Titan.Core.Safeguard;

/// <summary>Risk classification of a planned action. <see cref="Blocked"/> actions are never executed.</summary>
public enum RiskLevel
{
    Safe = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Blocked = 4,
}
