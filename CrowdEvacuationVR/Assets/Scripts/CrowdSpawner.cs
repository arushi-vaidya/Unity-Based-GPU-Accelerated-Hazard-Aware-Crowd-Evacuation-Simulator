
using UnityEngine;
using UnityEngine.AI;

public class CrowdSpawner : MonoBehaviour
{
    [Header("Crowd Settings")]
    public GameObject agentPrefab;
    public int agentCount = 10;
    public float spawnSpacing = 1.2f;

    [Header("Spawn Area")]
    public BoxCollider spawnZone;

    [Header("Exit Selection")]
    public Transform exitDestination;
    public ExitManager exitManager;

    void Start()
    {
        if (agentPrefab == null || spawnZone == null)
        {
            Debug.LogError(
                "CrowdSpawner: Assign the agent prefab and spawn zone.",
                this);
            return;
        }

        if (exitManager == null)
            exitManager = FindFirstObjectByType<ExitManager>();

        Bounds bounds = spawnZone.bounds;
        int spawned = 0;
        int attempts = 0;

        while (spawned < agentCount && attempts < agentCount * 30)
        {
            attempts++;

            float x = Random.Range(bounds.min.x, bounds.max.x);
            float z = Random.Range(bounds.min.z, bounds.max.z);
            Vector3 candidate = new Vector3(x, bounds.max.y, z);

            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit,
                    2f, NavMesh.AllAreas))
                continue;

            bool tooClose = false;

            foreach (GameObject existing in
                     GameObject.FindGameObjectsWithTag("Agent"))
            {
                if (Vector3.Distance(
                    existing.transform.position, hit.position) < spawnSpacing)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
                continue;

            GameObject agent = Instantiate(
                agentPrefab, hit.position, Quaternion.identity);

            agent.tag = "Agent";

            NavMeshAgent navAgent = agent.GetComponent<NavMeshAgent>();

            if (navAgent == null)
            {
                Debug.LogError(
                    "Spawned prefab has no NavMeshAgent.", agent);
                Destroy(agent);
                continue;
            }

            AgentEvacuation evacuation =
                agent.GetComponent<AgentEvacuation>();

            if (evacuation != null)
            {
                // Prevent AgentEvacuation.Start() from using
                // a fixed exit assigned by the spawner.
                evacuation.exitDestination = null;

                Transform selectedExit = exitManager != null
                    ? exitManager.GetNearestReachableExit(hit.position)
                    : exitDestination;

                if (selectedExit != null)
                {
                    evacuation.exitDestination = selectedExit;

                    if (navAgent.isOnNavMesh)
                        navAgent.SetDestination(selectedExit.position);

                    Debug.Log(
                        $"{agent.name} spawned at {hit.position} " +
                        $"and selected {selectedExit.name}");
                }
                else
                {
                    Debug.LogWarning(
                        $"No reachable exit found for {agent.name}.", agent);
                }
            }

            spawned++;
        }

        Debug.Log($"CrowdSpawner: Spawned {spawned}/{agentCount} agents.");
    }
}
