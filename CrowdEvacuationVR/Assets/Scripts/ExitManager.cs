
using UnityEngine;
using UnityEngine.AI;

public class ExitManager : MonoBehaviour
{
    [Header("Exit Settings")]
    public Transform[] exits;
    public float exitSampleRadius = 10f;

    [Header("Fire Safety")]
    public float hazardSafetyRadius = 2f;
    public float routeSampleSpacing = 0.5f;

    public Transform GetNearestReachableExit(Vector3 agentPosition)
    {
        Transform bestExit = null;
        float shortestPath = Mathf.Infinity;

        foreach (Transform exit in exits)
        {
            if (exit == null)
                continue;

            if (!NavMesh.SamplePosition(
                exit.position, out NavMeshHit hit,
                exitSampleRadius, NavMesh.AllAreas))
                continue;

            NavMeshPath path = new NavMeshPath();

            if (!NavMesh.CalculatePath(
                agentPosition, hit.position,
                NavMesh.AllAreas, path) ||
                path.status != NavMeshPathStatus.PathComplete)
                continue;

            if (RouteNearActiveFire(path))
                continue;

            float length = GetPathLength(path);

            if (length < shortestPath)
            {
                shortestPath = length;
                bestExit = exit;
            }
        }

        return bestExit;
    }

    public Transform GetOtherSafeExit(
        Vector3 agentPosition, Transform currentExit)
    {
        Transform bestExit = null;
        float shortestPath = Mathf.Infinity;

        foreach (Transform exit in exits)
        {
            if (exit == null || exit == currentExit)
                continue;

            if (!NavMesh.SamplePosition(
                exit.position, out NavMeshHit hit,
                exitSampleRadius, NavMesh.AllAreas))
                continue;

            NavMeshPath path = new NavMeshPath();

            if (!NavMesh.CalculatePath(
                agentPosition, hit.position,
                NavMesh.AllAreas, path) ||
                path.status != NavMeshPathStatus.PathComplete)
                continue;

            if (RouteNearActiveFire(path))
            {
                Debug.Log(exit.name +
                    " rejected: route is too close to fire.");
                continue;
            }

            float length = GetPathLength(path);

            if (length < shortestPath)
            {
                shortestPath = length;
                bestExit = exit;
            }
        }

        return bestExit;
    }

    private float GetPathLength(NavMeshPath path)
    {
        float length = 0f;
        Vector3[] corners = path.corners;

        for (int i = 1; i < corners.Length; i++)
        {
            length += Vector3.Distance(
                corners[i - 1], corners[i]);
        }

        return length;
    }

    private bool RouteNearActiveFire(NavMeshPath path)
    {
        HazardController[] hazards =
            FindObjectsByType<HazardController>(
                FindObjectsSortMode.None);

        foreach (HazardController hazard in hazards)
        {
            if (hazard == null || !IsFireActive(hazard))
                continue;

            Vector3 firePosition = hazard.transform.position;
            Vector3[] corners = path.corners;

            for (int i = 0; i < corners.Length - 1; i++)
            {
                Vector3 a = corners[i];
                Vector3 b = corners[i + 1];

                int samples = Mathf.Max(
                    1,
                    Mathf.CeilToInt(
                        Vector3.Distance(a, b) /
                        Mathf.Max(0.1f, routeSampleSpacing)));

                for (int j = 0; j <= samples; j++)
                {
                    Vector3 point = Vector3.Lerp(
                        a, b, (float)j / samples);

                    float distance = Vector2.Distance(
                        new Vector2(point.x, point.z),
                        new Vector2(
                            firePosition.x, firePosition.z));

                    if (distance < hazardSafetyRadius)
                        return true;
                }
            }
        }

        return false;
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
}
