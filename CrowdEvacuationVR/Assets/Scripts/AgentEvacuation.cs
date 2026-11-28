
using UnityEngine;
using UnityEngine.AI;

public class AgentEvacuation : MonoBehaviour
{
    public Transform exitDestination;

    private NavMeshAgent agent;
    private ExitManager exitManager;

    void Start()
    {
        agent = GetComponent<NavMeshAgent>();
        exitManager = FindFirstObjectByType<ExitManager>();

        if (agent == null)
        {
            Debug.LogError("NavMeshAgent is missing!", this);
            return;
        }

        if (!agent.isOnNavMesh)
        {
            Debug.LogError(
                name + " is not on the NavMesh!", this);
            return;
        }

        // Always calculate the exit from this agent's real position.
        if (exitManager != null)
        {
            Transform nearest =
                exitManager.GetNearestReachableExit(transform.position);

            if (nearest != null)
                exitDestination = nearest;
        }

        if (exitDestination == null)
        {
            Debug.LogError("No reachable exit found for " + name, this);
            return;
        }

        bool accepted = agent.SetDestination(exitDestination.position);

        Debug.Log(
            name + " selected " + exitDestination.name +
            " | SetDestination accepted: " + accepted);
    }

    public void ChooseExit()
    {
        if (agent == null)
            agent = GetComponent<NavMeshAgent>();

        if (agent == null || !agent.isOnNavMesh)
            return;

        if (exitManager == null)
            exitManager = FindFirstObjectByType<ExitManager>();

        if (exitManager != null)
        {
            Transform nearest =
                exitManager.GetNearestReachableExit(transform.position);

            if (nearest != null)
                exitDestination = nearest;
        }

        if (exitDestination != null)
            agent.SetDestination(exitDestination.position);
    }
}
