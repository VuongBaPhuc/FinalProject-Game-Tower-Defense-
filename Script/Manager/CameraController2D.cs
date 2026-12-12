using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Tilemaps;

// Provides mouse and touch panning and zooming for the orthographic game camera.
public class CameraController2D : MonoBehaviour
{
    [SerializeField, Min(1f)] private float m_MinZoom = 3f;
    [SerializeField, Min(1f)] private float m_StartingZoom = 6f;
    [SerializeField, Min(1f)] private float m_MaxZoom = 24f;
    [SerializeField, Min(0.01f)] private float m_MouseZoomSpeed = 1f;
    [SerializeField, Min(0.001f)] private float m_PinchZoomSpeed = 0.01f;
    [SerializeField] private Tilemap m_BoundsTilemap;
    [SerializeField] private string m_BoundsTilemapName = "Ground";

    private const float BoundsZoomAllowance = 1.1f;

    private Camera m_Camera;
    private Bounds m_WorldBounds;
    private bool m_HasWorldBounds;
    private bool m_IsPanning;
    private int m_PanButton;
    private Vector2 m_PreviousPointerPosition;
    private Vector2 m_TouchStartPosition;
    private float m_PreviousPinchDistance;

    private void Awake()
    {
        m_Camera = GetComponent<Camera>();
        if (m_Camera == null)
        {
            Debug.LogError("CameraController2D must be attached to a Camera.", this);
            enabled = false;
            return;
        }

        m_Camera.orthographicSize = Mathf.Max(m_Camera.orthographicSize, m_StartingZoom);
        FindBoundsTilemap();
        ConstrainZoomToBounds();
        ClampCameraToBounds();
    }

    private void Update()
    {
        if (Input.touchCount > 0)
        {
            HandleTouchInput();
        }
        else
        {
            m_PreviousPinchDistance = 0f;
            HandleMouseInput();
        }

        ConstrainZoomToBounds();
        ClampCameraToBounds();
    }

    private void HandleMouseInput()
    {
        if (Input.mouseScrollDelta.y != 0f && !IsPointerOverUI(-1))
        {
            SetZoom(m_Camera.orthographicSize - Input.mouseScrollDelta.y * m_MouseZoomSpeed);
        }

        if (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
        {
            if (!IsPointerOverUI(-1))
            {
                m_PanButton = Input.GetMouseButtonDown(1) ? 1 : 2;
                m_PreviousPointerPosition = Input.mousePosition;
                m_IsPanning = true;
            }
        }

        if (!m_IsPanning)
        {
            return;
        }

        if (!Input.GetMouseButton(m_PanButton))
        {
            m_IsPanning = false;
            return;
        }

        Vector2 currentPosition = Input.mousePosition;
        Vector3 previousWorldPosition = ScreenToWorld(m_PreviousPointerPosition);
        Vector3 currentWorldPosition = ScreenToWorld(currentPosition);
        transform.position += previousWorldPosition - currentWorldPosition;
        m_PreviousPointerPosition = currentPosition;
    }

    private void HandleTouchInput()
    {
        if (Input.touchCount == 0)
        {
            m_PreviousPinchDistance = 0f;
            m_IsPanning = false;
            return;
        }

        if (Input.touchCount == 1)
        {
            Touch touch = Input.GetTouch(0);
            if (touch.phase == TouchPhase.Began)
            {
                m_TouchStartPosition = touch.position;
                m_PreviousPointerPosition = touch.position;
                m_IsPanning = !IsPointerOverUI(touch.fingerId);
            }
            else if (m_IsPanning &&
                     Vector2.Distance(m_TouchStartPosition, touch.position) >= 10f)
            {
                Vector3 previousWorldPosition = ScreenToWorld(m_PreviousPointerPosition);
                Vector3 currentWorldPosition = ScreenToWorld(touch.position);
                transform.position += previousWorldPosition - currentWorldPosition;
                m_PreviousPointerPosition = touch.position;
            }

            m_PreviousPinchDistance = 0f;
            return;
        }

        Touch firstTouch = Input.GetTouch(0);
        Touch secondTouch = Input.GetTouch(1);
        if (IsPointerOverUI(firstTouch.fingerId) || IsPointerOverUI(secondTouch.fingerId))
        {
            m_PreviousPinchDistance = 0f;
            return;
        }

        float currentDistance = Vector2.Distance(firstTouch.position, secondTouch.position);
        if (m_PreviousPinchDistance > 0f)
        {
            SetZoom(m_Camera.orthographicSize -
                (currentDistance - m_PreviousPinchDistance) * m_PinchZoomSpeed);
        }

        m_PreviousPinchDistance = currentDistance;
        m_IsPanning = false;
    }

    private void SetZoom(float zoom)
    {
        float maxZoom = GetEffectiveMaxZoom();
        float minZoom = Mathf.Min(m_MinZoom, maxZoom);
        m_Camera.orthographicSize = Mathf.Clamp(zoom, minZoom, maxZoom);
    }

    private void FindBoundsTilemap()
    {
        if (m_BoundsTilemap == null)
        {
            foreach (Tilemap tilemap in FindObjectsByType<Tilemap>())
            {
                if (tilemap.name == m_BoundsTilemapName)
                {
                    m_BoundsTilemap = tilemap;
                    break;
                }
            }
        }

        if (m_BoundsTilemap == null)
        {
            Debug.LogError(
                $"Camera bounds require a Tilemap named '{m_BoundsTilemapName}'.",
                this);
            return;
        }

        BoundsInt cells = m_BoundsTilemap.cellBounds;
        if (cells.size.x <= 0 || cells.size.y <= 0)
        {
            Debug.LogError($"Camera bounds Tilemap '{m_BoundsTilemap.name}' has no painted cells.", this);
            return;
        }

        Vector3Int bottomLeftCell = new(cells.xMin, cells.yMin, cells.zMin);
        Vector3Int bottomRightCell = new(cells.xMax, cells.yMin, cells.zMin);
        Vector3Int topLeftCell = new(cells.xMin, cells.yMax, cells.zMin);
        Vector3Int topRightCell = new(cells.xMax, cells.yMax, cells.zMin);
        Vector3 bottomLeft = m_BoundsTilemap.CellToWorld(bottomLeftCell);
        m_WorldBounds = new Bounds(bottomLeft, Vector3.zero);
        m_WorldBounds.Encapsulate(m_BoundsTilemap.CellToWorld(bottomRightCell));
        m_WorldBounds.Encapsulate(m_BoundsTilemap.CellToWorld(topLeftCell));
        m_WorldBounds.Encapsulate(m_BoundsTilemap.CellToWorld(topRightCell));
        m_HasWorldBounds = true;
    }

    private float GetEffectiveMaxZoom()
    {
        if (!m_HasWorldBounds)
        {
            return m_MaxZoom;
        }

        float maxZoomForHeight = m_WorldBounds.size.y * 0.5f * BoundsZoomAllowance;
        float maxZoomForWidth = m_WorldBounds.size.x / (2f * m_Camera.aspect) * BoundsZoomAllowance;
        return Mathf.Max(0.01f, Mathf.Min(m_MaxZoom, maxZoomForHeight, maxZoomForWidth));
    }

    private void ConstrainZoomToBounds()
    {
        if (!m_Camera.orthographic)
        {
            return;
        }

        float maxZoom = GetEffectiveMaxZoom();
        float minZoom = Mathf.Min(m_MinZoom, maxZoom);
        m_Camera.orthographicSize = Mathf.Clamp(m_Camera.orthographicSize, minZoom, maxZoom);
    }

    private void ClampCameraToBounds()
    {
        if (!m_HasWorldBounds || !m_Camera.orthographic)
        {
            return;
        }

        float halfHeight = m_Camera.orthographicSize;
        float halfWidth = halfHeight * m_Camera.aspect;
        Vector3 position = transform.position;
        position.x = ClampAxis(
            position.x,
            m_WorldBounds.min.x + halfWidth,
            m_WorldBounds.max.x - halfWidth,
            m_WorldBounds.center.x);
        position.y = ClampAxis(
            position.y,
            m_WorldBounds.min.y + halfHeight,
            m_WorldBounds.max.y - halfHeight,
            m_WorldBounds.center.y);
        transform.position = position;
    }

    private static float ClampAxis(float value, float minimum, float maximum, float center)
    {
        return minimum > maximum ? center : Mathf.Clamp(value, minimum, maximum);
    }

    private Vector3 ScreenToWorld(Vector2 screenPosition)
    {
        return m_Camera.ScreenToWorldPoint(new Vector3(
            screenPosition.x,
            screenPosition.y,
            Mathf.Abs(m_Camera.transform.position.z)));
    }

    private static bool IsPointerOverUI(int pointerId)
    {
        return EventSystem.current != null &&
            EventSystem.current.IsPointerOverGameObject(pointerId);
    }
}
