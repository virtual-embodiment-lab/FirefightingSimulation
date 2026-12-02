#if OAVA_IGNIS
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Ignis
{
    public class ParticleExtinguish : MonoBehaviour
    {
        [Tooltip("Select the desired fire profiles these particles can extinquish")]
        public FireProfileController.FireProfile currentProfile = FireProfileController.FireProfile.ClassA;

        [Tooltip("How large area can one particle extinquish")]
        public float particleExtinquishRadius = 0.1f;

        [Tooltip("How much the area is incremented if new area is not hit. (simulates water puddling/sliding on ground)")]
        public float incrementalPower = 0.0005f;

        private ParticleSystem part;
        private List<ParticleCollisionEvent> collisionEvents;
        private Spray parentSpray;
        private SpraySync parentSpraySync;

        void Start()
        {
            part = GetComponent<ParticleSystem>();
            collisionEvents = new List<ParticleCollisionEvent>();
            parentSpray = GetComponentInParent<Spray>();
            parentSpraySync = GetComponentInParent<SpraySync>();
        }

        void OnParticleCollision(GameObject other)
        {
            int numCollisionEvents = part.GetCollisionEvents(other, collisionEvents);

            Ignis.FlammableObject flamObj = other.GetComponentInParent<Ignis.FlammableObject>();
            FireProfileController profile = other.GetComponentInParent<FireProfileController>();

            if (flamObj)
            {
                // Steam is visual only, so every client makes its own where its copy
                // of the water lands. The water plays on every client (SpraySync), so
                // everyone sees steam at the stream, with no network traffic.
                EmitImpactSteam(flamObj, profile, numCollisionEvents);

                // NETWORKING GATE: particle collisions run locally on every client, but
                // only the fire's authority (NetworkedFireState owner) may turn them into
                // permanent extinguish progress. Fires without NetworkedFireState keep
                // the legacy local behavior. This prevents divergent fire states.
                if (!NetworkedFireState.LocalClientMayAffectFire(flamObj))
                    return;

                // Default to 100% power if there is no custom profile controller attached
                float powerMultiplier = 1f;

                bool compatible = profile != null && (parentSpray != null
                    ? parentSpray.CanExtinguish(profile)
                    : profile.CanBeExtinguishedBy(currentProfile));

                // Use the same compatibility rule as network authority raycasts
                // and local visual prediction.
                if (compatible)
                {
                    // Ping the controller. If temp > 0, it returns a heavily nerfed multiplier.
                    powerMultiplier = profile.ProcessWaterHit(numCollisionEvents);

                    // A networked fire advances its extinguish area once, on its
                    // authority, through NetworkedFireState.ApplySprayHits(). Particle
                    // collisions still drive the profile's temperature mechanic, but
                    // must not apply a second copy of the extinguish-area change.
                    bool centralizedNetworkExtinguish = parentSpraySync != null &&
                        flamObj.GetComponent<NetworkedFireState>() != null;
                    if (centralizedNetworkExtinguish)
                    {
                        if (powerMultiplier == 1f)
                            profile.readyForSmolder = true;
                        return;
                    }

                    int i = 0;
                    while (i < numCollisionEvents)
                    {
                        Vector3 pos = collisionEvents[i].intersection;

                        // Apply the multiplier to BOTH the starting radius and the increment
                        float effectiveRadius = particleExtinquishRadius * powerMultiplier;
                        float effectiveIncrement = incrementalPower * powerMultiplier;

                        // Only process the visual extinguish if the fire is taking damage
                        if (powerMultiplier > 0f)
                        {
                            flamObj.IncrementalExtinguish(pos, effectiveRadius, effectiveIncrement);
                            if (powerMultiplier == 1f && profile != null)
                            {
                                Debug.Log("Calling incremental extinguish for final extinguish at full power");
                                // Notify the profile that the final extinguish phase has started
                                profile.readyForSmolder = true;
                            }
                        }
                        i++;
                    }
                }

            }
        }

        /// <summary>
        /// Puffs suppression steam where this frame's water hits a burning fire it can
        /// put out. SuppressionSteam spaces the puffs out, so one random hit per call
        /// is enough, and picking it at random spreads the steam over where the
        /// stream lands. Reads the fire's state without changing it, so it is safe on
        /// clients that are not the fire's authority.
        /// </summary>
        private void EmitImpactSteam(FlammableObject flamObj, FireProfileController profile, int numCollisionEvents)
        {
            if (numCollisionEvents <= 0 || parentSpray == null || !parentSpray.ProducesImpactSteam)
                return;
            if (!flamObj.onFire || flamObj.IsExtinguished() || flamObj.hasBurnedOut())
                return;
            if (profile != null && (!parentSpray.CanExtinguish(profile) || profile.GetCurrentExtinguishPowerMultiplier() <= 0f))
                return;

            Vector3 pos = collisionEvents[Random.Range(0, numCollisionEvents)].intersection;
            SuppressionSteam.EmitAt(flamObj, pos);
        }
    }
}
#endif
