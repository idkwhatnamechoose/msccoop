using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace MscCoop.Game
{
    /// <summary>
    /// Assigns stable ids to every synchronisable object in the scene.
    ///
    /// The registry is deliberately *not* limited to a hand-written list of
    /// vanilla parts: anything tagged PART or ITEM with a Rigidbody is picked
    /// up, which is exactly what MSCLoader's own LoadAssets.MakeGameObjectPickable
    /// does for mods. That makes modded items synchronise without any support
    /// from the mod that created them.
    ///
    /// Identity is a path from the scene root (e.g. "YARD/Building/...") plus a
    /// deduplication suffix, so it survives scene reloads and is identical on
    /// both machines as long as they run the same mods.
    /// </summary>
    internal sealed class ObjectRegistry
    {
        private readonly Dictionary<string, RegisteredObject> byPath = new Dictionary<string, RegisteredObject>();
        private readonly Dictionary<uint, RegisteredObject> byId = new Dictionary<uint, RegisteredObject>();
        private readonly Dictionary<int, RegisteredObject> byInstance = new Dictionary<int, RegisteredObject>();

        private float nextRescanAt;

        public int Count { get { return byId.Count; } }
        public int PrefabCount { get; private set; }

        /// <summary>Raised when a previously unknown object appears (spawned by a mod, unloaded from a save, ...).</summary>
        public event Action<RegisteredObject> ObjectDiscovered;

        public void Reset()
        {
            byPath.Clear();
            byId.Clear();
            byInstance.Clear();
            PrefabCount = 0;
            nextRescanAt = 0f;
        }

        /// <summary>
        /// Full rescan of the loaded world. Call once when the game scene has
        /// finished loading, and periodically afterwards (see Tick) to catch
        /// objects spawned later by other mods.
        /// </summary>
        public void RescanAll(GameObject[] roots)
        {
            if (roots == null)
                return;
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject root = roots[i];
                if (root == null)
                    continue;
                ScanTransform(root.transform);
            }
        }

        /// <summary>
        /// Cheap ongoing scan. Scans the world every few seconds on the host so
        /// late-spawned mod objects get an id before the first state packet.
        /// </summary>
        public void Tick(float now, float interval)
        {
            if (now < nextRescanAt)
                return;
            nextRescanAt = now + interval;

            GameObject[] roots = UnityEngine.Object.FindObjectsOfType<GameObject>();
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject go = roots[i];
                if (go == null)
                    continue;
                if (go.transform.parent != null)
                    continue;
                ScanTransform(go.transform);
            }
        }

        private void ScanTransform(Transform transform)
        {
            if (transform == null)
                return;

            if (IsSyncable(transform.gameObject))
                Register(transform.gameObject);

            int childCount = transform.childCount;
            for (int i = 0; i < childCount; i++)
                ScanTransform(transform.GetChild(i));
        }

        /// <summary>
        /// A synchronisable object is a pickable (tag PART/ITEM) that can move
        /// on its own (has a Rigidbody). Vehicles and doors are handled through
        /// their own systems and excluded here to avoid double authority.
        /// </summary>
        public static bool IsSyncable(GameObject go)
        {
            if (go == null)
                return false;
            string tag;
            try
            {
                tag = go.tag;
            }
            catch (Exception)
            {
                return false;
            }
            if (tag != "PART" && tag != "ITEM")
                return false;
            Rigidbody body = go.GetComponent<Rigidbody>();
            if (body == null)
                return false;
            if (go.GetComponent<MscCoopAvatarMarker>() != null)
                return false; // our own visual props
            return true;
        }

        public RegisteredObject Register(GameObject go)
        {
            if (go == null)
                return null;

            int instance = go.GetInstanceID();
            RegisteredObject existing;
            if (byInstance.TryGetValue(instance, out existing))
            {
                if (!existing.IsAlive)
                {
                    byInstance.Remove(instance);
                }
                else
                {
                    return existing;
                }
            }

            string path = BuildPath(go.transform);
            string unique = path;
            int suffix = 1;
            while (byPath.ContainsKey(unique))
            {
                suffix++;
                unique = path + "#" + suffix;
            }

            // Ids must be identical on every machine, so they are derived from
            // the path instead of scan order (which depends on scene iteration
            // order and would silently desynchronise two clients).
            uint id = IdForPath(unique);
            int salt = 0;
            while (byId.ContainsKey(id) && byId[id].Path != unique)
            {
                salt++;
                id = IdForPath(unique + "~" + salt);
            }

            RegisteredObject entry = new RegisteredObject(id, unique, go);
            byPath[unique] = entry;
            byId[entry.Id] = entry;
            byInstance[instance] = entry;

            Action<RegisteredObject> discovered = ObjectDiscovered;
            if (discovered != null)
                discovered(entry);

            return entry;
        }

        /// <summary>
        /// FNV-1a over the path. Paths are stable between machines, so this
        /// yields the same id on host and client without any coordination.
        /// </summary>
        public static uint IdForPath(string path)
        {
            unchecked
            {
                uint hash = 2166136261;
                for (int i = 0; i < path.Length; i++)
                {
                    hash ^= path[i];
                    hash *= 16777619;
                }
                // 0 is reserved for "no object".
                return hash == 0 ? 1u : hash;
            }
        }

        public RegisteredObject ById(uint id)
        {
            RegisteredObject entry;
            if (byId.TryGetValue(id, out entry))
            {
                if (entry.IsAlive)
                    return entry;
                byId.Remove(id);
            }
            return null;
        }

        /// <summary>
        /// Looks an object up by Unity instance id. Needed for parts that the
        /// player picks up: MSC reparents them under the hand, which changes
        /// their path, but the instance keeps the id it was registered with.
        /// </summary>
        public RegisteredObject ByInstance(int instanceId)
        {
            RegisteredObject entry;
            if (byInstance.TryGetValue(instanceId, out entry))
            {
                if (entry.IsAlive)
                    return entry;
                byInstance.Remove(instanceId);
                byId.Remove(entry.Id);
                byPath.Remove(entry.Path);
            }
            return null;
        }

        public RegisteredObject ByPath(string path)
        {
            RegisteredObject entry;
            if (path != null && byPath.TryGetValue(path, out entry))
            {
                if (entry.IsAlive)
                    return entry;
                byPath.Remove(path);
            }
            return null;
        }

        public IEnumerable<RegisteredObject> All { get { return byId.Values; } }


        /// <summary>
        /// Identity of the running save.
        ///
        /// MSC has one save slot per profile, so the meaningful identity is
        /// what the player loaded, not where the files live: two friends have
        /// different paths for the same save. We derive the fingerprint from
        /// gameplay state that both machines share after loading the same
        /// save (day + money + a few FSM values), so a wrong save is caught
        /// while a different install path is not.
        /// </summary>
        public string SaveFingerprint()
        {
            StringBuilder sb = new StringBuilder(64);
            sb.Append(UnityEngine.Application.loadedLevelName).Append('|');

            try
            {
                // FsmVariables.GlobalVariables is PlayMaker's static accessor;
                // PlayMakerGlobals.Instance does not exist on every build.
                HutongGames.PlayMaker.FsmVariables globals = HutongGames.PlayMaker.FsmVariables.GlobalVariables;
                if (globals != null)
                {
                    HutongGames.PlayMaker.FsmInt day = globals.FindFsmInt("GlobalDay");
                    HutongGames.PlayMaker.FsmFloat money = globals.FindFsmFloat("PlayerMoney");
                    sb.Append(day != null ? day.Value.ToString() : "?").Append('|');
                    sb.Append(money != null ? ((int)money.Value).ToString() : "?");
                }
            }
            catch (Exception)
            {
                sb.Append("?|?");
            }

            return Hash(sb.ToString());
        }

        /// <summary>Hash of the registry layout + mod version, for mod mismatch warnings.</summary>
        public string RegistrySignature()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(Count).Append('|').Append(UnityEngine.Application.loadedLevelName).Append('|').Append(MscCoop.CoopNet.ModVersion);
            return Hash(sb.ToString());
        }

        private static string Hash(string text)
        {
            unchecked
            {
                uint hash = 2166136261;
                for (int i = 0; i < text.Length; i++)
                {
                    hash ^= text[i];
                    hash *= 16777619;
                }
                return hash.ToString("x8");
            }
        }

        /// <summary>Serialises the full id -> path table for the handshake.</summary>
        public void WriteTable(Net.NetWriter writer)
        {
            writer.WriteUShort((ushort)Math.Min(byId.Count, 65535));
            foreach (RegisteredObject entry in byId.Values)
            {
                writer.WriteUInt(entry.Id);
                writer.WriteString(entry.Path);
            }
        }

        /// <summary>
        /// Builds the table text printed by the "coop dump" console command, so
        /// users can diff registries between machines when a mod mismatch is
        /// suspected.
        /// </summary>
        public string Dump()
        {
            List<RegisteredObject> list = new List<RegisteredObject>(byId.Values);
            list.Sort(delegate(RegisteredObject a, RegisteredObject b) { return a.Id.CompareTo(b.Id); });
            StringBuilder sb = new StringBuilder();
            sb.Append("registry: ").Append(list.Count).Append(" objects").AppendLine();
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(list[i].Id).Append(" = ").Append(list[i].Path);
                if (!list[i].IsAlive)
                    sb.Append(" (dead)");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>Stable path: hierarchy names from the scene root, with sibling indexes when duplicated.</summary>
        public static string BuildPath(Transform transform)
        {
            StringBuilder sb = new StringBuilder(128);
            BuildPathRecursive(transform, sb);
            return sb.ToString();
        }

        private static void BuildPathRecursive(Transform transform, StringBuilder sb)
        {
            if (transform.parent != null)
                BuildPathRecursive(transform.parent, sb);

            if (sb.Length > 0)
                sb.Append('/');

            string name = transform.name;
            if (name != null && name.EndsWith("(Clone)"))
                name = name.Substring(0, name.Length - 7);

            sb.Append(name);

            // Disambiguate siblings that share a name.
            Transform parent = transform.parent;
            if (parent != null)
            {
                int same = 0;
                int index = -1;
                for (int i = 0; i < parent.childCount; i++)
                {
                    Transform sibling = parent.GetChild(i);
                    if (sibling == transform)
                    {
                        index = same;
                        same++;
                        break;
                    }
                    if (sibling.name == transform.name)
                        same++;
                }
                if (same > 1 && index > 0)
                    sb.Append('[').Append(index).Append(']');
            }
        }
    }

    /// <summary>A registered synchronisable object.</summary>
    internal sealed class RegisteredObject
    {
        public readonly uint Id;
        public readonly string Path;

        private readonly int instanceId;
        private readonly Rigidbody body;
        private readonly Transform transform;
        private readonly string tag;

        public RegisteredObject(uint id, string path, GameObject go)
        {
            Id = id;
            Path = path;
            instanceId = go.GetInstanceID();
            body = go.GetComponent<Rigidbody>();
            transform = go.transform;
            tag = go.tag;
        }

        public bool IsAlive { get { return body != null && transform != null; } }
        public GameObject GameObject { get { return transform != null ? transform.gameObject : null; } }
        public Transform Transform { get { return transform; } }
        public Rigidbody Body { get { return body; } }
        public string Tag { get { return tag; } }
        public int InstanceId { get { return instanceId; } }

        public Vector3 Position { get { return transform != null ? transform.position : Vector3.zero; } }
        public Quaternion Rotation { get { return transform != null ? transform.rotation : Quaternion.identity; } }
    }

    /// <summary>
    /// Marks the avatar objects we create so the registry never treats our own
    /// visual props as synchronisable game parts.
    /// </summary>
    internal sealed class MscCoopAvatarMarker : MonoBehaviour
    {
    }
}
