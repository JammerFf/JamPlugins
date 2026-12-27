using System.Numerics;

namespace JTweaks.Hair;

/// <summary>Optional experimental edits to existing back-hair constraints, not a live mesh solver.</summary>
public static class HairNativeVariants
{
    public sealed record Options(bool SegmentCapsules = false, bool WiderSwing = false,
        bool ReduceAnimationPull = false, bool LighterHair = false, bool MoreSolverPasses = false,
        bool ReleaseFixedLength = false, bool PinExistingAnchor = false);

    public sealed record Result(byte[] Bytes, int ChangedSimulators, int ChangedChains, int ChangedNodes,
        int AddedPins, string[] Notes);
    public sealed record Summary(int BackChains, int SpineAnchors, bool CanPin, bool CanReleaseLength);

    private static PhybFile Strict(byte[] bytes)
    {
        var file = PhybFile.Parse(bytes);
        if (!file.ToBytes().AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Physics file does not round-trip exactly; experiments skipped.");
        return file;
    }

    private static bool IsSpine(string bone) => bone is "j_sebo_a" or "j_sebo_b" or "j_sebo_c";
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool Free(PhybSimulator sim, int c, int n) =>
        n > 0 && !sim.Pins.Any(p => p.Chain == c && p.Node == n);

    // Every named node must be present in the actual active hair model. Do not select
    // front, tail, ear or other unknown groups even if some bone names overlap.
    private static bool Eligible(PhybSimulator sim, PhybChain chain, HashSet<string> bones) =>
        sim.Group is 4 or 23 && (sim.Flags & PhybSimulatorFlags.Simulating) != 0 &&
        chain.Type is 0 or 1 && chain.Nodes.Count >= 2 &&
        !chain.Nodes[0].Bone.IsEmpty && chain.Nodes.All(n =>
            n.Bone.IsEmpty || (!IsSpine(n.Bone.Text) && bones.Contains(n.Bone.Text)));

    private static bool WholeSimulator(PhybSimulator sim, HashSet<string> bones) =>
        sim.Chains.Count > 0 && sim.Chains.All(c => Eligible(sim, c, bones));

    private static bool Anchor(PhybSimulator sim, PhybAttract a, int c, PhybChain chain) =>
        a.Chain == c && a.Node > 0 && a.Node < chain.Nodes.Count && Free(sim, c, a.Node) &&
        IsSpine(a.Bone.Text) && Finite(a.Offset) && float.IsFinite(a.Stiffness) && a.Stiffness > 0;

    private static bool Simple(PhybSimulator sim, HashSet<string> bones) =>
        WholeSimulator(sim, bones) && sim.Pins.Count == 0 && sim.Connectors.Count == 0 &&
        sim.Springs.Count == 0 && sim.PostAlignments.Count == 0 &&
        sim.CollisionConnectors.Count == 0;

    private static bool CanRelease(PhybFile file, PhybSimulator sim, HashSet<string> bones) =>
        file.Extension is null && Simple(sim, bones) &&
        (sim.Flags & PhybSimulatorFlags.FixedLength) != 0 &&
        sim.Chains.Select((chain, c) => (chain, c)).Any(x =>
            sim.Attracts.Any(a => Anchor(sim, a, x.c, x.chain)));

    // Copy an original torso-relative target for ONE movable named bone only.
    // The animation-controlled root and unnamed tip must never be pinned.
    private static PhybAttract? PinCandidate(PhybFile file, PhybSimulator sim, HashSet<string> bones)
    {
        if (file.Extension is not null || !Simple(sim, bones)) return null;
        return sim.Attracts.Where(a => a.Chain >= 0 && a.Chain < sim.Chains.Count &&
            Anchor(sim, a, a.Chain, sim.Chains[a.Chain]) &&
            !sim.Chains[a.Chain].Nodes[a.Node].Bone.IsEmpty &&
            sim.Attracts.Count(other => other.Chain == a.Chain && other.Node == a.Node) == 1)
            .OrderBy(a => a.Node).ThenByDescending(a => a.Stiffness).FirstOrDefault();
    }

    public static Summary Inspect(byte[] hair, string[] modelBones)
    {
        var file = Strict(hair);
        var bones = modelBones.ToHashSet(StringComparer.Ordinal);
        int chains = 0, anchors = 0;
        bool pin = false, release = false;
        foreach (var sim in file.Simulators)
        {
            for (int c = 0; c < sim.Chains.Count; c++)
            {
                var chain = sim.Chains[c];
                if (!Eligible(sim, chain, bones)) continue;
                chains++;
                anchors += sim.Attracts.Count(a => Anchor(sim, a, c, chain));
            }
            pin |= PinCandidate(file, sim, bones) is not null;
            release |= CanRelease(file, sim, bones);
        }
        return new Summary(chains, anchors, pin, release);
    }

    public static Result Apply(byte[] hair, string[] modelBones, Options? options = null)
    {
        options ??= new Options();
        var file = Strict(hair);
        var bones = modelBones.ToHashSet(StringComparer.Ordinal);
        var notes = new List<string>();
        int simulators = 0, chains = 0, nodes = 0, pins = 0, capsules = 0, swings = 0,
            pulls = 0, lighter = 0, passes = 0, releases = 0;
        foreach (var sim in file.Simulators)
        {
            var changedChains = new HashSet<int>();
            var changedNodes = new HashSet<(int, int)>();
            bool changed = false;
            var candidate = options.PinExistingAnchor ? PinCandidate(file, sim, bones) : null;
            bool release = options.ReleaseFixedLength && CanRelease(file, sim, bones);
            if (options.MoreSolverPasses && WholeSimulator(sim, bones) &&
                sim.ConstraintLoop is >= 1 and < 4 && sim.CollisionLoop >= 1)
            {
                sim.ConstraintLoop = 4;
                sim.CollisionLoop = Math.Max(sim.CollisionLoop, (short)4);
                passes++; changed = true;
            }
            else if (options.MoreSolverPasses && WholeSimulator(sim, bones) &&
                sim.ConstraintLoop >= 1 && sim.CollisionLoop is >= 1 and < 4)
            {
                sim.CollisionLoop = 4;
                passes++; changed = true;
            }
            for (int c = 0; c < sim.Chains.Count; c++)
            {
                var chain = sim.Chains[c];
                if (!Eligible(sim, chain, bones)) continue;
                if (options.SegmentCapsules && chain.Type == 0)
                {
                    chain.Type = 1;
                    capsules++; changedChains.Add(c);
                }
                for (int n = 1; n < chain.Nodes.Count; n++)
                {
                    if (!Free(sim, c, n)) continue;
                    var node = chain.Nodes[n];
                    bool nodeChanged = false;
                    if (options.WiderSwing && float.IsFinite(node.ConeMaxAngle) &&
                        node.ConeMaxAngle > 0 && node.ConeMaxAngle < MathF.PI)
                    {
                        node.ConeMaxAngle = MathF.Min(MathF.PI, node.ConeMaxAngle + MathF.PI / 9);
                        swings++; nodeChanged = true;
                    }
                    if (options.ReduceAnimationPull && float.IsFinite(node.AttractByAnimation) &&
                        node.AttractByAnimation > 0)
                    {
                        node.AttractByAnimation *= 0.25f;
                        pulls++; nodeChanged = true;
                    }
                    if (options.LighterHair && float.IsFinite(node.GravityScale) && node.GravityScale > 0)
                    {
                        node.GravityScale *= 0.35f;
                        lighter++; nodeChanged = true;
                    }
                    if (nodeChanged)
                    {
                        changedNodes.Add((c, n)); changedChains.Add(c);
                    }
                }
            }
            if (release)
            {
                sim.Flags &= ~PhybSimulatorFlags.FixedLength;
                releases++; changed = true;
            }
            if (candidate is not null)
            {
                sim.Pins.Add(new PhybPin
                {
                    Bone = candidate.Bone, Offset = candidate.Offset,
                    Chain = candidate.Chain, Node = candidate.Node,
                });
                pins++; changedChains.Add(candidate.Chain); changedNodes.Add((candidate.Chain, candidate.Node));
            }
            chains += changedChains.Count; nodes += changedNodes.Count;
            if (changed || changedChains.Count > 0) simulators++;
        }
        if (options.SegmentCapsules) notes.Add($"Segment capsules: {capsules} chain(s) converted.");
        if (options.WiderSwing) notes.Add($"Wider swing (+20 degrees capped at 180): {swings} moving node(s).");
        if (options.ReduceAnimationPull) notes.Add($"Animation pull reduced to 25%: {pulls} moving node(s).");
        if (options.LighterHair) notes.Add($"Gravity scale reduced to 35%: {lighter} moving node(s).");
        if (options.MoreSolverPasses) notes.Add($"Solver loops raised to at least 4: {passes} whole back-hair simulator(s).");
        if (options.ReleaseFixedLength) notes.Add($"Fixed length released: {releases} compatible simulator(s). May stretch or collapse hair.");
        if (options.PinExistingAnchor) notes.Add($"Experimental exact existing spine pin: {pins} simulator(s). May make hair stiff or distort it.");
        if (simulators == 0)
            return new Result((byte[])hair.Clone(), 0, 0, 0, 0, notes.ToArray());
        var bytes = file.ToBytes();
        _ = Strict(bytes);
        return new Result(bytes, simulators, chains, nodes, pins, notes.ToArray());
    }
}
