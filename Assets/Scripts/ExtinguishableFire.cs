using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

public class ExtinguishableFire : MonoBehaviour
{
    [Header("Fire Components")]
    [SerializeField] private ParticleSystem flameParticles;
    [SerializeField] private ParticleSystem smokeParticles;
    [SerializeField] private Light fireLight;
    [SerializeField] private bool controlAllChildParticles = true;

    [Header("Extinguish Settings")]
    [SerializeField] private float maxHealth = 100f;
    [SerializeField] private float extinguishSpeed = 35f; // Health lost per second of spraying
    [SerializeField] private float regrowthSpeed = 5f;    // Optional slow regrowth if not fully out
    [SerializeField] private bool canRegrow = true;

    [Header("Events")]
    [SerializeField] private UnityEvent onExtinguished;

    private struct ParticleSystemState
    {
        public ParticleSystem system;
        public float initialRateMultiplier;
        public float initialStartSizeMultiplier;
        public Vector3 initialLocalScale;
        public bool isChildTransform;
        public bool hasInfiniteLifetime;
    }

    private struct LightState
    {
        public Light light;
        public float initialIntensity;
    }

    private struct AudioSourceState
    {
        public AudioSource source;
        public float initialVolume;
    }

    private readonly List<ParticleSystemState> particleStates = new List<ParticleSystemState>();
    private readonly List<LightState> lightStates = new List<LightState>();
    private readonly List<AudioSourceState> audioStates = new List<AudioSourceState>();

    private float currentHealth;
    private bool isExtinguished = false;

    public bool IsExtinguished => isExtinguished;
    public float NormalizedHealth => maxHealth > 0f ? currentHealth / maxHealth : 0f;

    private void Start()
    {
        currentHealth = maxHealth;

        if (flameParticles == null)
        {
            flameParticles = GetComponent<ParticleSystem>();
        }

        RegisterParticleSystem(flameParticles);
        RegisterParticleSystem(smokeParticles);

        if (controlAllChildParticles)
        {
            ParticleSystem[] childSystems = GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < childSystems.Length; i++)
            {
                RegisterParticleSystem(childSystems[i]);
            }
        }

        RegisterLight(fireLight);
        RegisterAudioSource(GetComponent<AudioSource>());
        if (controlAllChildParticles)
        {
            Light[] childLights = GetComponentsInChildren<Light>(true);
            for (int i = 0; i < childLights.Length; i++)
            {
                RegisterLight(childLights[i]);
            }

            AudioSource[] childAudioSources = GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < childAudioSources.Length; i++)
            {
                RegisterAudioSource(childAudioSources[i]);
            }
        }
    }

    private void Update()
    {
        if (isExtinguished) return;

        // Slowly recover if partially sprayed and allowed to regrow
        if (canRegrow && currentHealth < maxHealth)
        {
            currentHealth = Mathf.MoveTowards(currentHealth, maxHealth, regrowthSpeed * Time.deltaTime);
            UpdateFireVisuals();
        }
    }

    public void ApplyExtinguisher(float deltaTime)
    {
        if (isExtinguished) return;

        currentHealth -= extinguishSpeed * deltaTime;
        currentHealth = Mathf.Clamp(currentHealth, 0f, maxHealth);
        UpdateFireVisuals();

        if (currentHealth <= 0f)
        {
            isExtinguished = true;

            for (int i = 0; i < particleStates.Count; i++)
            {
                ParticleSystemState state = particleStates[i];
                if (state.system != null)
                {
                    // Infinite-lifetime burst particles (e.g. Fire Quad) never expire via StopEmitting alone
                    ParticleSystemStopBehavior stopBehavior = state.hasInfiniteLifetime
                        ? ParticleSystemStopBehavior.StopEmittingAndClear
                        : ParticleSystemStopBehavior.StopEmitting;
                    state.system.Stop(true, stopBehavior);
                }
            }

            for (int i = 0; i < lightStates.Count; i++)
            {
                if (lightStates[i].light != null)
                {
                    lightStates[i].light.enabled = false;
                }
            }

            for (int i = 0; i < audioStates.Count; i++)
            {
                if (audioStates[i].source != null)
                {
                    audioStates[i].source.volume = 0f;
                    audioStates[i].source.Stop();
                }
            }

            onExtinguished?.Invoke();
        }
    }

    private void UpdateFireVisuals()
    {
        float ratio = maxHealth > 0f ? currentHealth / maxHealth : 0f;
        float sizeScale = Mathf.Lerp(0.15f, 1f, ratio);

        for (int i = 0; i < particleStates.Count; i++)
        {
            ParticleSystemState state = particleStates[i];
            if (state.system == null) continue;

            var emission = state.system.emission;
            emission.rateOverTimeMultiplier = state.initialRateMultiplier * ratio;

            var main = state.system.main;
            main.startSizeMultiplier = state.initialStartSizeMultiplier * sizeScale;

            // Keep root collider scale untouched while shrinking child VFX layers (including active burst particles)
            if (state.isChildTransform)
            {
                state.system.transform.localScale = state.initialLocalScale * ratio;
            }
        }

        float flicker = Mathf.PerlinNoise(Time.time * 8f, 0f) * 0.2f + 0.9f;
        for (int i = 0; i < lightStates.Count; i++)
        {
            LightState state = lightStates[i];
            if (state.light != null)
            {
                state.light.intensity = state.initialIntensity * ratio * flicker;
            }
        }

        for (int i = 0; i < audioStates.Count; i++)
        {
            AudioSourceState state = audioStates[i];
            if (state.source != null)
            {
                state.source.volume = state.initialVolume * ratio;
            }
        }
    }

    private void RegisterParticleSystem(ParticleSystem ps)
    {
        if (ps == null) return;

        for (int i = 0; i < particleStates.Count; i++)
        {
            if (particleStates[i].system == ps) return;
        }

        var main = ps.main;
        float maxLife = main.startLifetime.constantMax;
        bool isInfinite = float.IsInfinity(maxLife) || maxLife > 60f;

        particleStates.Add(new ParticleSystemState
        {
            system = ps,
            initialRateMultiplier = ps.emission.rateOverTimeMultiplier,
            initialStartSizeMultiplier = main.startSizeMultiplier,
            initialLocalScale = ps.transform.localScale,
            isChildTransform = ps.transform != transform,
            hasInfiniteLifetime = isInfinite
        });
    }

    private void RegisterLight(Light lightComponent)
    {
        if (lightComponent == null) return;

        for (int i = 0; i < lightStates.Count; i++)
        {
            if (lightStates[i].light == lightComponent) return;
        }

        lightStates.Add(new LightState
        {
            light = lightComponent,
            initialIntensity = lightComponent.intensity
        });
    }

    private void RegisterAudioSource(AudioSource audioSource)
    {
        if (audioSource == null) return;

        for (int i = 0; i < audioStates.Count; i++)
        {
            if (audioStates[i].source == audioSource) return;
        }

        audioStates.Add(new AudioSourceState
        {
            source = audioSource,
            initialVolume = audioSource.volume
        });
    }
}