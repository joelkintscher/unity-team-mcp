// Create a menu with uGUI: canvas, event system, panel, text and a button that calls a method
using UnityEngine.UI;
using UnityEngine.EventSystems;
var canvas = new GameObject("Menu", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)).GetComponent<Canvas>();
Undo.RegisterCreatedObjectUndo(canvas.gameObject, "Create menu");
canvas.renderMode = RenderMode.ScreenSpaceOverlay;
var scaler = canvas.GetComponent<CanvasScaler>();
scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
scaler.referenceResolution = new Vector2(1920, 1080);
scaler.matchWidthOrHeight = 0.5f;

if (Object.FindAnyObjectByType<EventSystem>() == null)
{
    // StandaloneInputModule does not work with the Input System.
    var events = new GameObject("EventSystem", typeof(EventSystem), typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
    Undo.RegisterCreatedObjectUndo(events, "Create menu");
}

RectTransform Add(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 position, Vector2 size, params Type[] types)
{
    var rect = new GameObject(name, types.Prepend(typeof(RectTransform)).ToArray()).GetComponent<RectTransform>();
    rect.SetParent(parent, false);
    (rect.anchorMin, rect.anchorMax, rect.anchoredPosition, rect.sizeDelta) = (anchorMin, anchorMax, position, size);
    return rect;
}
var middle = new Vector2(0.5f, 0.5f);
// Anchors 0 to 1 stretch over the parent; sizeDelta is then what is added to its size.
var panel = Add("Panel", canvas.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, typeof(Image));
panel.GetComponent<Image>().color = new Color(0, 0, 0, 0.6f);
var button = Add("StartButton", panel, middle, middle, new Vector2(0, -60), new Vector2(320, 72), typeof(Image), typeof(Button));

// TextMeshPro needs its resources: Window > TextMeshPro > Import TMP Essential Resources.
var hasTmp = Resources.Load("TMP Settings") != null;
void Label(string name, Transform parent, string text, float size)
{
    var rect = Add(name, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, hasTmp ? typeof(TMPro.TextMeshProUGUI) : typeof(Text));
    if (rect.TryGetComponent<TMPro.TextMeshProUGUI>(out var tmp))
        (tmp.text, tmp.fontSize, tmp.alignment) = (text, size, TMPro.TextAlignmentOptions.Center);
    else if (rect.TryGetComponent<Text>(out var old))
        (old.text, old.fontSize, old.alignment, old.font) = (text, (int)size, TextAnchor.MiddleCenter, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
}
Label("Label", button, "Start", 32);

// A listener that is saved with the scene, as if set in the inspector. AddListener would be gone after a reload.
UnityEditor.Events.UnityEventTools.AddBoolPersistentListener(button.GetComponent<Button>().onClick, panel.gameObject.SetActive, false);
EditorSceneManager.MarkSceneDirty(canvas.gameObject.scene);
return new { listeners = button.GetComponent<Button>().onClick.GetPersistentEventCount(), text = hasTmp ? "TextMeshPro" : "Text" };
