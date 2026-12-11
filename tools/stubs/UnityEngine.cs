// Build-time stub: only the UnityEngine surface this mod touches.
// It is NEVER shipped to players; the real assembly comes from the game.
using System;

namespace UnityEngine
{
    public class Object
    {
        private static int nextInstanceId = 1;
        private readonly int instanceId = System.Threading.Interlocked.Increment(ref nextInstanceId);

        private string nameValue;
        public virtual string name
        {
            get { return nameValue; }
            set { nameValue = value; }
        }
        public static T FindObjectOfType<T>() where T : Object { return null; }
        public static T[] FindObjectsOfType<T>() where T : Object { return new T[0]; }
        public static void DontDestroyOnLoad(Object target) { }
        public static void Destroy(Object target) { }
        public static implicit operator bool(Object obj) { return obj != null; }
        public int GetInstanceID() { return instanceId; }
    }

    public class Component : Object
    {
        internal GameObject gameObjectRef;
        internal Transform transformRef;

        public GameObject gameObject { get { return gameObjectRef; } }
        public Transform transform { get { return transformRef; } }
        public T GetComponent<T>() { return gameObjectRef != null ? gameObjectRef.GetComponent<T>() : default(T); }
        public T[] GetComponents<T>() { return gameObjectRef != null ? gameObjectRef.GetComponents<T>() : new T[0]; }
        public T GetComponentInChildren<T>() { return GetComponent<T>(); }
        public T[] GetComponentsInChildren<T>(bool includeInactive) { return GetComponents<T>(); }
    }

    public class Behaviour : Component
    {
        public bool enabled { get; set; }
    }

    public class MonoBehaviour : Behaviour { }

    public class GameObject : Object
    {
        private readonly Transform ownTransform;
        private readonly System.Collections.Generic.Dictionary<Type, Component> components;

        public GameObject() : this(string.Empty) { }

        public GameObject(string name)
        {
            this.name = name;
            tag = "Untagged";
            components = new System.Collections.Generic.Dictionary<Type, Component>();
            ownTransform = new Transform();
            ownTransform.gameObjectRef = this;
            ownTransform.childList = new System.Collections.Generic.List<Transform>();
        }

        public Transform transform { get { return ownTransform; } }
        public string tag { get; set; }
        public int layer { get; set; }
        public bool activeSelf { get; set; }
        public bool activeInHierarchy { get { return true; } }
        public void SetActive(bool value) { }

        /// <summary>
        /// The stub actually creates components so unit tests can exercise
        /// real registry/sync logic without a Unity player.
        /// </summary>
        public T AddComponent<T>() where T : Component
        {
            Component existing;
            if (components.TryGetValue(typeof(T), out existing))
                return (T)(object)existing;
            object createdObject = System.Activator.CreateInstance(typeof(T), true);
            Component component = (Component)createdObject;
            component.gameObjectRef = this;
            component.transformRef = ownTransform;
            components[typeof(T)] = component;
            return (T)createdObject;
        }

        public T GetComponent<T>()
        {
            Component found;
            if (components.TryGetValue(typeof(T), out found))
                return (T)(object)found;
            return default(T);
        }

        public T[] GetComponents<T>()
        {
            System.Collections.Generic.List<T> list = new System.Collections.Generic.List<T>();
            foreach (Component c in components.Values)
                if (c is T) list.Add((T)(object)c);
            return list.ToArray();
        }

        public T GetComponentInChildren<T>() { return GetComponent<T>(); }
        public T[] GetComponentsInChildren<T>(bool includeInactive) { return GetComponents<T>(); }
        public static GameObject Find(string path) { return null; }
        public static GameObject FindWithTag(string tag) { return null; }
        public static GameObject CreatePrimitive(PrimitiveType type) { return new GameObject(type.ToString()); }
    }

    public enum PrimitiveType { Sphere, Capsule, Cylinder, Cube, Plane, Quad }

    public class Transform : Component
    {
        // Unity's transform.name forwards to gameObject.name; mirror that so
        // path building behaves the same in tests.
        public override string name
        {
            get { return gameObjectRef != null ? gameObjectRef.name : base.name; }
            set
            {
                if (gameObjectRef != null) gameObjectRef.name = value;
                base.name = value;
            }
        }

        internal System.Collections.Generic.List<Transform> childList;
        private Transform parentRef;

        public Transform()
        {
            childList = new System.Collections.Generic.List<Transform>();
            name = string.Empty;
        }

        public Vector3 position { get; set; }
        public Quaternion rotation { get; set; }
        public Vector3 localPosition { get; set; }
        public Quaternion localRotation { get; set; }
        public Vector3 localScale { get; set; }

        public Transform parent
        {
            get { return parentRef; }
            set
            {
                if (parentRef != null)
                    parentRef.childList.Remove(this);
                parentRef = value;
                if (parentRef != null)
                    parentRef.childList.Add(this);
            }
        }

        public int childCount { get { return childList.Count; } }
        public Transform GetChild(int index) { return index >= 0 && index < childList.Count ? childList[index] : null; }
        public Transform Find(string path) { return null; }
        public void SetParent(Transform parent) { this.parent = parent; }
        public void SetParent(Transform parent, bool worldPositionStays) { this.parent = parent; }
        public Vector3 TransformPoint(Vector3 point) { return point; }
        public Vector3 InverseTransformPoint(Vector3 point) { return point; }
    }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero { get { return new Vector2(0f, 0f); } }
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public float sqrMagnitude { get { return x * x + y * y + z * z; } }
        public float magnitude { get { return (float)Math.Sqrt(sqrMagnitude); } }
        public Vector3 normalized { get { float m = magnitude; return m > 1e-6f ? new Vector3(x / m, y / m, z / m) : zero; } }
        public static Vector3 zero { get { return new Vector3(0f, 0f, 0f); } }
        public static Vector3 one { get { return new Vector3(1f, 1f, 1f); } }
        public static Vector3 up { get { return new Vector3(0f, 1f, 0f); } }
        public static Vector3 down { get { return new Vector3(0f, -1f, 0f); } }
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t)
        {
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        }
        public static float Distance(Vector3 a, Vector3 b) { return (a - b).magnitude; }
        public static Vector3 operator +(Vector3 a, Vector3 b) { return new Vector3(a.x + b.x, a.y + b.y, a.z + b.z); }
        public static Vector3 operator -(Vector3 a, Vector3 b) { return new Vector3(a.x - b.x, a.y - b.y, a.z - b.z); }
        public static Vector3 operator *(Vector3 a, float b) { return new Vector3(a.x * b, a.y * b, a.z * b); }
        public static Vector3 operator *(float b, Vector3 a) { return new Vector3(a.x * b, a.y * b, a.z * b); }
        public static bool operator ==(Vector3 a, Vector3 b) { return (a - b).sqrMagnitude < 1e-10f; }
        public static bool operator !=(Vector3 a, Vector3 b) { return !(a == b); }
        public override bool Equals(object other) { return other is Vector3 && this == (Vector3)other; }
        public override int GetHashCode() { return x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2); }
        public override string ToString() { return "(" + x + ", " + y + ", " + z + ")"; }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion identity { get { return new Quaternion(0f, 0f, 0f, 1f); } }

        /// <summary>Unity applies rotations in Z, X, Y order (yaw last).</summary>
        public static Quaternion Euler(float x, float y, float z)
        {
            float rx = x * (float)Math.PI / 180f * 0.5f;
            float ry = y * (float)Math.PI / 180f * 0.5f;
            float rz = z * (float)Math.PI / 180f * 0.5f;

            Quaternion qx = new Quaternion((float)Math.Sin(rx), 0f, 0f, (float)Math.Cos(rx));
            Quaternion qy = new Quaternion(0f, (float)Math.Sin(ry), 0f, (float)Math.Cos(ry));
            Quaternion qz = new Quaternion(0f, 0f, (float)Math.Sin(rz), (float)Math.Cos(rz));

            // Unity order: qy * qx * qz
            return Multiply(Multiply(qy, qx), qz);
        }

        public static Quaternion Euler(Vector3 euler) { return Euler(euler.x, euler.y, euler.z); }

        public static Quaternion Multiply(Quaternion a, Quaternion b)
        {
            return new Quaternion(
                a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
                a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
                a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
                a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        }

        public Vector3 eulerAngles
        {
            get
            {
                // Standard decomposition matching the Euler() order above.
                float sinX = 2f * (w * x - y * z);
                if (sinX > 1f) sinX = 1f;
                if (sinX < -1f) sinX = -1f;
                float pitch = (float)Math.Asin(sinX);

                float yaw = (float)Math.Atan2(2f * (w * y + x * z), 1f - 2f * (x * x + y * y));
                float roll = (float)Math.Atan2(2f * (w * z + x * y), 1f - 2f * (x * x + z * z));

                return new Vector3(pitch * 180f / (float)Math.PI,
                                   yaw * 180f / (float)Math.PI,
                                   roll * 180f / (float)Math.PI);
            }
            set { this = Euler(value); }
        }

        public static Quaternion Slerp(Quaternion a, Quaternion b, float t)
        {
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            float dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
            if (dot < 0f)
            {
                b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
                dot = -dot;
            }
            if (dot > 0.9995f)
            {
                Quaternion lerped = new Quaternion(
                    a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t,
                    a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
                return Normalize(lerped);
            }
            float theta = (float)Math.Acos(dot);
            float sinTheta = (float)Math.Sin(theta);
            float s0 = (float)Math.Sin((1f - t) * theta) / sinTheta;
            float s1 = (float)Math.Sin(t * theta) / sinTheta;
            return new Quaternion(a.x * s0 + b.x * s1, a.y * s0 + b.y * s1, a.z * s0 + b.z * s1, a.w * s0 + b.w * s1);
        }

        private static Quaternion Normalize(Quaternion q)
        {
            float m = (float)Math.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (m < 1e-6f) return identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }

        public static float Angle(Quaternion a, Quaternion b)
        {
            float dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
            dot = Math.Min(Math.Abs(dot), 1f);
            return (float)(Math.Acos(dot) * 2.0 * 180.0 / Math.PI);
        }
    }

    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white { get { return new Color(1f, 1f, 1f, 1f); } }
        public static Color black { get { return new Color(0f, 0f, 0f, 1f); } }
        public static Color clear { get { return new Color(0f, 0f, 0f, 0f); } }
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }
        public bool Contains(Vector2 point)
        {
            return point.x >= x && point.x < x + width && point.y >= y && point.y < y + height;
        }
    }

    public static class Mathf
    {
        public static float Abs(float value) { return Math.Abs(value); }
        public static float Min(float a, float b) { return Math.Min(a, b); }
        public static int Min(int a, int b) { return Math.Min(a, b); }
        public static float Max(float a, float b) { return Math.Max(a, b); }
        public static int Max(int a, int b) { return Math.Max(a, b); }
        public static float Clamp(float value, float min, float max) { return value < min ? min : (value > max ? max : value); }
        public static int Clamp(int value, int min, int max) { return value < min ? min : (value > max ? max : value); }
        public static int RoundToInt(float value) { return (int)Math.Round(value); }
        public static float Floor(float value) { return (float)Math.Floor(value); }
        public static float Exp(float value) { return (float)Math.Exp(value); }
        public static float Sqrt(float value) { return (float)Math.Sqrt(value); }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * Clamp(t, 0f, 1f); }
    }

    public static class Time
    {
        public static float realtimeSinceStartup { get { return 0f; } }
        public static float deltaTime { get { return 0f; } }
        public static float time { get { return 0f; } }
        public static float unscaledDeltaTime { get { return 0f; } }
    }

    public static class Application
    {
        public static bool isPlaying { get { return true; } }
        public static string persistentDataPath { get { return string.Empty; } }
        public static string dataPath { get { return string.Empty; } }
        public static string loadedLevelName { get { return string.Empty; } }
        public static void Quit() { }
    }

    public static class Debug
    {
        public static void Log(object message) { }
        public static void LogWarning(object message) { }
        public static void LogError(object message) { }
        public static void LogException(Exception exception) { }
    }

    public static class Screen
    {
        public static int width { get { return 1920; } }
        public static int height { get { return 1080; } }
    }

    public static class Cursor
    {
        public static bool visible { get; set; }
        public static CursorLockMode lockState { get; set; }
    }

    public enum CursorLockMode { None, Locked, Confined }

    public class Camera : Behaviour
    {
        public static Camera main { get { return null; } }
        public Vector3 WorldToScreenPoint(Vector3 position) { return Vector3.zero; }
    }

    public class Rigidbody : Component
    {
        public bool isKinematic { get; set; }
        public bool useGravity { get; set; }
        public Vector3 position { get; set; }
        public Quaternion rotation { get; set; }
        public Vector3 velocity { get; set; }
        public Vector3 angularVelocity { get; set; }
        public RigidbodyInterpolation interpolation { get; set; }
        public bool IsSleeping() { return false; }
        public void WakeUp() { }
        public void AddForce(Vector3 force) { }
        public void AddForce(Vector3 force, ForceMode mode) { }
        public void AddTorque(Vector3 torque) { }
    }

    public enum RigidbodyInterpolation { None, Interpolate, Extrapolate }
    public enum ForceMode { Force, Acceleration, Impulse, VelocityChange }

    public class Collider : Component { }
    public class BoxCollider : Collider { }
    public class SphereCollider : Collider { }
    public class CapsuleCollider : Collider { }
    public class MeshCollider : Collider { }

    public class CharacterController : Collider
    {
        public bool isGrounded { get { return true; } }
    }

    public class Renderer : Component
    {
        public Material material { get; set; }
    }

    public class MeshRenderer : Renderer { }

    public class Material : Object
    {
        public Material(Shader shader) { }
        public Color color { get; set; }
    }

    public class Shader : Object
    {
        public static Shader Find(string name) { return null; }
    }

    public class Texture : Object { }

    public class Texture2D : Texture
    {
        public Texture2D(int width, int height) { }
        public void SetPixel(int x, int y, Color color) { }
        public void Apply() { }
    }

    public class Font : Object
    {
        public static Font CreateDynamicFontFromOSFont(string[] fontnames, int size) { return null; }
        public static Font CreateDynamicFontFromOSFont(string fontname, int size) { return null; }
    }

    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject { return null; }
    }

    public class GUISkin : ScriptableObject
    {
        public Font font { get; set; }
        public GUIStyle box { get; set; }
        public GUIStyle button { get; set; }
        public GUIStyle label { get; set; }
        public GUIStyle textField { get; set; }
        public GUIStyle window { get; set; }
    }

    public class GUIStyle
    {
        public GUIStyle() { }
        public GUIStyle(GUIStyle other) { }
        public Font font { get; set; }
        public int fontSize { get; set; }
        public bool wordWrap { get; set; }
        public TextAnchor alignment { get; set; }
        public GUIStyleState normal { get; set; }
        public GUIStyleState hover { get; set; }
        public GUIStyleState active { get; set; }
        public Vector2 CalcSize(GUIContent content) { return Vector2.zero; }
    }

    public class GUIStyleState
    {
        public Color textColor { get; set; }
        public Texture2D background { get; set; }
    }

    public enum TextAnchor { UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight }

    public class GUIContent
    {
        public GUIContent() { }
        public GUIContent(string text) { }
    }

    public class GUILayoutOption { }

    public static class GUI
    {
        public static string tooltip;
        public static GUISkin skin { get; set; }
        public static void SetNextControlName(string name) { }
        public static void FocusControl(string name) { }
        public static int depth { get; set; }
        public static Color color { get; set; }
        public static Color backgroundColor { get; set; }
        public static Color contentColor { get; set; }
        public static void Box(Rect position, string text) { }
        public static void Box(Rect position, string text, GUIStyle style) { }
        public static void Label(Rect position, string text, GUIStyle style) { }
        public static void DrawTexture(Rect position, Texture image) { }
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode) { }
    }

    public enum ScaleMode { StretchToFill, ScaleAndCrop, ScaleToFit }

    public static class GUILayout
    {
        public static bool Button(string text) { return false; }
        public static void BeginArea(Rect screenRect) { }
        public static void EndArea() { }
        public static void BeginHorizontal(params GUILayoutOption[] options) { }
        public static void EndHorizontal() { }
        public static void BeginVertical(params GUILayoutOption[] options) { }
        public static void EndVertical() { }
        public static void Label(string text, GUIStyle style, params GUILayoutOption[] options) { }
        public static void Label(string text, params GUILayoutOption[] options) { }
        public static string TextField(string text, params GUILayoutOption[] options) { return text; }
        public static bool Button(string text, GUIStyle style, params GUILayoutOption[] options) { return false; }
        public static bool Button(string text, params GUILayoutOption[] options) { return false; }
        public static GUILayoutOption Width(float width) { return null; }
        public static GUILayoutOption Height(float height) { return null; }
    }

    public static class GUIUtility
    {
        public static string systemCopyBuffer { get; set; }
    }

    public class Event
    {
        public static Event current { get { return null; } }
        public EventType type { get { return EventType.Repaint; } }
        public Vector2 mousePosition { get { return Vector2.zero; } }
        public void Use() { }
    }

    public enum EventType { Repaint, Layout, MouseDown, MouseUp, KeyDown, KeyUp, Used }

    public class Input
    {
        public static bool GetKey(KeyCode key) { return false; }
        public static bool GetKeyDown(KeyCode key) { return false; }
        public static bool GetKeyUp(KeyCode key) { return false; }
        public static float GetAxis(string axis) { return 0f; }
        public static bool GetButton(string button) { return false; }
    }

    public enum KeyCode
    {
        None = 0, Backspace, Tab, Return, Escape, Space,
        A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
        Alpha0, Alpha1, Alpha2, Alpha3, Alpha4, Alpha5, Alpha6, Alpha7, Alpha8, Alpha9,
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
        UpArrow, DownArrow, LeftArrow, RightArrow,
        LeftShift, RightShift, LeftControl, RightControl, LeftAlt, RightAlt,
        Mouse0, Mouse1, Mouse2
    }

    public class AudioClip : Object { }
    public class AudioSource : Behaviour
    {
        public AudioClip clip { get; set; }
        public float volume { get; set; }
        public float pitch { get; set; }
        public bool loop { get; set; }
        public bool playOnAwake { get; set; }
        public void Play() { }
        public void Stop() { }
        public void PlayOneShot(AudioClip clip, float volumeScale) { }
    }

    public static class Resources
    {
        public static T Load<T>(string path) where T : Object { return null; }
    }

    public static class Physics
    {
        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float distance) { hit = default(RaycastHit); return false; }
        public static RaycastHit[] RaycastAll(Vector3 origin, Vector3 direction, float distance) { return new RaycastHit[0]; }
        public static int OverlapSphereNonAlloc(Vector3 position, float radius, Collider[] results) { return 0; }
    }

    public struct RaycastHit
    {
        public Collider collider { get { return null; } }
        public Vector3 point { get { return Vector3.zero; } }
        public Vector3 normal { get { return Vector3.zero; } }
        public float distance { get { return 0f; } }
    }

    public class LayerMask
    {
        public static int NameToLayer(string layerName) { return 0; }
        public static int GetMask(params string[] layerNames) { return 0; }
    }
}

namespace UnityEngine.UI
{
    public class Text : Behaviour
    {
        public string text { get; set; }
    }
}
