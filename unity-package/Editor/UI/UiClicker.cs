using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UnityMcp
{
    [InitializeOnLoad]
    internal static class UiClicker
    {
        static UiClicker() => Playtest.ClickUi = Click;

        private static void Click(GameObject element)
        {
            if (EventSystem.current == null) throw new CommandException("The scene has no EventSystem, so UI cannot be clicked.");
            if (!element.activeInHierarchy) throw new CommandException($"{element.name} is not active.");
            var handler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(element);
            if (handler == null) throw new CommandException($"Nothing on {element.name} or its parents reacts to clicks.");
            var selectable = handler.GetComponent<Selectable>();
            if (selectable != null && !selectable.IsInteractable())
                throw new CommandException($"{handler.name} is not interactable.");

            var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            ExecuteEvents.ExecuteHierarchy(element, pointer, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.ExecuteHierarchy(element, pointer, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.Execute(handler, pointer, ExecuteEvents.pointerClickHandler);
        }
    }
}
