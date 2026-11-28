
using UnityEngine;
using UnityEngine.AI;

public class HazardDetection : MonoBehaviour
{
    [Header("Detection Settings")]
    public float detectionRadius = 5f;
    public float avoidanceDistance = 5f;
    public float checkInterval = 0.5f;

    private NavMeshAgent agent;
    private AgentEvacuation evacuation;
    private ExitManager exitManager;

    private float nextCheckTime;
    private HazardController currentHazard;
    private Transform lastAttemptedExit;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        evacuation = GetComponent<AgentEvacuation>();
        exitManager = FindFirstObjectByType<ExitManager>();
    }

    void Update()
    {
        if (agent == null || !agent.isOnNavMesh)
            return;

        if (Time.time < nextCheckTime)
            return;

        nextCheckTime = Time.time + checkInterval;

        HazardController nearestHazard = FindNearestActiveFire();

        if (nearestHazard != null)
        {
            currentHazard = nearestHazard;
            HandleFireEncounter(nearestHazard);
        }
        else
        {
            currentHazard = null;
            lastAttemptedExit = null;
        }
    }

    private HazardController FindNearestActiveFire()
    {
        HazardController nearest = null;
        float nearestDistance = detectionRadius;

        HazardController[] hazards =
            FindObjectsByType<HazardController>(
                FindObjectsSortMode.None);

        foreach (HazardController hazard in hazards)
        {
            if (hazard == null || !IsFireActive(hazard))
                continue;

            float distance = Vector3.Distance(
                transform.position, hazard.transform.position);

            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = hazard;
            }
        }

        return nearest;
    }

    private void HandleFireEncounter(HazardController hazard)
    {
        if (exitManager == null)
            exitManager = FindFirstObjectByType<ExitManager>();

        if (evacuation == null || exitManager == null)
        {
            MoveAwayFromFire(hazard);
            return;
        }

        Transform currentExit = evacuation.exitDestination;

        // Try the exit other than the current destination.
        Transform otherExit = exitManager.GetOtherSafeExit(
            transform.position, currentExit);

        if (otherExit != null)
        {
            evacuation.exitDestination = otherExit;
            lastAttemptedExit = otherExit;

            agent.isStopped = false;
            agent.SetDestination(otherExit.position);

            Debug.Log(name + " encountered " + hazard.name +
                      " and switched to " + otherExit.name);

            return;
        }

        // If no other safe exit exists, retreat and retry next check.
        MoveAwayFromFire(hazard);
    }

    private void MoveAwayFromFire(HazardController hazard)
    {
        Vector3 away =
            transform.position - hazard.transform.position;

        away.y = 0f;

        if (away.sqrMagnitude < 0.01f)
            away = -transform.forward;

        Vector3 candidate = transform.position +
            away.normalized * avoidanceDistance;

        if (NavMesh.SamplePosition(
            candidate, out NavMeshHit hit,
            avoidanceDistance, NavMesh.AllAreas))
        {
            NavMeshPath path = new NavMeshPath();

            if (NavMesh.CalculatePath(
                transform.position, hit.position,
                NavMesh.AllAreas, path) &&
                path.status == NavMeshPathStatus.PathComplete)
            {
                agent.isStopped = false;
                agent.SetDestination(hit.position);
            }
        }

        Debug.LogWarning(
            name + " found no safe alternative exit; retreating from fire.");
    }

    private bool IsFireActive(HazardController hazard)
    {
        if (hazard.fireEffect == null)
            return false;

        ParticleSystem[] systems =
            hazard.fireEffect.GetComponentsInChildren
                <ParticleSystem>(true);

        foreach (ParticleSystem ps in systems)
        {
            if (ps.isPlaying)
                return true;
        }

        return false;
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, detectionRadius);
    }
}
