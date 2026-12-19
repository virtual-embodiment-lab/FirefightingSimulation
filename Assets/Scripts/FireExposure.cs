using System;
using System.Collections.Generic;
using Ignis;
using UnityEngine;

// A gameplay model in normalized units. Only the paths and fuel properties are
// serialized. The inspector forecast and the live scene run the same integrator.
[Serializable]
public sealed class FireExposure
{
    [Serializable]
    public struct Target
    {
        public FlammableObject fire;
        public int stage;
        public float duration;
    }

    [Serializable]
    public struct Path
    {
        public int from, to;
        public float metres, transfer;
        public int openings;
        public bool upstairs;
        public Vector3 localContact;
        public Vector3 localDoorway;
    }

    public List<Target> targets = new(); // index zero is the origin
    public List<Path> paths = new();
    public float earliest, horizon;
    public const float Step = 0.5f;

    public sealed class Simulation
    {
        private readonly FireExposure graph;
        private readonly float[] heat, age, output, strength, total, strongest;
        private readonly bool[] caught;
        private readonly int[] best;
        public float Seconds { get; private set; }

        public Simulation(FireExposure graph)
        {
            this.graph = graph;
            int n = graph.targets.Count;
            heat = new float[n];
            age = new float[n];
            output = new float[n];
            strength = new float[n];
            total = new float[n];
            strongest = new float[n];
            caught = new bool[n];
            best = new int[n];
        }

        public void SynchronizeClock(float seconds) => Seconds = seconds;
        public bool HasCaught(int index) => caught[index];
        public float Heat(int index) => heat[index];

        // A suppressed source stops contributing immediately. Its already burning
        // neighbours keep their own state, age and ability to ignite other fuel.
        public void Observe(int index, bool hasCaught, float power, float secondsBurning = 0f)
        {
            if (hasCaught && !caught[index])
            {
                caught[index] = true;
                age[index] = Mathf.Max(0f, secondsBurning);
            }
            strength[index] = Mathf.Clamp01(power);
        }

        public bool AnyBurning()
        {
            for (int i = 0; i < strength.Length; i++)
                if (strength[i] > 0 && age[i] < graph.targets[i].duration) return true;
            return false;
        }

        // Sample all sources before lighting any target. A newly lit chair cannot
        // ignite the rest of the room in the same tick, regardless of list order.
        public void Advance(Func<Path, float, bool> ignite)
        {
            Seconds += Step;
            for (int i = 0; i < caught.Length; i++)
            {
                total[i] = strongest[i] = output[i] = 0;
                best[i] = -1;
                if (!caught[i] || strength[i] <= 0) continue;
                age[i] += Step;
                float growth = Mathf.Clamp01(age[i] / 8f);
                float remaining = Mathf.Clamp01((graph.targets[i].duration - age[i]) / 10f);
                output[i] = strength[i] * growth * remaining;
            }
            for (int i = 0; i < graph.paths.Count; i++)
            {
                Path path = graph.paths[i];
                if (caught[path.to] || output[path.from] <= 0) continue;
                float amount = output[path.from] * path.transfer;
                total[path.to] += amount;
                if (amount <= strongest[path.to]) continue;
                strongest[path.to] = amount;
                best[path.to] = i;
            }

            for (int i = 1; i < caught.Length; i++)
            {
                if (caught[i]) continue;
                // Additional nearby fires reinforce the dominant one. A cluster of
                // tiny props has a bounded effect. Weak or absent heat dissipates.
                float incoming = strongest[i] + Mathf.Min(strongest[i], 0.24f * (total[i] - strongest[i]));
                // A distant ember cannot preserve all the heat built up by a
                // strong source. A hotter target also loses heat more quickly.
                float cooling = Mathf.Lerp(0.035f, 0.003f + 0.005f * heat[i], incoming / 0.01f);
                heat[i] = Mathf.Clamp01(heat[i] + (incoming - cooling) * Step);
                if (best[i] < 0 || heat[i] < 1f || incoming <= cooling || Seconds < graph.earliest) continue;
                if (ignite(graph.paths[best[i]], Seconds)) Observe(i, true, 1f);
            }
        }

        public void Cool(float seconds)
        {
            for (int i = 1; i < heat.Length; i++)
                if (!caught[i]) heat[i] = Mathf.Max(0f, heat[i] - 0.035f * seconds);
        }
    }

    // The baked graph is replaced as a unit on regeneration. Cache its
    // forecast so Inspector repaints and gizmos only transform the contacts.
    [NonSerialized] private List<(Path path, float time)> forecast;
    public void Forecast(Action<Path, float> onIgnition)
    {
        if (forecast != null)
        {
            foreach (var entry in forecast) onIgnition(entry.path, entry.time);
            return;
        }
        forecast = new();
        var simulation = new Simulation(this);
        simulation.Observe(0, true, 1f);
        bool Catch(Path path, float time)
        {
            forecast.Add((path, time));
            onIgnition(path, time);
            return true;
        }
        Func<Path, float, bool> ignite = Catch;
        while (simulation.Seconds + Step <= horizon && simulation.AnyBurning())
            simulation.Advance(ignite);
    }
}
