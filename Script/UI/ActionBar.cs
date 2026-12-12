using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class ActionBar : MonoBehaviour
{
    // Container holding the buttons that represent possible unit actions.
    [SerializeField] private Transform m_ActionContainer;

    // Configures buttons for one selected unit.
    public void Show(Unit unit)
    {
        Show(unit == null ? null : new[] { unit });
    }

    // Shows only actions shared by every selected unit.
    public void Show(IReadOnlyList<Unit> units)
    {
        if (m_ActionContainer == null)
        {
            Debug.LogError("ActionBar requires the UI Action Container from the HUD.", this);
            return;
        }

        Button[] buttons = m_ActionContainer.GetComponentsInChildren<Button>(true);
        if (buttons.Length == 0)
        {
            Debug.LogError("ActionBar container has no child Buttons.", m_ActionContainer);
            return;
        }

        var sharedActions = new List<UnitActionSO>();
        if (units != null && units.Count > 0 && units[0] != null)
        {
            foreach (UnitActionSO action in units[0].Actions)
            {
                bool sharedByAll = action != null;
                for (int i = 1; i < units.Count && sharedByAll; i++)
                {
                    sharedByAll = units[i] != null && ContainsAction(units[i], action);
                }

                if (sharedByAll)
                {
                    sharedActions.Add(action);
                }
            }
        }

        m_ActionContainer.gameObject.SetActive(sharedActions.Count > 0);
        if (sharedActions.Count > buttons.Length)
        {
            Debug.LogWarning(
                $"ActionBar has {buttons.Length} slots, but the selected units share {sharedActions.Count} actions.",
                this);
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            ActionButton actionButton = button.GetComponent<ActionButton>();
            if (actionButton == null)
            {
                actionButton = button.gameObject.AddComponent<ActionButton>();
            }

            UnitActionSO action = i < sharedActions.Count
                ? sharedActions[i]
                : null;
            if (action == null)
            {
                actionButton.Hide();
                continue;
            }

            actionButton.Initialize(action, units);
        }
    }

    private static bool ContainsAction(Unit unit, UnitActionSO action)
    {
        foreach (UnitActionSO candidate in unit.Actions)
        {
            if (candidate == action)
            {
                return true;
            }
        }

        return false;
    }

    // Refreshes resource-based enabled states while this action bar is visible.
    public void RefreshActionAvailability(GameManager gameManager)
    {
        if (m_ActionContainer == null || !m_ActionContainer.gameObject.activeInHierarchy)
        {
            return;
        }

        foreach (ActionButton actionButton in m_ActionContainer.GetComponentsInChildren<ActionButton>(true))
        {
            actionButton.RefreshAvailability(gameManager);
        }
    }

}
