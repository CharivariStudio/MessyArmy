using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>Evaluates authored conditions about a subject.</summary>
public sealed class ConditionEvaluator
{
    private readonly SimWorld _world;

    internal ConditionEvaluator(SimWorld world) => _world = world;

    /// <summary>True for a null condition (nothing required).</summary>
    public bool Evaluate(ConditionDef? condition, SimHost subject) => condition switch
    {
        null => true,
        AllOf all => all.Items.All(c => Evaluate(c, subject)),
        Not not => !Evaluate(not.Inner, subject),
        LevelIn level => InLevel(level, subject),
        Recruited recruited => recruited.AnyOf.Any(f => _world.Factions[f.Index].Recruited),
        IsInChain chain => subject.IsInChain(chain.AnyOf),
        Held => _world.IsHeld(subject),
        _ => throw new NotSupportedException($"condition {condition.GetType().Name} is not evaluated yet"),
    };

    private bool InLevel(LevelIn condition, SimHost subject)
    {
        var host = _world.ScopeHost(subject, condition.Scope);
        return _world.States.LevelOf(host, condition.State) is { } level &&
               level >= condition.MinLevel && level <= condition.MaxLevel;
    }
}
