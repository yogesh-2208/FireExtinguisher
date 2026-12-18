using System.Collections.Generic;
using UnityEngine;

public class ExtinguisherNozzle : MonoBehaviour
{
    [SerializeField] private ParticleSystem sprayParticles;
    [SerializeField] private float sprayRange = 3.5f;
    [SerializeField] private float sprayRadius = 0.35f;
    [SerializeField] private LayerMask fireLayer = ~0; // Set to your Fire layer in Inspector

    private bool isSpraying = false;
    private readonly HashSet<ExtinguishableFire> hitFires = new HashSet<ExtinguishableFire>();

    public bool IsSpraying => isSpraying;
    public Transform SprayOrigin => sprayParticles != null ? sprayParticles.transform : transform;

    private void Awake()
    {
        if (sprayParticles == null)
        {
            sprayParticles = GetComponentInChildren<ParticleSystem>();
        }
    }

    public void SetSpraying(bool active)
    {
        isSpraying = active;

        if (sprayParticles != null)
        {
            if (active && !sprayParticles.isPlaying) sprayParticles.Play();
            else if (!active && sprayParticles.isPlaying) sprayParticles.Stop();
        }
    }

    private void Update()
    {
        if (!isSpraying) return;

        Transform castTransform = sprayParticles != null ? sprayParticles.transform : transform;

        // SphereCast along the spray particle emitter's +Z axis so physics hits match the visual spray
        RaycastHit[] hits = Physics.SphereCastAll(
            castTransform.position,
            sprayRadius,
            castTransform.forward,
            sprayRange,
            fireLayer,
            QueryTriggerInteraction.Collide
        );

        hitFires.Clear();
        foreach (RaycastHit hit in hits)
        {
            ExtinguishableFire fire = hit.collider.GetComponentInParent<ExtinguishableFire>();
            if (fire == null)
            {
                fire = hit.collider.GetComponentInChildren<ExtinguishableFire>();
            }

            if (fire != null && hitFires.Add(fire))
            {
                fire.ApplyExtinguisher(Time.deltaTime);
            }
        }
    }
}