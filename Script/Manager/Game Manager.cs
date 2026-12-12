using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.Tilemaps;

[RequireComponent(typeof(BuildingProcess))]
// Coordinates input, unit selection, gathering commands, and building placement.
public class GameManager : SingletonManager<GameManager>
{
    public enum GameResult
    {
        Victory,
        Loss
    }

    // First selected unit, retained for actions that operate on one unit.
    public Unit ActiveUnit;
    private readonly List<Unit> m_SelectedUnits = new();
    public IReadOnlyList<Unit> SelectedUnits => m_SelectedUnits;
    // Scene references used for click feedback, actions, and construction.
    [SerializeField] private PointToClick m_PointToClickPrefab;
    [SerializeField] private ActionBar m_ActionBar;
    [SerializeField] private BuildingProcess m_BuildingProcess;
    [Header("Goblin Waves")]
    [FormerlySerializedAs("m_EnemyPrefab")]
    [SerializeField] private GameObject m_GoblinPrefab;
    [SerializeField] private Tilemap m_GoblinSpawnTilemap;
    [SerializeField] private string m_GoblinSpawnTilemapName = "EnemySpawnZone";
    [SerializeField, Min(1)] private int m_GoblinsPerWave = 3;
    [SerializeField, Min(0f)] private float m_InitialGoblinSpawnDelay = 30f;
    [FormerlySerializedAs("m_EnemySpawnInterval")]
    [SerializeField, Min(0.1f)] private float m_GoblinSpawnInterval = 2f;
    [SerializeField, Min(1f)] private float m_MatchDurationMinutes = 6f;
    [Header("Resource Respawning")]
    [SerializeField] private TreeResourceNode m_TreePrefab;
    [SerializeField] private SheepResourceNode m_SheepPrefab;
    [SerializeField] private Vector2 m_ResourceSpawnCenter = new(-2f, -1f);
    [SerializeField] private Vector2 m_ResourceSpawnSize = new(12f, 6f);
    [SerializeField, Min(0)] private int m_MaxTrees = 5;
    [SerializeField, Min(0)] private int m_MaxSheep = 5;
    [SerializeField, Min(1f)] private float m_ResourceRespawnInterval = 30f;
    [Header("Sample Scene Cheats")]
    [SerializeField, Min(1)] private int m_CheatResourceAmount = 25;
    // Input tracking state used to distinguish taps from drags.
    private Vector2 m_InitialTouchPosition;
    private Vector2 m_SelectionEndPosition;
    private PointToClick m_CurrentPointToClick;
    private bool m_IsTrackingClick;
    private bool m_IsBoxSelecting;
    // Builder and action retained while the player chooses a build location.
    private Unit m_BuildingUnit;
    private BuildActionSO m_PendingBuildAction;
    private bool m_IsGameOver;
    private GameResult m_GameResult;
    private readonly System.Collections.Generic.HashSet<GoblinUnit> m_WaveGoblins = new();
    private int m_GoblinsSpawned;
    private int m_GoblinsDefeated;
    private float m_TimeRemaining;
    private bool m_IsTimeUp;
    private bool m_IsTimerPaused;
    private bool m_IsGoblinSpawningPaused;
    private bool m_ReportedMissingSpawnTilemap;
    private bool m_ReportedEmptySpawnTilemap;
    private readonly List<Vector3Int> m_GoblinSpawnCells = new();

    // Ensures required components are available and hides the action bar at startup.
    private void Start()
    {
        Time.timeScale = 1f;
        m_TimeRemaining = m_MatchDurationMinutes * 60f;

        if (m_BuildingProcess == null)
        {
            m_BuildingProcess = GetComponent<BuildingProcess>();
            if (m_BuildingProcess == null)
            {
                m_BuildingProcess = gameObject.AddComponent<BuildingProcess>();
            }
        }

        if (GetComponent<PathfindingManager>() == null)
        {
            gameObject.AddComponent<PathfindingManager>();
        }

        if (m_ActionBar != null)
        {
            m_ActionBar.Show((Unit)null);
        }

        if (Camera.main != null && Camera.main.GetComponent<CameraController2D>() == null)
        {
            Camera.main.gameObject.AddComponent<CameraController2D>();
        }

        if (m_GoblinPrefab == null)
        {
            Debug.LogError("GameManager requires a Goblin prefab to start Goblin waves.", this);
        }
        else if (m_GoblinPrefab.GetComponent<GoblinUnit>() == null)
        {
            Debug.LogError("The configured Goblin prefab has no GoblinUnit component.", m_GoblinPrefab);
        }
        else
        {
            StartCoroutine(SpawnGoblinWave());
        }

        if (m_TreePrefab == null || m_SheepPrefab == null)
        {
            Debug.LogError("GameManager requires Tree and Sheep prefabs to enable resource respawning.", this);
        }
        else
        {
            StartCoroutine(RespawnResources());
        }
    }

    // Reads mouse or touch input and distinguishes clicks from mouse box selection.
    void Update()
    {
        if (m_IsGameOver)
        {
            return;
        }

        if (!m_IsTimerPaused)
        {
            m_TimeRemaining = Mathf.Max(0f, m_TimeRemaining - Time.deltaTime);
            if (m_TimeRemaining <= 0f)
            {
                m_IsTimeUp = true;
                EndGame(GameResult.Victory);
                return;
            }
        }

        bool hasTouch = Input.touchCount > 0;
        Touch touch = hasTouch ? Input.GetTouch(0) : default;
        Vector2 inputPosition = hasTouch ? touch.position : Input.mousePosition;
        bool pointerDown = hasTouch
            ? touch.phase == TouchPhase.Began
            : Input.GetMouseButtonDown(0);
        bool pointerHeld = hasTouch
            ? touch.phase == TouchPhase.Moved || touch.phase == TouchPhase.Stationary
            : Input.GetMouseButton(0);
        bool pointerUp = hasTouch
            ? touch.phase == TouchPhase.Ended
            : Input.GetMouseButtonUp(0);

        if (pointerDown)
        {
            m_IsBoxSelecting = false;
            m_IsTrackingClick =
                !IsPointerOverUI(hasTouch ? touch.fingerId : -1) &&
                !IsPointerOverCheatPanel(inputPosition);
            if (m_IsTrackingClick)
            {
                m_InitialTouchPosition = inputPosition;
                m_SelectionEndPosition = inputPosition;
            }
        }

        if (m_IsTrackingClick && pointerHeld)
        {
            m_SelectionEndPosition = inputPosition;
            if (!hasTouch &&
                m_PendingBuildAction == null &&
                Vector2.Distance(m_InitialTouchPosition, inputPosition) >= 10f)
            {
                m_IsBoxSelecting = true;
            }
        }

        if (pointerUp && m_IsTrackingClick)
        {
            m_IsTrackingClick = false;
            if (m_IsBoxSelecting)
            {
                SelectUnitsInScreenRect(m_InitialTouchPosition, inputPosition);
            }
            else if (Vector2.Distance(m_InitialTouchPosition, inputPosition) < 10f)
            {
                DetectClick(inputPosition);
            }

            m_IsBoxSelecting = false;
        }
    }

    // Keeps affordability indicators current after resource deposits or Tower purchases.
    private void LateUpdate()
    {
        bool selectionChanged = false;
        for (int i = m_SelectedUnits.Count - 1; i >= 0; i--)
        {
            if (m_SelectedUnits[i] == null)
            {
                m_SelectedUnits.RemoveAt(i);
                selectionChanged = true;
            }
        }

        if (selectionChanged)
        {
            ActiveUnit = m_SelectedUnits.Count > 0 ? m_SelectedUnits[0] : null;
            m_ActionBar?.Show(m_SelectedUnits);
        }

        m_ActionBar?.RefreshActionAvailability(this);
    }

    // Waits before the first Goblin, then spawns the remaining Goblins at the configured interval.
    private IEnumerator SpawnGoblinWave()
    {
        yield return WaitForGoblinSpawnDelay(m_InitialGoblinSpawnDelay);

        while (m_GoblinsSpawned < m_GoblinsPerWave)
        {
            if (m_IsGameOver)
            {
                yield break;
            }

            if (!SpawnNextGoblin())
            {
                yield return WaitForGoblinSpawnDelay(m_GoblinSpawnInterval);
                continue;
            }

            if (m_GoblinsSpawned < m_GoblinsPerWave)
            {
                yield return WaitForGoblinSpawnDelay(m_GoblinSpawnInterval);
            }
        }
    }

    // Counts down spawn delays only while spawning is enabled.
    private IEnumerator WaitForGoblinSpawnDelay(float delay)
    {
        while (delay > 0f && !m_IsGameOver)
        {
            if (!m_IsGoblinSpawningPaused)
            {
                delay -= Time.deltaTime;
            }

            yield return null;
        }
    }

    // Spawns and registers one Goblin as part of the current wave.
    private bool SpawnNextGoblin()
    {
        if (m_GoblinsSpawned >= m_GoblinsPerWave)
        {
            return false;
        }

        if (!TryGetGoblinSpawnPosition(out Vector3 spawnPosition))
        {
            return false;
        }

        GameObject spawnedObject = Instantiate(m_GoblinPrefab, spawnPosition, Quaternion.identity);
        GoblinUnit goblin = spawnedObject.GetComponent<GoblinUnit>();
        if (goblin == null)
        {
            Debug.LogError("The configured Goblin prefab has no GoblinUnit component.", m_GoblinPrefab);
            Destroy(spawnedObject);
            return false;
        }

        m_WaveGoblins.Add(goblin);
        m_GoblinsSpawned++;
        return true;
    }

    private bool TryGetGoblinSpawnPosition(out Vector3 spawnPosition)
    {
        spawnPosition = default;
        if (m_GoblinSpawnTilemap == null)
        {
            if (string.IsNullOrWhiteSpace(m_GoblinSpawnTilemapName))
            {
                if (!m_ReportedMissingSpawnTilemap)
                {
                    Debug.LogError("Goblin spawn Tilemap name cannot be empty.", this);
                    m_ReportedMissingSpawnTilemap = true;
                }

                return false;
            }

            GameObject spawnZone = GameObject.Find(m_GoblinSpawnTilemapName);
            if (spawnZone != null)
            {
                m_GoblinSpawnTilemap = spawnZone.GetComponent<Tilemap>();
            }
        }

        if (m_GoblinSpawnTilemap == null)
        {
            if (!m_ReportedMissingSpawnTilemap)
            {
                Debug.LogError(
                    $"Goblin spawning requires a Tilemap named '{m_GoblinSpawnTilemapName}' with painted spawn cells.",
                    this);
                m_ReportedMissingSpawnTilemap = true;
            }

            return false;
        }

        m_ReportedMissingSpawnTilemap = false;
        if (m_GoblinSpawnCells.Count == 0)
        {
            BoundsInt cellBounds = m_GoblinSpawnTilemap.cellBounds;
            for (int x = cellBounds.xMin; x < cellBounds.xMax; x++)
            {
                for (int y = cellBounds.yMin; y < cellBounds.yMax; y++)
                {
                    for (int z = cellBounds.zMin; z < cellBounds.zMax; z++)
                    {
                        Vector3Int cell = new(x, y, z);
                        if (m_GoblinSpawnTilemap.HasTile(cell))
                        {
                            m_GoblinSpawnCells.Add(cell);
                        }
                    }
                }
            }
        }

        if (m_GoblinSpawnCells.Count == 0)
        {
            if (!m_ReportedEmptySpawnTilemap)
            {
                Debug.LogError(
                    $"Goblin spawn Tilemap '{m_GoblinSpawnTilemap.name}' has no painted cells.",
                    m_GoblinSpawnTilemap);
                m_ReportedEmptySpawnTilemap = true;
            }

            return false;
        }

        m_ReportedEmptySpawnTilemap = false;
        var availableCells = new List<Vector3Int>();
        foreach (Vector3Int cell in m_GoblinSpawnCells)
        {
            Vector3 cellPosition = m_GoblinSpawnTilemap.GetCellCenterWorld(cell);
            bool isOccupied = false;
            foreach (GoblinUnit goblin in m_WaveGoblins)
            {
                if (goblin != null &&
                    Vector2.Distance(goblin.transform.position, cellPosition) < 0.75f)
                {
                    isOccupied = true;
                    break;
                }
            }

            if (!isOccupied)
            {
                availableCells.Add(cell);
            }
        }

        List<Vector3Int> spawnChoices = availableCells.Count > 0
            ? availableCells
            : m_GoblinSpawnCells;
        Vector3Int selectedCell = spawnChoices[Random.Range(0, spawnChoices.Count)];
        spawnPosition = m_GoblinSpawnTilemap.GetCellCenterWorld(selectedCell);
        spawnPosition.z = 0f;
        return true;
    }

    // Adds cheat resources to the first friendly Castle and refreshes the HUD through its events.
    private void AddCheatResources(bool addFood)
    {
        CastleUnit[] castles = FindObjectsByType<CastleUnit>();
        foreach (CastleUnit castle in castles)
        {
            if (castle.Team != UnitTeam.Player)
            {
                continue;
            }

            if (addFood)
            {
                castle.DepositFood(m_CheatResourceAmount);
            }
            else
            {
                castle.DepositWood(m_CheatResourceAmount);
            }

            return;
        }

        Debug.LogError("Cannot add cheat resources because no friendly Castle exists in the scene.", this);
    }

    // Spends a resource across friendly Castles only when their combined balance covers the full cost.
    public bool TrySpendWood(int amount)
    {
        return TrySpendResource(ResourceCostType.Wood, amount);
    }

    public bool TrySpendResource(ResourceCostType resourceType, int amount)
    {
        if (amount < 0)
        {
            Debug.LogError($"{resourceType} cost cannot be negative. Received {amount}.", this);
            return false;
        }

        if (GetAvailableResource(resourceType) < amount)
        {
            return false;
        }

        CastleUnit[] castles = FindObjectsByType<CastleUnit>();
        int remainingCost = amount;
        foreach (CastleUnit castle in castles)
        {
            if (castle.Team != UnitTeam.Player || remainingCost <= 0)
            {
                continue;
            }

            int storedAmount = GetStoredResource(castle, resourceType);
            int amountToSpend = Mathf.Min(storedAmount, remainingCost);
            if (amountToSpend > 0)
            {
                bool spent = resourceType == ResourceCostType.Wood
                    ? castle.TrySpendWood(amountToSpend)
                    : castle.TrySpendFood(amountToSpend);
                if (!spent)
                {
                    Debug.LogError($"Could not withdraw {amountToSpend} {resourceType} from '{castle.name}'.", castle);
                    return false;
                }
            }

            remainingCost -= amountToSpend;
        }

        return remainingCost == 0;
    }

    // Checks whether friendly Castles can cover the requested resource cost.
    public bool CanAfford(ResourceCostType resourceType, int amount, Unit unit = null)
    {
        if (amount < 0)
        {
            return false;
        }

        int available = GetAvailableResource(resourceType);
        if (resourceType == ResourceCostType.Wood &&
            unit is WorkerUnit worker &&
            worker.Team == UnitTeam.Player)
        {
            available += worker.CarriedWood;
        }

        return available >= amount;
    }

    // Compatibility helper used by existing Tower placement flows.
    public bool CanAffordBuild(BuildActionSO action, Unit builder = null)
    {
        return action != null && CanAfford(action.CostType, action.CostAmount, builder);
    }

    private int GetAvailableResource(ResourceCostType resourceType)
    {
        int total = 0;
        foreach (CastleUnit castle in FindObjectsByType<CastleUnit>())
        {
            if (castle.Team == UnitTeam.Player)
            {
                total += GetStoredResource(castle, resourceType);
            }
        }

        return total;
    }

    private int GetStoredResource(CastleUnit castle, ResourceCostType resourceType)
    {
        return resourceType == ResourceCostType.Wood ? castle.StoredWood : castle.StoredFood;
    }

    // Creates the unit beside its House only after validating position and Food cost.
    public bool TrySpawnUnit(HouseUnit house, SpawnUnitActionSO action)
    {
        if (house == null || action == null || action.UnitPrefab == null ||
            action.UnitPrefab.GetComponent<Unit>() == null)
        {
            Debug.LogError("Cannot train a unit without a valid House and a prefab that has a Unit component.", this);
            return false;
        }

        if (house.Team != UnitTeam.Player)
        {
            Debug.LogError("Only a player House can train units.", house);
            return false;
        }

        if (!CanAfford(action.CostType, action.CostAmount))
        {
            Debug.LogWarning(
                $"Not enough {action.CostType} to train '{action.UnitPrefab.name}'. Required: {action.CostAmount}.",
                house);
            return false;
        }

        if (!TryFindUnitSpawnPosition(house, out Vector3 spawnPosition))
        {
            Debug.LogWarning($"No clear space is available near '{house.name}' to train a unit.", house);
            return false;
        }

        if (!TrySpendResource(action.CostType, action.CostAmount))
        {
            return false;
        }

        Instantiate(action.UnitPrefab, spawnPosition, Quaternion.identity);
        return true;
    }

    private bool TryFindUnitSpawnPosition(HouseUnit house, out Vector3 spawnPosition)
    {
        const float spawnRadius = 2.5f;
        const float checkRadius = 0.4f;
        for (int i = 0; i < 8; i++)
        {
            float angle = i * Mathf.PI / 4f;
            Vector2 offset = new(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 candidate = (Vector2)house.transform.position + offset * spawnRadius;
            bool blocked = false;

            foreach (Collider2D collider in Physics2D.OverlapCircleAll(candidate, checkRadius))
            {
                if (collider.isTrigger)
                {
                    continue;
                }

                HouseUnit blockingHouse = collider.GetComponentInParent<HouseUnit>();
                if (blockingHouse == house)
                {
                    continue;
                }

                if (collider.GetComponentInParent<Unit>() != null ||
                    collider.GetComponentInParent<TreeResourceNode>() != null ||
                    collider.GetComponentInParent<SheepResourceNode>() != null)
                {
                    blocked = true;
                    break;
                }
            }

            if (!blocked)
            {
                spawnPosition = new Vector3(candidate.x, candidate.y, 0f);
                return true;
            }
        }

        spawnPosition = default;
        return false;
    }

    private IEnumerator RespawnResources()
    {
        while (!m_IsGameOver)
        {
            yield return new WaitForSeconds(m_ResourceRespawnInterval);
            if (m_IsGameOver)
            {
                yield break;
            }

            TrySpawnMissingResource(m_TreePrefab, m_MaxTrees);
            TrySpawnMissingResource(m_SheepPrefab, m_MaxSheep);
        }
    }

    private void TrySpawnMissingResource<T>(T prefab, int maximumCount) where T : Component
    {
        if (prefab == null || maximumCount <= 0 || FindObjectsByType<T>().Length >= maximumCount)
        {
            return;
        }

        Vector2 areaSize = new(
            Mathf.Max(0f, m_ResourceSpawnSize.x),
            Mathf.Max(0f, m_ResourceSpawnSize.y));
        for (int attempt = 0; attempt < 20; attempt++)
        {
            Vector2 candidate = m_ResourceSpawnCenter + new Vector2(
                Random.Range(-areaSize.x * 0.5f, areaSize.x * 0.5f),
                Random.Range(-areaSize.y * 0.5f, areaSize.y * 0.5f));
            bool occupied = false;

            foreach (Collider2D collider in Physics2D.OverlapCircleAll(candidate, 0.6f))
            {
                if (collider.isTrigger)
                {
                    continue;
                }

                if (collider.GetComponentInParent<Unit>() != null ||
                    collider.GetComponentInParent<TreeResourceNode>() != null ||
                    collider.GetComponentInParent<SheepResourceNode>() != null)
                {
                    occupied = true;
                    break;
                }
            }

            if (!occupied)
            {
                Instantiate(prefab, new Vector3(candidate.x, candidate.y, 0f), Quaternion.identity);
                return;
            }
        }

        Debug.LogWarning(
            $"Could not find a clear position to respawn {typeof(T).Name} in the configured resource area.",
            this);
    }

    // Counts only Goblins belonging to this wave and wins when all three are defeated.
    public void NotifyGoblinDefeated(GoblinUnit goblin)
    {
        if (m_IsGameOver || goblin == null || !m_WaveGoblins.Remove(goblin))
        {
            return;
        }

        m_GoblinsDefeated++;
        if (m_GoblinsDefeated >= m_GoblinsPerWave &&
            m_GoblinsSpawned >= m_GoblinsPerWave)
        {
            EndGame(GameResult.Victory);
        }
    }

    // Stops gameplay and displays the requested final result.
    public void EndGame(GameResult result)
    {
        if (m_IsGameOver)
        {
            return;
        }

        m_IsGameOver = true;
        m_GameResult = result;
        Time.timeScale = 0f;
        m_IsTrackingClick = false;
        m_IsBoxSelecting = false;
        CancelBuildPlacement();
        m_ActionBar?.Show((Unit)null);
    }

    // Displays the countdown and wave HUD at the top, then the final result when the game ends.
    private void OnGUI()
    {
        DrawSelectionBox();

        int minutes = Mathf.FloorToInt(m_TimeRemaining / 60f);
        int seconds = Mathf.FloorToInt(m_TimeRemaining % 60f);
        GUI.Box(
            new Rect((Screen.width - 360f) * 0.5f, 10f, 360f, 32f),
            $"Time {minutes:00}:{seconds:00}   |   Wave 1   |   Goblins {m_GoblinsDefeated}/{m_GoblinsPerWave}");

        if (!m_IsGameOver)
        {
            DrawCheatPanel();
        }

        if (!m_IsGameOver)
        {
            return;
        }

        const float panelWidth = 320f;
        const float panelHeight = 150f;
        Rect panel = new(
            (Screen.width - panelWidth) * 0.5f,
            (Screen.height - panelHeight) * 0.5f,
            panelWidth,
            panelHeight);
        string resultText = m_GameResult == GameResult.Victory ? "Victory!" : "Loss";
        string details = m_GameResult == GameResult.Victory
            ? m_IsTimeUp
                ? "You survived until the timer ran out."
                : "All Goblins in Wave 1 have been defeated."
            : "Your Castle has been destroyed.";
        GUI.Box(panel, resultText);
        GUI.Label(new Rect(panel.x + 20f, panel.y + 45f, panelWidth - 40f, 35f), details);

        if (GUI.Button(new Rect(panel.x + 90f, panel.y + 95f, 140f, 35f), "Restart"))
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }
    }

    private void DrawSelectionBox()
    {
        if (!m_IsBoxSelecting)
        {
            return;
        }

        Rect selectionRect = GetScreenRect(m_InitialTouchPosition, m_SelectionEndPosition);
        selectionRect.y = Screen.height - selectionRect.y - selectionRect.height;
        Color originalColor = GUI.color;
        GUI.color = new Color(0.25f, 0.8f, 1f, 0.2f);
        GUI.DrawTexture(selectionRect, Texture2D.whiteTexture);
        GUI.color = new Color(0.35f, 0.85f, 1f, 0.9f);
        GUI.Box(selectionRect, GUIContent.none);
        GUI.color = originalColor;
    }

    private static Rect GetScreenRect(Vector2 firstPoint, Vector2 secondPoint)
    {
        Vector2 topLeft = Vector2.Min(firstPoint, secondPoint);
        Vector2 bottomRight = Vector2.Max(firstPoint, secondPoint);
        return Rect.MinMaxRect(topLeft.x, topLeft.y, bottomRight.x, bottomRight.y);
    }

    // Draws sample-scene test buttons for resources, manual spawning, and pause controls.
    private void DrawCheatPanel()
    {
        const float panelX = 12f;
        const float panelY = 52f;
        const float panelWidth = 190f;
        const float buttonHeight = 24f;
        const float spacing = 4f;
        float panelHeight = 30f + buttonHeight * 5f + spacing * 4f;

        GUI.Box(new Rect(panelX, panelY, panelWidth, panelHeight), "Test Cheats");
        float buttonY = panelY + 25f;

        if (GUI.Button(new Rect(panelX + 6f, buttonY, panelWidth - 12f, buttonHeight),
                $"+{m_CheatResourceAmount} Wood"))
        {
            AddCheatResources(false);
            return;
        }

        buttonY += buttonHeight + spacing;
        if (GUI.Button(new Rect(panelX + 6f, buttonY, panelWidth - 12f, buttonHeight),
                $"+{m_CheatResourceAmount} Food"))
        {
            AddCheatResources(true);
            return;
        }

        buttonY += buttonHeight + spacing;
        GUI.enabled = m_GoblinsSpawned < m_GoblinsPerWave;
        if (GUI.Button(new Rect(panelX + 6f, buttonY, panelWidth - 12f, buttonHeight), "Spawn Goblin Now"))
        {
            SpawnNextGoblin();
            GUI.enabled = true;
            return;
        }

        GUI.enabled = true;
        buttonY += buttonHeight + spacing;
        if (GUI.Button(
                new Rect(panelX + 6f, buttonY, panelWidth - 12f, buttonHeight),
                m_IsTimerPaused ? "Resume Timer" : "Pause Timer"))
        {
            m_IsTimerPaused = !m_IsTimerPaused;
            return;
        }

        buttonY += buttonHeight + spacing;
        if (GUI.Button(
                new Rect(panelX + 6f, buttonY, panelWidth - 12f, buttonHeight),
                m_IsGoblinSpawningPaused ? "Resume Goblin Spawns" : "Pause Goblin Spawns"))
        {
            m_IsGoblinSpawningPaused = !m_IsGoblinSpawningPaused;
            return;
        }
    }

    // Excludes clicks on the OnGUI test panel from world selection and movement commands.
    private bool IsPointerOverCheatPanel(Vector2 screenPosition)
    {
        Vector2 guiPosition = new(screenPosition.x, Screen.height - screenPosition.y);
        const float panelX = 12f;
        const float panelY = 52f;
        const float panelWidth = 190f;
        const float panelHeight = 30f + 24f * 5f + 4f * 4f;
        return new Rect(panelX, panelY, panelWidth, panelHeight).Contains(guiPosition);
    }

    // Prevents clicks on UI controls from also selecting or moving game units.
    private bool IsPointerOverUI(int pointerId)
    {
        return EventSystem.current != null &&
            EventSystem.current.IsPointerOverGameObject(pointerId);
    }

    // Resolves a screen click into selection, gathering, movement, or a build command.
    void DetectClick(Vector2 inputPosition)
    {
        if (Camera.main == null)
        {
            return;
        }

        Vector2 worldPoint = Camera.main.ScreenToWorldPoint(inputPosition);
        Collider2D[] colliders = Physics2D.OverlapPointAll(worldPoint);

        if (m_PendingBuildAction != null)
        {
            if (HasClickedOnUnit(colliders, out var buildClickedUnit))
            {
                CancelBuildPlacement();
                SetSelection(buildClickedUnit);
                return;
            }

            Unit builder = m_BuildingUnit;
            BuildActionSO action = m_PendingBuildAction;
            if (builder != null &&
                Vector2.Distance(builder.transform.position, worldPoint) > action.BuildRange)
            {
                Debug.LogWarning(
                    $"Build location must be within {action.BuildRange:0.#} units of '{builder.name}'.",
                    builder);
                return;
            }

            CancelBuildPlacement();

            if (m_BuildingProcess == null)
            {
                Debug.LogError("GameManager requires a BuildingProcess component.", this);
                return;
            }

            m_BuildingProcess.BuildAt(
                builder,
                action,
                new Vector3(worldPoint.x, worldPoint.y, 0f));
            return;
        }

        if (HasClickedOnUnit(colliders, out var clickedUnit))
        {
            SetSelection(clickedUnit);
            return;
        }

        if (HasSelectedWorkers() &&
            TryFindSheepResource(colliders, out var sheep))
        {
            foreach (Unit selectedUnit in m_SelectedUnits)
            {
                if (selectedUnit is WorkerUnit worker)
                {
                    worker.StartGathering(sheep);
                }
            }

            return;
        }

        if (HasSelectedWorkers() &&
            TryFindResourceNode(colliders, out var resourceNode))
        {
            foreach (Unit selectedUnit in m_SelectedUnits)
            {
                if (selectedUnit is WorkerUnit worker)
                {
                    worker.StartGathering(resourceNode);
                }
            }

            return;
        }

        if (m_SelectedUnits.Count > 0)
        {
            IssueMoveCommand(worldPoint);
            ShowPointToClick(worldPoint);
        }
    }

    private bool HasSelectedWorkers()
    {
        foreach (Unit selectedUnit in m_SelectedUnits)
        {
            if (selectedUnit is WorkerUnit)
            {
                return true;
            }
        }

        return false;
    }

    private void IssueMoveCommand(Vector3 destination)
    {
        int unitCount = m_SelectedUnits.Count;
        int columns = Mathf.CeilToInt(Mathf.Sqrt(unitCount));
        int rows = Mathf.CeilToInt(unitCount / (float)columns);
        for (int i = 0; i < unitCount; i++)
        {
            Unit unit = m_SelectedUnits[i];
            if (unit == null)
            {
                continue;
            }

            float offsetX = (i % columns - (columns - 1) * 0.5f) * 1.25f;
            float offsetY = (i / columns - (rows - 1) * 0.5f) * 1.25f;
            Vector3 unitDestination = destination + new Vector3(offsetX, offsetY, 0f);

            if (unit is WorkerUnit worker)
            {
                worker.MoveAfterDeliveringResources(unitDestination);
            }
            else
            {
                if (unit is HumanoidUnit humanoid)
                {
                    humanoid.CancelAutoAttack();
                }

                unit.MoveTo(unitDestination);
            }
        }
    }

    private void SelectUnitsInScreenRect(Vector2 firstPoint, Vector2 secondPoint)
    {
        if (Camera.main == null)
        {
            return;
        }

        Rect selectionRect = GetScreenRect(firstPoint, secondPoint);
        var unitsInRect = new List<Unit>();
        foreach (Unit unit in FindObjectsByType<Unit>())
        {
            if (unit == null || unit.Team != UnitTeam.Player)
            {
                continue;
            }

            Vector3 screenPosition = Camera.main.WorldToScreenPoint(unit.transform.position);
            if (screenPosition.z >= 0f && selectionRect.Contains(screenPosition))
            {
                unitsInRect.Add(unit);
            }
        }

        unitsInRect.Sort((left, right) =>
        {
            float leftDistance = ((Vector2)Camera.main.WorldToScreenPoint(left.transform.position) - firstPoint).sqrMagnitude;
            float rightDistance = ((Vector2)Camera.main.WorldToScreenPoint(right.transform.position) - firstPoint).sqrMagnitude;
            return leftDistance.CompareTo(rightDistance);
        });
        SetSelection(unitsInRect);
    }

    private void SetSelection(Unit unit)
    {
        if (unit == null)
        {
            SetSelection((IReadOnlyList<Unit>)null);
            return;
        }

        SetSelection(new[] { unit });
    }

    private void SetSelection(IReadOnlyList<Unit> units)
    {
        foreach (Unit previousUnit in m_SelectedUnits)
        {
            if (previousUnit != null)
            {
                previousUnit.SetSelected(false);
            }
        }

        m_SelectedUnits.Clear();
        if (units != null)
        {
            foreach (Unit unit in units)
            {
                if (unit == null || unit.Team != UnitTeam.Player || m_SelectedUnits.Contains(unit))
                {
                    continue;
                }

                m_SelectedUnits.Add(unit);
                unit.SetSelected(true);
            }
        }

        ActiveUnit = m_SelectedUnits.Count > 0 ? m_SelectedUnits[0] : null;
        m_ActionBar?.Show(m_SelectedUnits);
    }

    // Finds a tree resource node on the clicked collider or one of its parents.
    private bool TryFindResourceNode(Collider2D[] colliders, out TreeResourceNode resourceNode)
    {
        foreach (Collider2D collider in colliders)
        {
            resourceNode = collider.GetComponent<TreeResourceNode>();
            if (resourceNode == null)
            {
                resourceNode = collider.GetComponentInParent<TreeResourceNode>();
            }

            if (resourceNode != null)
            {
                return true;
            }
        }

        resourceNode = null;
        return false;
    }

    // Finds a sheep resource node on the clicked collider or one of its parents.
    private bool TryFindSheepResource(Collider2D[] colliders, out SheepResourceNode sheep)
    {
        foreach (Collider2D collider in colliders)
        {
            sheep = collider.GetComponent<SheepResourceNode>();
            if (sheep == null)
            {
                sheep = collider.GetComponentInParent<SheepResourceNode>();
            }

            if (sheep != null)
            {
                return true;
            }
        }

        sheep = null;
        return false;
    }

    // Stores a valid builder and action while waiting for the placement click.
    public void BeginBuildPlacement(Unit builder, BuildActionSO action)
    {
        if (builder == null || action == null)
        {
            Debug.LogError("Cannot enter build placement without a builder and build action.", this);
            return;
        }

        if (!builder.CanMove)
        {
            Debug.LogError($"Builder '{builder.name}' has no AIPawn component.", builder);
            return;
        }

        if (!CanAffordBuild(action, builder))
        {
            Debug.LogWarning(
                $"Not enough Wood to build '{action.DisplayName}'. Required: {action.WoodCost}.",
                action);
            return;
        }

        m_BuildingUnit = builder;
        m_PendingBuildAction = action;
        Debug.Log($"Click a location to build '{action.DisplayName}'.", builder);
    }

    // Clears the pending build selection after placement or cancellation.
    private void CancelBuildPlacement()
    {
        m_BuildingUnit = null;
        m_PendingBuildAction = null;
    }

    // Spawns the configured visual marker at the selected world position.
    private void ShowPointToClick(Vector2 worldPoint)
    {
        if (m_PointToClickPrefab == null)
        {
            return;
        }

        if (m_CurrentPointToClick != null)
        {
            Destroy(m_CurrentPointToClick.gameObject);
        }

        m_CurrentPointToClick = Instantiate(
            m_PointToClickPrefab,
            new Vector3(worldPoint.x, worldPoint.y, 0f),
            Quaternion.identity);
    }


    // Finds a unit on the clicked collider or its parent hierarchy.
    bool HasClickedOnUnit(Collider2D[] colliders, out Unit unit)
    {
        foreach (Collider2D collider in colliders)
        {
            Unit clickedUnit = collider.GetComponent<Unit>();
            if (clickedUnit == null)
            {
                clickedUnit = collider.GetComponentInParent<Unit>();
            }

            if (clickedUnit != null)
            {
                unit = clickedUnit;
                return true;
            }
        }

        unit = null;
        return false;
    }
}
