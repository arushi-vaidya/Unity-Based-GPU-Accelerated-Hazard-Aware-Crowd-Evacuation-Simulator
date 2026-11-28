
using UnityEngine;

public class HazardController : MonoBehaviour
{
    [Header("Hazard Effects")]
    public GameObject fireEffect;
    public GameObject smokeEffect;

    [Header("Controls")]
    public KeyCode activationKey = KeyCode.F;
    public KeyCode deactivationKey = KeyCode.G;

    public void ActivateHazard()
    {
        PlayEffect(fireEffect);
        PlayEffect(smokeEffect);

        Debug.Log($"{gameObject.name} activated!");
    }

    public void DeactivateHazard()
    {
        StopEffect(fireEffect);
        StopEffect(smokeEffect);

        Debug.Log($"{gameObject.name} deactivated!");
    }

    private void PlayEffect(GameObject effect)
    {
        if (effect == null)
            return;

        effect.SetActive(true);

        ParticleSystem[] systems =
            effect.GetComponentsInChildren<ParticleSystem>(true);

        foreach (ParticleSystem ps in systems)
        {
            ps.Play(true);
        }
    }

    private void StopEffect(GameObject effect)
    {
        if (effect == null)
            return;

        ParticleSystem[] systems =
            effect.GetComponentsInChildren<ParticleSystem>(true);

        foreach (ParticleSystem ps in systems)
        {
            ps.Stop(
                true,
                ParticleSystemStopBehavior.StopEmittingAndClear
            );
        }

        effect.SetActive(false);
    }

    private void Update()
    {
        if (Input.GetKeyDown(activationKey))
        {
            ActivateHazard();
        }

        if (Input.GetKeyDown(deactivationKey))
        {
            DeactivateHazard();
        }
    }
}
