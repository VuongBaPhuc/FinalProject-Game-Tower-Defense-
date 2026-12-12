using System.Collections.Generic;
using UnityEngine;

public class AIPawn : MonoBehaviour
{
    // Movement speed in world units per second.
    [SerializeField]
    private float m_Speed = 5f;

    // Null means the pawn currently has no movement destination.
    private Vector3? m_Destination;
    private readonly List<Vector3> m_Waypoints = new();
    private int m_NextWaypointIndex;
    private Vector3 m_LastRequestedDestination;
    private bool m_HasPathRequest;
    private bool m_HasFailedPathRequest;
    private float m_NextPathRetryTime;

    // Exposes the current destination so other systems can detect when movement ends.
    public Vector3? Destination => m_Destination;

    // Moves toward the destination and clears it after the pawn arrives.
    void Update()
    {
        if (m_Destination.HasValue)
        {
            Vector3 nextPosition = m_NextWaypointIndex < m_Waypoints.Count
                ? m_Waypoints[m_NextWaypointIndex]
                : m_Destination.Value;
            transform.position = Vector3.MoveTowards(
                transform.position,
                nextPosition,
                m_Speed * Time.deltaTime);

            if (Vector3.Distance(transform.position, nextPosition) <= 0.01f)
            {
                if (m_NextWaypointIndex < m_Waypoints.Count)
                {
                    m_NextWaypointIndex++;
                }

                if (m_NextWaypointIndex >= m_Waypoints.Count)
                {
                    m_Destination = null;
                    m_HasPathRequest = false;
                }
            }    
        }    
        
    }
    // Starts moving toward the requested world position.
    public void SetDestination(Vector3 destination)
    {
        if (m_HasFailedPathRequest &&
            Time.time < m_NextPathRetryTime &&
            Vector3.Distance(m_LastRequestedDestination, destination) < 0.5f)
        {
            return;
        }

        if (m_Destination.HasValue &&
            m_HasPathRequest &&
            Vector3.Distance(m_LastRequestedDestination, destination) < 0.5f)
        {
            return;
        }

        m_LastRequestedDestination = destination;
        m_HasPathRequest = true;
        m_HasFailedPathRequest = false;
        m_NextWaypointIndex = 0;
        m_Waypoints.Clear();

        PathfindingManager pathfindingManager = PathfindingManager.Instance;
        if (pathfindingManager != null)
        {
            if (!pathfindingManager.TryFindPath(
                    transform.position,
                    destination,
                    this,
                    out List<Vector3> waypoints,
                    out Vector3 resolvedDestination))
            {
                StopMoving();
                m_LastRequestedDestination = destination;
                m_HasFailedPathRequest = true;
                m_NextPathRetryTime = Time.time + 1f;
                Debug.LogWarning(
                    $"'{name}' could not find a walkable path to {destination}.",
                    this);
                return;
            }

            m_Waypoints.AddRange(waypoints);
            m_Destination = resolvedDestination;
            return;
        }

        m_Destination = destination;
        m_Waypoints.Add(destination);
    }

    // Cancels the current movement command.
    public void StopMoving()
    {
        m_Destination = null;
        m_Waypoints.Clear();
        m_NextWaypointIndex = 0;
        m_HasPathRequest = false;
        m_HasFailedPathRequest = false;
    }
}
