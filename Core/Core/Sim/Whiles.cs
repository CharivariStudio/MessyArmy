using System.Runtime.CompilerServices;
using Messy.Core.Defs;

namespace Messy.Core.Sim;

/// <summary>
/// Applies `while` grants: each `while` whose condition holds for a subject grants its traits to
/// the host its scope names; when no subject holds it any more, the grant is removed. A grant to
/// the same host from the same `while` is applied once, however many subjects hold it.
///
/// Subjects come from providers. Core provides each entity with the `while` lists of its chain
/// and the `while` of every state whose stat it has; other systems add theirs (slots: items).
/// </summary>
public sealed class WhileSystem
{
    private readonly SimWorld _world;
    private readonly List<Func<SimWorld, IEnumerable<(WhileDef While, SimHost Subject)>>> _providers = new();
    private readonly Dictionary<GrantKey, int> _active = new();
    private int _nextGrant = 1;

    internal WhileSystem(SimWorld world)
    {
        _world = world;
        _providers.Add(Authored);
    }

    public int ActiveGrants => _active.Count;

    public void AddProvider(Func<SimWorld, IEnumerable<(WhileDef While, SimHost Subject)>> provider) =>
        _providers.Add(provider);

    internal void Refresh()
    {
        var wanted = new List<GrantKey>();
        var seen = new HashSet<GrantKey>();
        foreach (var provider in _providers)
        foreach (var (def, subject) in provider(_world))
        {
            if (!_world.Conditions.Evaluate(def.When, subject)) continue;
            var key = new GrantKey(def, _world.ScopeHost(subject, def.Scope));
            if (seen.Add(key)) wanted.Add(key);
        }

        foreach (var (key, grant) in _active.Where(a => !seen.Contains(a.Key)).ToList())
        {
            key.Target.Modifiers.RemoveFrom(new ModifierSource(ModifierOrigin.Grant, grant));
            key.Target.Ungrant(grant);
            _active.Remove(key);
        }

        foreach (var key in wanted)
        {
            if (_active.ContainsKey(key) || key.Target is SimEntity { Alive: false }) continue;
            var grant = _nextGrant++;
            _active[key] = grant;
            foreach (var trait in key.While.Grants.All)
            {
                if (trait is ModifiersDef modifiers)
                    foreach (var m in modifiers.Items)
                        key.Target.Modifiers.Add(new Modifier(_world.StatIds[m.Stat], m.Flat, m.Percent,
                            new ModifierSource(ModifierOrigin.Grant, grant)));
                else
                    key.Target.Grant(grant, trait);
            }
        }
    }

    private static IEnumerable<(WhileDef, SimHost)> Authored(SimWorld world)
    {
        var states = world.Defs.States;
        var stateStats = states.Select(s => world.StatIds[s.Stat]).ToArray();
        foreach (var entity in world.Entities)
        {
            for (SimHost? h = entity; h is not null; h = h.Parent)
                if (h.Authored.Get<WhileListDef>() is { } list)
                    foreach (var w in list.Items)
                        yield return (w, entity);
            for (var s = 0; s < states.Count; s++)
                if (entity.HasStat(stateStats[s]))
                    foreach (var w in states[s].While)
                        yield return (w, entity);
        }
    }

    /// <summary>A `while` (by reference: two identical ones elsewhere are different) and its target.</summary>
    private readonly struct GrantKey(WhileDef def, SimHost target) : IEquatable<GrantKey>
    {
        public WhileDef While { get; } = def;
        public SimHost Target { get; } = target;

        public bool Equals(GrantKey other) => ReferenceEquals(While, other.While) && ReferenceEquals(Target, other.Target);
        public override bool Equals(object? obj) => obj is GrantKey other && Equals(other);
        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(While), RuntimeHelpers.GetHashCode(Target));
    }
}
