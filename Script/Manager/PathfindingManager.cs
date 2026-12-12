using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Finds grid paths over the scene's Ground and Mountain tilemaps.
public class PathfindingManager : MonoBehaviour
{
    private static readonly Vector2Int[] s_Neighbours =
    {
        new(1, 0),
        new(-1, 0),
        new(0, 1),
        new(0, -1),
        new(1, 1),
        new(1, -1),
        new(-1, 1),
        new(-1, -1)
    };

    [SerializeField] private Tilemap m_GroundTilemap;
    [SerializeField] private Tilemap m_ElevationTilemap;
    [SerializeField] private Tilemap m_BlockedTilemap;
    [SerializeField, Min(0)] private int m_MaxSnapRadius = 4;
    [SerializeField, Min(1)] private int m_MaxSearchIterations = 5000;
    [SerializeField, Min(0.01f)] private float m_ObstacleCheckRadius = 0.2f;
    [SerializeField] private LayerMask m_ObstacleLayers = ~0;

    public static PathfindingManager Instance { get; private set; }

    private readonly List<Collider2D> m_ObstacleOverlapResults = new(8);
    private ContactFilter2D m_ObstacleFilter;

    private sealed class PathNode
    {
        public readonly Vector3Int Cell;
        public int CostFromStart;
        public int EstimatedTotalCost;
        public PathNode Parent;

        public PathNode(Vector3Int cell, int costFromStart, int estimatedTotalCost, PathNode parent)
        {
            Cell = cell;
            CostFromStart = costFromStart;
            EstimatedTotalCost = estimatedTotalCost;
            Parent = parent;
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogError("Only one PathfindingManager can be active in a scene.", this);
            enabled = false;
            return;
        }

        Instance = this;
        m_ObstacleFilter = new ContactFilter2D();
        m_ObstacleFilter.SetLayerMask(m_ObstacleLayers);
        m_ObstacleFilter.useTriggers = false;
        FindSceneTilemaps();
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    public bool TryFindPath(
        Vector3 startPosition,
        Vector3 destination,
        AIPawn movingUnit,
        out List<Vector3> waypoints,
        out Vector3 resolvedDestination)
    {
        waypoints = new List<Vector3>();
        resolvedDestination = destination;
        if (m_GroundTilemap == null)
        {
            Debug.LogError("PathfindingManager needs a Ground Tilemap.", this);
            return false;
        }

        Vector3Int requestedStart = m_GroundTilemap.WorldToCell(startPosition);
        Vector3Int requestedGoal = m_GroundTilemap.WorldToCell(destination);
        Unit destinationUnit = FindDestinationUnit(destination, movingUnit);
        if (!TryResolveStartCell(requestedStart, movingUnit, out Vector3Int startCell) ||
            !TryFindNearestWalkableCell(
                requestedGoal,
                destination,
                movingUnit,
                destinationUnit,
                out Vector3Int goalCell))
        {
            return false;
        }

        resolvedDestination = m_GroundTilemap.GetCellCenterWorld(goalCell);
        if (!FindCellPath(startCell, goalCell, movingUnit, destinationUnit, out List<Vector3Int> cellPath))
        {
            return false;
        }

        for (int i = 0; i < cellPath.Count; i++)
        {
            if (i == 0 && cellPath.Count > 1)
            {
                continue;
            }

            waypoints.Add(m_GroundTilemap.GetCellCenterWorld(cellPath[i]));
        }

        return true;
    }

    private void FindSceneTilemaps()
    {
        foreach (Tilemap tilemap in FindObjectsByType<Tilemap>())
        {
            if (m_GroundTilemap == null && tilemap.name == "Ground")
            {
                m_GroundTilemap = tilemap;
            }
            else if (m_ElevationTilemap == null && tilemap.name == "Mountain")
            {
                m_ElevationTilemap = tilemap;
            }
            else if (m_BlockedTilemap == null && tilemap.name == "Obstacles")
            {
                m_BlockedTilemap = tilemap;
            }
        }

        if (m_GroundTilemap == null)
        {
            Debug.LogError(
                "PathfindingManager could not find a Tilemap named 'Ground'. Assign one in the Inspector.",
                this);
        }
    }

    private bool TryResolveStartCell(Vector3Int requestedCell, AIPawn movingUnit, out Vector3Int startCell)
    {
        if (HasTerrain(requestedCell))
        {
            startCell = requestedCell;
            return true;
        }

        return TryFindNearestWalkableCell(
            requestedCell,
            m_GroundTilemap.GetCellCenterWorld(requestedCell),
            movingUnit,
            null,
            out startCell);
    }

    private bool TryFindNearestWalkableCell(
        Vector3Int requestedCell,
        Vector3 requestedPosition,
        AIPawn movingUnit,
        Unit destinationUnit,
        out Vector3Int nearestCell)
    {
        float nearestDistance = float.PositiveInfinity;
        nearestCell = default;
        bool foundCell = false;

        for (int radius = 0; radius <= m_MaxSnapRadius; radius++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                for (int y = -radius; y <= radius; y++)
                {
                    if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(y)) != radius)
                    {
                        continue;
                    }

                    Vector3Int candidate = new(requestedCell.x + x, requestedCell.y + y, requestedCell.z);
                    if (!IsWalkable(candidate, movingUnit, destinationUnit))
                    {
                        continue;
                    }

                    float distance = Vector2.Distance(
                        requestedPosition,
                        m_GroundTilemap.GetCellCenterWorld(candidate));
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearestCell = candidate;
                        foundCell = true;
                    }
                }
            }

            if (foundCell)
            {
                return true;
            }
        }

        return false;
    }

    private bool FindCellPath(
        Vector3Int startCell,
        Vector3Int goalCell,
        AIPawn movingUnit,
        Unit destinationUnit,
        out List<Vector3Int> cellPath)
    {
        cellPath = new List<Vector3Int>();
        var openNodes = new List<PathNode>();
        var allNodes = new Dictionary<Vector3Int, PathNode>();
        var closedCells = new HashSet<Vector3Int>();

        PathNode startNode = new(startCell, 0, GetHeuristic(startCell, goalCell), null);
        openNodes.Add(startNode);
        allNodes.Add(startCell, startNode);

        int iterations = 0;
        while (openNodes.Count > 0 && iterations < m_MaxSearchIterations)
        {
            iterations++;
            int bestIndex = 0;
            for (int i = 1; i < openNodes.Count; i++)
            {
                if (openNodes[i].EstimatedTotalCost < openNodes[bestIndex].EstimatedTotalCost)
                {
                    bestIndex = i;
                }
            }

            PathNode current = openNodes[bestIndex];
            openNodes.RemoveAt(bestIndex);
            if (current.Cell == goalCell)
            {
                BuildCellPath(current, cellPath);
                return true;
            }

            closedCells.Add(current.Cell);
            foreach (Vector2Int offset in s_Neighbours)
            {
                Vector3Int neighbour = new(
                    current.Cell.x + offset.x,
                    current.Cell.y + offset.y,
                    current.Cell.z);
                if (closedCells.Contains(neighbour) ||
                    !CanTraverse(current.Cell, neighbour, movingUnit, destinationUnit))
                {
                    continue;
                }

                int stepCost = offset.x != 0 && offset.y != 0 ? 14 : 10;
                stepCost += Mathf.Abs(GetElevation(current.Cell) - GetElevation(neighbour)) * 3;
                int newCost = current.CostFromStart + stepCost;
                if (allNodes.TryGetValue(neighbour, out PathNode neighbourNode))
                {
                    if (newCost >= neighbourNode.CostFromStart)
                    {
                        continue;
                    }

                    neighbourNode.CostFromStart = newCost;
                    neighbourNode.EstimatedTotalCost = newCost + GetHeuristic(neighbour, goalCell);
                    neighbourNode.Parent = current;
                    if (!openNodes.Contains(neighbourNode))
                    {
                        openNodes.Add(neighbourNode);
                    }
                }
                else
                {
                    neighbourNode = new PathNode(
                        neighbour,
                        newCost,
                        newCost + GetHeuristic(neighbour, goalCell),
                        current);
                    allNodes.Add(neighbour, neighbourNode);
                    openNodes.Add(neighbourNode);
                }
            }
        }

        if (iterations >= m_MaxSearchIterations)
        {
            Debug.LogWarning(
                $"Path search reached its {m_MaxSearchIterations} cell limit from {startCell} to {goalCell}.",
                this);
        }

        return false;
    }

    private static void BuildCellPath(PathNode goalNode, List<Vector3Int> cellPath)
    {
        for (PathNode current = goalNode; current != null; current = current.Parent)
        {
            cellPath.Add(current.Cell);
        }

        cellPath.Reverse();
    }

    private bool CanTraverse(
        Vector3Int from,
        Vector3Int to,
        AIPawn movingUnit,
        Unit destinationUnit)
    {
        if (!IsWalkable(to, movingUnit, destinationUnit) ||
            Mathf.Abs(GetElevation(from) - GetElevation(to)) > 1)
        {
            return false;
        }

        int deltaX = to.x - from.x;
        int deltaY = to.y - from.y;
        if (deltaX != 0 && deltaY != 0)
        {
            Vector3Int horizontal = new(from.x + deltaX, from.y, from.z);
            Vector3Int vertical = new(from.x, from.y + deltaY, from.z);
            return IsWalkable(horizontal, movingUnit, destinationUnit) &&
                IsWalkable(vertical, movingUnit, destinationUnit) &&
                Mathf.Abs(GetElevation(from) - GetElevation(horizontal)) <= 1 &&
                Mathf.Abs(GetElevation(from) - GetElevation(vertical)) <= 1 &&
                Mathf.Abs(GetElevation(horizontal) - GetElevation(to)) <= 1 &&
                Mathf.Abs(GetElevation(vertical) - GetElevation(to)) <= 1;
        }

        return true;
    }

    private bool IsWalkable(Vector3Int cell, AIPawn movingUnit, Unit allowedUnit = null)
    {
        if (!HasTerrain(cell) || (m_BlockedTilemap != null && m_BlockedTilemap.HasTile(cell)))
        {
            return false;
        }

        Vector3 cellCenter = m_GroundTilemap.GetCellCenterWorld(cell);
        m_ObstacleOverlapResults.Clear();
        Physics2D.OverlapCircle(
            cellCenter,
            m_ObstacleCheckRadius,
            m_ObstacleFilter,
            m_ObstacleOverlapResults);
        foreach (Collider2D collider in m_ObstacleOverlapResults)
        {
            if (collider == null || collider.isTrigger ||
                collider.GetComponent<Tilemap>() != null ||
                collider.GetComponentInParent<Tilemap>() != null)
            {
                continue;
            }

            Unit otherUnit = collider.GetComponentInParent<Unit>();
            if (otherUnit != null &&
                (otherUnit == movingUnit?.GetComponent<Unit>() ||
                 otherUnit == allowedUnit ||
                 otherUnit.CanMove))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static Unit FindDestinationUnit(Vector3 destination, AIPawn movingUnit)
    {
        foreach (Collider2D collider in Physics2D.OverlapPointAll(destination))
        {
            Unit unit = collider.GetComponentInParent<Unit>();
            if (unit != null &&
                unit != movingUnit?.GetComponent<Unit>() &&
                !unit.CanMove)
            {
                return unit;
            }
        }

        return null;
    }

    private bool HasTerrain(Vector3Int cell)
    {
        return (m_GroundTilemap != null && m_GroundTilemap.HasTile(cell)) ||
            (m_ElevationTilemap != null && m_ElevationTilemap.HasTile(cell));
    }

    private int GetElevation(Vector3Int cell)
    {
        return m_ElevationTilemap != null && m_ElevationTilemap.HasTile(cell) ? 1 : 0;
    }

    private static int GetHeuristic(Vector3Int from, Vector3Int to)
    {
        int deltaX = Mathf.Abs(from.x - to.x);
        int deltaY = Mathf.Abs(from.y - to.y);
        int diagonalSteps = Mathf.Min(deltaX, deltaY);
        int straightSteps = Mathf.Max(deltaX, deltaY) - diagonalSteps;
        return diagonalSteps * 14 + straightSteps * 10;
    }
}
