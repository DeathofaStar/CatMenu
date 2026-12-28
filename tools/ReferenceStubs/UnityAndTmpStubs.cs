using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;

namespace UnityEngine
{
    [Flags]
    public enum HideFlags { None = 0, HideInHierarchy = 1, DontSave = 52, HideAndDontSave = 61 }

    public enum RenderMode { ScreenSpaceOverlay = 0, ScreenSpaceCamera = 1, WorldSpace = 2 }

    public enum TextAnchor
    {
        UpperLeft = 0, UpperCenter = 1, UpperRight = 2,
        MiddleLeft = 3, MiddleCenter = 4, MiddleRight = 5,
        LowerLeft = 6, LowerCenter = 7, LowerRight = 8
    }

    public enum KeyCode
    {
        None = 0, Backspace = 8, Tab = 9, Return = 13, Escape = 27, Space = 32,
        Alpha0 = 48, Alpha1 = 49, Alpha2 = 50, Alpha3 = 51, Alpha4 = 52,
        Alpha5 = 53, Alpha6 = 54, Alpha7 = 55, Alpha8 = 56, Alpha9 = 57,
        A = 97, B = 98, C = 99, D = 100, E = 101, F = 102, G = 103, H = 104,
        I = 105, J = 106, K = 107, L = 108, M = 109, N = 110, O = 111, P = 112,
        Q = 113, R = 114, S = 115, T = 116, U = 117, V = 118, W = 119, X = 120,
        Y = 121, Z = 122, Delete = 127, KeypadEnter = 271,
        UpArrow = 273, DownArrow = 274, RightArrow = 275, LeftArrow = 276,
        Insert = 277, Home = 278, End = 279, PageUp = 280, PageDown = 281,
        F1 = 282, F2 = 283, F3 = 284, F4 = 285, F5 = 286, F6 = 287,
        F7 = 288, F8 = 289, F9 = 290, F10 = 291, F11 = 292, F12 = 293,
        RightShift = 303, LeftShift = 304, RightControl = 305, LeftControl = 306,
        RightAlt = 307, LeftAlt = 308, RightCommand = 309, LeftCommand = 310, AltGr = 313
    }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero => new Vector2(0f, 0f);
        public static Vector2 one => new Vector2(1f, 1f);
        public float magnitude => (float)Math.Sqrt(x * x + y * y);
        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
        public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
    }

    public struct Vector2Int
    {
        public int x, y;
        public Vector2Int(int x, int y) { this.x = x; this.y = y; }
        public static Vector2Int zero => new Vector2Int(0, 0);
        public static Vector2Int one => new Vector2Int(1, 1);
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z = 0f) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 one => new Vector3(1f, 1f, 1f);
        public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
        public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0f);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
    }

    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Vector4 zero => new Vector4(0f, 0f, 0f, 0f);
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }
        public float xMin => x;
        public float yMin => y;
        public float xMax => x + width;
        public float yMax => y + height;
        public Vector2 size => new Vector2(width, height);
        public Vector2 center => new Vector2(x + width * 0.5f, y + height * 0.5f);
        public bool Contains(Vector2 point) => point.x >= xMin && point.x < xMax && point.y >= yMin && point.y < yMax;
    }

    public struct RectInt
    {
        public int x, y, width, height;
        public RectInt(int x, int y, int width, int height) { this.x = x; this.y = y; this.width = width; this.height = height; }
        public bool Contains(Vector2Int pos) => pos.x >= x && pos.x < x + width && pos.y >= y && pos.y < y + height;
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white => new Color(1f, 1f, 1f, 1f);
        public static Color black => new Color(0f, 0f, 0f, 1f);
        public static Color clear => new Color(0f, 0f, 0f, 0f);
        public static Color red => new Color(1f, 0.2f, 0.2f, 1f);
        public static Color green => new Color(0.2f, 1f, 0.4f, 1f);
        public static Color yellow => new Color(1f, 0.9f, 0.2f, 1f);
        public static Color cyan => new Color(0.3f, 0.9f, 1f, 1f);
        public static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        }
    }

    public struct Color32
    {
        public byte r, g, b, a;
        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static implicit operator Color32(Color c) =>
            new Color32((byte)(Math.Clamp(c.r, 0f, 1f) * 255f), (byte)(Math.Clamp(c.g, 0f, 1f) * 255f),
                        (byte)(Math.Clamp(c.b, 0f, 1f) * 255f), (byte)(Math.Clamp(c.a, 0f, 1f) * 255f));
        public static implicit operator Color(Color32 c) => new Color(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);
    }

    public class RectOffset
    {
        public int left, right, top, bottom;
        public RectOffset() { }
        public RectOffset(int left, int right, int top, int bottom) { this.left = left; this.right = right; this.top = top; this.bottom = bottom; }
    }

    public class Object : Il2CppObjectBase
    {
        public string name { get; set; } = "";
        public HideFlags hideFlags { get; set; }
        public Object() { }
        public Object(IntPtr ptr) : base(ptr) { }
        public static void DontDestroyOnLoad(Object target) { }
        public static void Destroy(Object obj) { }
        public static void DestroyImmediate(Object obj) { }
        public static T FindObjectOfType<T>() where T : Object => null;
        public static T[] FindObjectsOfType<T>() where T : Object => Array.Empty<T>();
    }

    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        public Transform transform => gameObject?.transform;
        public Component() { }
        public Component(IntPtr ptr) : base(ptr) { }
        public T GetComponent<T>() where T : class => gameObject?.GetComponent<T>();
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : class => gameObject != null ? gameObject.GetComponentsInChildren<T>(includeInactive) : Array.Empty<T>();
    }

    public class Transform : Component
    {
        private readonly List<Transform> _children = new List<Transform>();
        public Transform parent { get; private set; }
        public Vector3 localPosition { get; set; }
        public Vector3 localScale { get; set; } = Vector3.one;
        public int childCount => _children.Count;
        public Transform() { }
        public Transform(IntPtr ptr) : base(ptr) { }
        public void SetParent(Transform parentTransform, bool worldPositionStays = true)
        {
            parent?._children.Remove(this);
            parent = parentTransform;
            if (parentTransform != null && !parentTransform._children.Contains(this))
                parentTransform._children.Add(this);
        }
        public Transform GetChild(int index) => _children[index];
        public void SetAsLastSibling() { }
    }

    public class RectTransform : Transform
    {
        public enum Axis { Horizontal = 0, Vertical = 1 }
        public Vector2 anchorMin { get; set; }
        public Vector2 anchorMax { get; set; } = Vector2.one;
        public Vector2 pivot { get; set; } = new Vector2(0.5f, 0.5f);
        public Vector2 anchoredPosition { get; set; }
        public Vector2 sizeDelta { get; set; } = new Vector2(100f, 30f);
        public Vector2 offsetMin { get; set; }
        public Vector2 offsetMax { get; set; }
        public Rect rect => new Rect(-sizeDelta.x * pivot.x, -sizeDelta.y * pivot.y, sizeDelta.x, sizeDelta.y);
        public RectTransform() { }
        public RectTransform(IntPtr ptr) : base(ptr) { }
        public void SetSizeWithCurrentAnchors(Axis axis, float size)
        {
            sizeDelta = axis == Axis.Horizontal ? new Vector2(size, sizeDelta.y) : new Vector2(sizeDelta.x, size);
        }
    }

    public class GameObject : Object
    {
        private readonly List<Component> _components = new List<Component>();
        public Transform transform { get; private set; }
        public bool activeSelf { get; private set; } = true;
        public bool activeInHierarchy => activeSelf;
        public GameObject() : this("") { }
        public GameObject(string name)
        {
            this.name = name;
            var rt = new RectTransform { gameObject = this };
            transform = rt;
            _components.Add(rt);
        }
        public GameObject(IntPtr ptr) : base(ptr)
        {
            var rt = new RectTransform { gameObject = this };
            transform = rt;
            _components.Add(rt);
        }
        public void SetActive(bool value) { activeSelf = value; }
        public T AddComponent<T>() where T : Component
        {
            if (typeof(T) == typeof(RectTransform) && transform is T existingRt) return existingRt;
            Component instance;
            var ctorPtr = typeof(T).GetConstructor(new[] { typeof(IntPtr) });
            var ctorEmpty = typeof(T).GetConstructor(Type.EmptyTypes);
            if (ctorEmpty != null) instance = (Component)ctorEmpty.Invoke(null);
            else if (ctorPtr != null) instance = (Component)ctorPtr.Invoke(new object[] { new IntPtr(GetHashCode() + _components.Count + 1) });
            else throw new InvalidOperationException("Cannot instantiate " + typeof(T).FullName);
            instance.gameObject = this;
            _components.Add(instance);
            return (T)instance;
        }
        public T GetComponent<T>() where T : class
        {
            foreach (var c in _components) if (c is T match) return match;
            return null;
        }
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : class
        {
            var list = new List<T>();
            void Walk(GameObject go)
            {
                if (go == null || (!includeInactive && !go.activeSelf)) return;
                foreach (var c in go._components) if (c is T m) list.Add(m);
                for (int i = 0; i < go.transform.childCount; i++) Walk(go.transform.GetChild(i)?.gameObject);
            }
            Walk(this);
            return list.ToArray();
        }
    }

    public class Behaviour : Component
    {
        public bool enabled { get; set; } = true;
        public bool isActiveAndEnabled => enabled && (gameObject?.activeSelf ?? true);
        public Behaviour() { }
        public Behaviour(IntPtr ptr) : base(ptr) { }
    }

    public class MonoBehaviour : Behaviour
    {
        public MonoBehaviour() { }
        public MonoBehaviour(IntPtr ptr) : base(ptr) { }
    }

    public class Canvas : Behaviour
    {
        public RenderMode renderMode { get; set; }
        public bool overrideSorting { get; set; }
        public int sortingOrder { get; set; }
        public bool pixelPerfect { get; set; }
        public float scaleFactor { get; set; } = 1f;
    }

    public class CanvasGroup : Behaviour
    {
        public float alpha { get; set; } = 1f;
        public bool interactable { get; set; } = true;
        public bool blocksRaycasts { get; set; } = true;
    }

    public class Texture2D : Object
    {
        public int width { get; }
        public int height { get; }
        public Texture2D(int w = 4, int h = 4) { width = w; height = h; }
    }

    public class Sprite : Object { }

    public class Camera : Behaviour
    {
        public static Camera main { get; set; }
        public static Camera[] allCameras { get; set; } = Array.Empty<Camera>();
    }

    public enum ParticleSystemStopBehavior
    {
        StopEmittingAndClear = 0,
        StopEmitting = 1
    }

    public class ParticleSystem : Component
    {
        public void Stop(bool withChildren, ParticleSystemStopBehavior stopBehavior) { }
        public void Clear(bool withChildren = true) { }
    }

    public class AudioListener : Behaviour
    {
        public static float volume { get; set; } = 1f;
    }

    public static class Time
    {
        public static float time { get; set; } = 1f;
        public static float unscaledTime { get; set; } = 1f;
        public static float deltaTime { get; set; } = 0.016f;
        public static float unscaledDeltaTime { get; set; } = 0.016f;
        public static float fixedDeltaTime { get; set; } = 0.02f;
        public static float timeScale { get; set; } = 1f;
        public static int frameCount { get; set; } = 1;
    }

    public static class Screen
    {
        public static int width { get; set; } = 2560;
        public static int height { get; set; } = 1440;
    }

    public static class Input
    {
        public static Vector3 mousePosition => Vector3.zero;
        public static Vector2 mouseScrollDelta => Vector2.zero;
        public static bool anyKeyDown => false;
        public static string inputString => "";
        public static bool GetMouseButtonDown(int button) => false;
        public static bool GetMouseButton(int button) => false;
        public static bool GetMouseButtonUp(int button) => false;
    }

    public static class Application
    {
        public static int targetFrameRate { get; set; } = -1;
        public static bool runInBackground => true;
    }

    public static class QualitySettings
    {
        public static int vSyncCount { get; set; }
    }
}

namespace UnityEngine.InputSystem.Controls
{
    public class ButtonControl : Il2CppObjectBase
    {
        public bool isPressed { get; set; }
        public bool wasPressedThisFrame { get; set; }
        public bool wasReleasedThisFrame { get; set; }
    }

    public class KeyControl : ButtonControl { }
}

namespace UnityEngine.InputSystem
{
    using UnityEngine.InputSystem.Controls;

    public enum Key
    {
        None = 0, Space = 1, Enter = 2, Tab = 3, Backquote = 4, Quote = 5,
        Semicolon = 6, Comma = 7, Period = 8, Slash = 9, Backslash = 10,
        LeftBracket = 11, RightBracket = 12, Minus = 13, Equals = 14,
        A = 15, B = 16, C = 17, D = 18, E = 19, F = 20, G = 21, H = 22,
        I = 23, J = 24, K = 25, L = 26, M = 27, N = 28, O = 29, P = 30,
        Q = 31, R = 32, S = 33, T = 34, U = 35, V = 36, W = 37, X = 38,
        Y = 39, Z = 40,
        Digit1 = 41, Digit2 = 42, Digit3 = 43, Digit4 = 44, Digit5 = 45,
        Digit6 = 46, Digit7 = 47, Digit8 = 48, Digit9 = 49, Digit0 = 50,
        LeftShift = 51, RightShift = 52, LeftAlt = 53, RightAlt = 54,
        LeftCtrl = 55, RightCtrl = 56, LeftMeta = 57, RightMeta = 58,
        Escape = 60, LeftArrow = 61, RightArrow = 62, UpArrow = 63, DownArrow = 64,
        Backspace = 65, PageDown = 66, PageUp = 67, Home = 68, End = 69,
        Insert = 70, Delete = 71, NumpadEnter = 77,
        F1 = 94, F2 = 95, F3 = 96, F4 = 97, F5 = 98, F6 = 99,
        F7 = 100, F8 = 101, F9 = 102, F10 = 103, F11 = 104, F12 = 105
    }

    public class Keyboard : Il2CppObjectBase
    {
        public static Keyboard current { get; set; }
        public KeyControl this[Key key] => null;
    }
}

namespace UnityEngine.Events
{
    public class UnityAction : Il2CppObjectBase
    {
        private readonly Action _action;
        public UnityAction(Action action) { _action = action; }
        public UnityAction(IntPtr ptr) : base(ptr) { }
        public void Invoke() => _action?.Invoke();
        public static implicit operator UnityAction(Action action) => action == null ? null : new UnityAction(action);
    }

    public class UnityAction<T0> : Il2CppObjectBase
    {
        private readonly Action<T0> _action;
        public UnityAction(Action<T0> action) { _action = action; }
        public UnityAction(IntPtr ptr) : base(ptr) { }
        public void Invoke(T0 arg0) => _action?.Invoke(arg0);
        public static implicit operator UnityAction<T0>(Action<T0> action) => action == null ? null : new UnityAction<T0>(action);
    }

    public class UnityEventBase : Il2CppObjectBase
    {
        public void RemoveAllListeners() { }
    }

    public class UnityEvent : UnityEventBase
    {
        private readonly List<UnityAction> _listeners = new List<UnityAction>();
        public void AddListener(UnityAction call) { if (call != null) _listeners.Add(call); }
        public void Invoke() { foreach (var l in _listeners) l?.Invoke(); }
    }

    public class UnityEvent<T0> : UnityEventBase
    {
        private readonly List<UnityAction<T0>> _listeners = new List<UnityAction<T0>>();
        public void AddListener(UnityAction<T0> call) { if (call != null) _listeners.Add(call); }
        public void Invoke(T0 arg0) { foreach (var l in _listeners) l?.Invoke(arg0); }
    }
}

namespace UnityEngine.EventSystems
{
    public class UIBehaviour : MonoBehaviour
    {
        public UIBehaviour() { }
        public UIBehaviour(IntPtr ptr) : base(ptr) { }
    }

    public class EventSystem : UIBehaviour
    {
        public static EventSystem current { get; set; }
        public GameObject currentSelectedGameObject { get; set; }
        public void SetSelectedGameObject(GameObject selected) { currentSelectedGameObject = selected; }
    }

    public class StandaloneInputModule : UIBehaviour { }
    public class PointerEventData : Il2CppObjectBase { public Vector2 position { get; set; } }
}

namespace UnityEngine.UI
{
    using UnityEngine.Events;
    using UnityEngine.EventSystems;

    public struct UIVertex
    {
        public Vector3 position;
        public Color32 color;
        public Vector4 uv0;
        public static UIVertex simpleVert => new UIVertex { color = new Color32(255, 255, 255, 255) };
    }

    public class VertexHelper : Il2CppObjectBase
    {
        private readonly List<UIVertex> _verts = new List<UIVertex>();
        private readonly List<int> _tris = new List<int>();
        public int currentVertCount => _verts.Count;
        public void Clear() { _verts.Clear(); _tris.Clear(); }
        public void AddVert(Vector3 position, Color32 color, Vector2 uv0)
        {
            _verts.Add(new UIVertex { position = position, color = color, uv0 = new Vector4(uv0.x, uv0.y, 0f, 0f) });
        }
        public void AddVert(UIVertex v) => _verts.Add(v);
        public void AddTriangle(int idx0, int idx1, int idx2) { _tris.Add(idx0); _tris.Add(idx1); _tris.Add(idx2); }
    }

    public class Graphic : UIBehaviour
    {
        public Color color { get; set; } = Color.white;
        public bool raycastTarget { get; set; } = true;
        public RectTransform rectTransform => gameObject?.transform as RectTransform;
        public Canvas canvas => gameObject?.GetComponent<Canvas>();
        public Graphic() { }
        public Graphic(IntPtr ptr) : base(ptr) { }
        public void SetVerticesDirty() { }
        public void SetAllDirty() { }
        public virtual void OnPopulateMesh(VertexHelper vh) { }
    }

    public class MaskableGraphic : Graphic
    {
        public bool maskable { get; set; } = true;
        public MaskableGraphic() { }
        public MaskableGraphic(IntPtr ptr) : base(ptr) { }
    }

    public class Image : MaskableGraphic
    {
        public enum Type { Simple = 0, Sliced = 1, Tiled = 2, Filled = 3 }
        public Sprite sprite { get; set; }
        public Type type { get; set; }
        public float fillAmount { get; set; } = 1f;
    }

    public class RawImage : MaskableGraphic
    {
        public Texture2D texture { get; set; }
    }

    public struct ColorBlock
    {
        public Color normalColor { get; set; }
        public Color highlightedColor { get; set; }
        public Color pressedColor { get; set; }
        public Color selectedColor { get; set; }
        public Color disabledColor { get; set; }
        public float colorMultiplier { get; set; }
        public float fadeDuration { get; set; }
        public static ColorBlock defaultColorBlock => new ColorBlock
        {
            normalColor = Color.white, highlightedColor = Color.white, pressedColor = Color.white,
            selectedColor = Color.white, disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.5f),
            colorMultiplier = 1f, fadeDuration = 0.08f
        };
    }

    public class Selectable : UIBehaviour
    {
        public bool interactable { get; set; } = true;
        public Graphic targetGraphic { get; set; }
        public ColorBlock colors { get; set; } = ColorBlock.defaultColorBlock;
    }

    public class Button : Selectable
    {
        public class ButtonClickedEvent : UnityEvent { }
        public ButtonClickedEvent onClick { get; set; } = new ButtonClickedEvent();
    }

    public class Toggle : Selectable
    {
        public class ToggleEvent : UnityEvent<bool> { }
        public bool isOn { get; set; }
        public Graphic graphic { get; set; }
        public ToggleEvent onValueChanged { get; set; } = new ToggleEvent();
    }

    public class Slider : Selectable
    {
        public enum Direction { LeftToRight = 0, RightToLeft = 1, BottomToTop = 2, TopToBottom = 3 }
        public class SliderEvent : UnityEvent<float> { }
        public float minValue { get; set; }
        public float maxValue { get; set; } = 1f;
        public float value { get; set; }
        public bool wholeNumbers { get; set; }
        public RectTransform fillRect { get; set; }
        public RectTransform handleRect { get; set; }
        public Direction direction { get; set; }
        public SliderEvent onValueChanged { get; set; } = new SliderEvent();
    }

    public class InputField : Selectable
    {
        public string text { get; set; } = "";
        public bool isFocused { get; set; }
    }

    public class Scrollbar : Selectable { }

    public class ScrollRect : UIBehaviour
    {
        public enum MovementType { Unrestricted = 0, Elastic = 1, Clamped = 2 }
        public RectTransform content { get; set; }
        public RectTransform viewport { get; set; }
        public bool horizontal { get; set; }
        public bool vertical { get; set; } = true;
        public MovementType movementType { get; set; } = MovementType.Clamped;
        public float scrollSensitivity { get; set; } = 24f;
        public Scrollbar verticalScrollbar { get; set; }
        public float verticalNormalizedPosition { get; set; } = 1f;
        public Vector2 normalizedPosition { get; set; } = Vector2.one;
    }

    public class RectMask2D : UIBehaviour { }
    public class Mask : UIBehaviour { public bool showMaskGraphic { get; set; } = true; }

    public class CanvasScaler : UIBehaviour
    {
        public enum ScaleMode { ConstantPixelSize = 0, ScaleWithScreenSize = 1, ConstantPhysicalSize = 2 }
        public enum ScreenMatchMode { MatchWidthOrHeight = 0, Expand = 1, Shrink = 2 }
        public ScaleMode uiScaleMode { get; set; }
        public Vector2 referenceResolution { get; set; } = new Vector2(1920f, 1080f);
        public ScreenMatchMode screenMatchMode { get; set; }
        public float matchWidthOrHeight { get; set; } = 0.5f;
        public float scaleFactor { get; set; } = 1f;
    }

    public class GraphicRaycaster : UIBehaviour { }

    public class LayoutElement : UIBehaviour
    {
        public float minWidth { get; set; } = -1f;
        public float minHeight { get; set; } = -1f;
        public float preferredWidth { get; set; } = -1f;
        public float preferredHeight { get; set; } = -1f;
        public float flexibleWidth { get; set; } = -1f;
        public float flexibleHeight { get; set; } = -1f;
        public bool ignoreLayout { get; set; }
    }

    public class ContentSizeFitter : UIBehaviour
    {
        public enum FitMode { Unconstrained = 0, MinSize = 1, PreferredSize = 2 }
        public FitMode horizontalFit { get; set; }
        public FitMode verticalFit { get; set; }
    }

    public abstract class LayoutGroup : UIBehaviour
    {
        public RectOffset padding { get; set; } = new RectOffset();
        public TextAnchor childAlignment { get; set; }
    }

    public abstract class HorizontalOrVerticalLayoutGroup : LayoutGroup
    {
        public float spacing { get; set; }
        public bool childControlWidth { get; set; } = true;
        public bool childControlHeight { get; set; } = true;
        public bool childForceExpandWidth { get; set; }
        public bool childForceExpandHeight { get; set; }
    }

    public class HorizontalLayoutGroup : HorizontalOrVerticalLayoutGroup { }
    public class VerticalLayoutGroup : HorizontalOrVerticalLayoutGroup { }

    public class GridLayoutGroup : LayoutGroup
    {
        public enum Constraint { Flexible = 0, FixedColumnCount = 1, FixedRowCount = 2 }
        public Vector2 cellSize { get; set; } = new Vector2(40f, 40f);
        public Vector2 spacing { get; set; }
        public Constraint constraint { get; set; }
        public int constraintCount { get; set; } = 1;
    }

    public static class LayoutRebuilder
    {
        public static void ForceRebuildLayoutImmediate(RectTransform layoutRoot) { }
    }
}

namespace TMPro
{
    using UnityEngine;
    using UnityEngine.Events;
    using UnityEngine.UI;

    public enum TextAlignmentOptions
    {
        TopLeft = 257, Top = 258, TopRight = 260,
        Left = 513, Center = 514, Right = 516,
        BottomLeft = 1025, Bottom = 1026, BottomRight = 1028,
        MidlineLeft = 4097, Midline = 4098, MidlineRight = 4100
    }

    public enum TextOverflowModes { Overflow = 0, Ellipsis = 1, Masking = 2, Truncate = 3 }

    [Flags]
    public enum FontStyles { Normal = 0, Bold = 1, Italic = 2, UpperCase = 16 }

    public struct VertexGradient
    {
        public Color topLeft, topRight, bottomLeft, bottomRight;
        public VertexGradient(Color color) { topLeft = topRight = bottomLeft = bottomRight = color; }
        public VertexGradient(Color tl, Color tr, Color bl, Color br) { topLeft = tl; topRight = tr; bottomLeft = bl; bottomRight = br; }
    }

    public class TMP_FontAsset : UnityEngine.Object { }

    public class TMP_Text : MaskableGraphic
    {
        public string text { get; set; } = "";
        public TMP_FontAsset font { get; set; }
        public float fontSize { get; set; } = 16f;
        public float fontSizeMin { get; set; } = 10f;
        public float fontSizeMax { get; set; } = 24f;
        public bool enableAutoSizing { get; set; }
        public FontStyles fontStyle { get; set; }
        public bool enableVertexGradient { get; set; }
        public VertexGradient colorGradient { get; set; }
        public TextAlignmentOptions alignment { get; set; } = TextAlignmentOptions.MidlineLeft;
        public bool enableWordWrapping { get; set; } = true;
        public TextOverflowModes overflowMode { get; set; } = TextOverflowModes.Overflow;
        public bool richText { get; set; } = true;
        public Vector4 margin { get; set; }
        public Vector2 GetPreferredValues(string str) => new Vector2((str?.Length ?? 0) * fontSize * 0.55f, fontSize * 1.3f);
    }

    public class TextMeshProUGUI : TMP_Text { }

    public class TMP_InputField : Selectable
    {
        public enum LineType { SingleLine = 0, MultiLineSubmit = 1, MultiLineNewline = 2 }
        public enum ContentType { Standard = 0, IntegerNumber = 2, DecimalNumber = 3 }
        public class SubmitEvent : UnityEvent<string> { }
        public class OnChangeEvent : UnityEvent<string> { }

        public string text { get; set; } = "";
        public RectTransform textViewport { get; set; }
        public TMP_Text textComponent { get; set; }
        public Graphic placeholder { get; set; }
        public bool isFocused { get; set; }
        public int characterLimit { get; set; }
        public LineType lineType { get; set; }
        public ContentType contentType { get; set; }
        public Color caretColor { get; set; } = Color.white;
        public Color selectionColor { get; set; } = new Color(0.6f, 0.8f, 1f, 0.35f);
        public bool customCaretColor { get; set; }
        public OnChangeEvent onValueChanged { get; set; } = new OnChangeEvent();
        public SubmitEvent onSubmit { get; set; } = new SubmitEvent();
        public SubmitEvent onEndEdit { get; set; } = new SubmitEvent();
        public void ActivateInputField() { isFocused = true; }
        public void DeactivateInputField() { isFocused = false; }
    }
}
