using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace BepInEx
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
    public class BepInPlugin : Attribute
    {
        public string GUID { get; }
        public string Name { get; }
        public string Version { get; }
        public BepInPlugin(string guid, string name, string version) { GUID = guid; Name = name; Version = version; }
    }

    public static class Paths
    {
        public static string BepInExRootPath { get; set; } = Path.Combine(Environment.CurrentDirectory, "BepInEx");
        public static string ConfigPath { get; set; } = Path.Combine(BepInExRootPath, "config");
        public static string PluginPath { get; set; } = Path.Combine(BepInExRootPath, "plugins");
        public static string GameRootPath { get; set; } = Environment.CurrentDirectory;
    }
}

namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public string SourceName { get; }
        public ManualLogSource(string name = "CatMenu") { SourceName = name; }
        public void LogInfo(object data) { }
        public void LogWarning(object data) { }
        public void LogError(object data) { }
        public void LogDebug(object data) { }
    }
}

namespace BepInEx.Configuration
{
    public class ConfigEntry<T>
    {
        public T Value { get; set; }
        public T DefaultValue { get; }
        public string Description { get; }
        public ConfigEntry(T defaultValue, string description = "") { Value = defaultValue; DefaultValue = defaultValue; Description = description; }
    }

    public class ConfigFile
    {
        private readonly Dictionary<string, object> _entries = new Dictionary<string, object>();
        public string ConfigFilePath { get; }
        public ConfigFile(string configPath = "", bool saveOnInit = false) { ConfigFilePath = configPath; }
        public ConfigEntry<T> Bind<T>(string section, string key, T defaultValue, string description = "")
        {
            string full = section + "::" + key;
            if (_entries.TryGetValue(full, out var existing) && existing is ConfigEntry<T> typed)
                return typed;
            var entry = new ConfigEntry<T>(defaultValue, description);
            _entries[full] = entry;
            return entry;
        }
        public void Save() { }
    }
}

namespace BepInEx.Unity.IL2CPP
{
    using BepInEx.Configuration;
    using BepInEx.Logging;

    public abstract class BasePlugin
    {
        public ManualLogSource Log { get; } = new ManualLogSource("CatMenu");
        public ConfigFile Config { get; } = new ConfigFile();
        public virtual void Load() { }
    }
}

namespace HarmonyLib
{
    public class HarmonyMethod
    {
        public MethodInfo method;
        public HarmonyMethod(MethodInfo method) { this.method = method; }
    }

    public class Harmony
    {
        public string Id { get; }
        public Harmony(string id) { Id = id; }
        public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null, HarmonyMethod finalizer = null)
        {
            return original as MethodInfo;
        }
        public void UnpatchSelf() { }
    }
}

namespace Il2CppInterop.Runtime.InteropTypes
{
    public class Il2CppObjectBase
    {
        public IntPtr Pointer { get; protected set; }
        public Il2CppObjectBase() { Pointer = new IntPtr(GetHashCode()); }
        public Il2CppObjectBase(IntPtr pointer) { Pointer = pointer == IntPtr.Zero ? new IntPtr(GetHashCode()) : pointer; }
        public T TryCast<T>() where T : class => this as T;
        public T Cast<T>() where T : class => (T)(object)this;
    }
}

namespace Il2CppInterop.Runtime
{
    public static class IL2CPP
    {
        private static int _nextPtr = 0x1000;
        public static IntPtr il2cpp_object_new(IntPtr klass) => new IntPtr(System.Threading.Interlocked.Increment(ref _nextPtr));
    }

    public static class Il2CppClassPointerStore<T>
    {
        public static IntPtr NativeClassPtr = new IntPtr(typeof(T).GetHashCode());
    }

    public static class DelegateSupport
    {
        public static T ConvertDelegate<T>(Delegate d) where T : class
        {
            if (d is T direct) return direct;
            if (typeof(T) == typeof(UnityEngine.Events.UnityAction) && d is Action act)
                return (T)(object)new UnityEngine.Events.UnityAction(act);
            if (typeof(T) == typeof(Il2CppSystem.Action) && d is Action iact)
                return (T)(object)new Il2CppSystem.Action(iact);
            if (typeof(T) == typeof(Il2CppSystem.Func<bool>) && d is Func<bool> fb)
                return (T)(object)new Il2CppSystem.Func<bool>(fb);
            return null;
        }
    }
}

namespace Il2CppInterop.Runtime.Injection
{
    public static class ClassInjector
    {
        public static void RegisterTypeInIl2Cpp<T>() where T : class { }
    }
}

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    using Il2CppInterop.Runtime.InteropTypes;

    public class Il2CppArrayBase<T> : Il2CppObjectBase, IEnumerable<T>
    {
        protected readonly T[] _items;
        public Il2CppArrayBase(long size) { _items = new T[Math.Max(0, (int)size)]; }
        public Il2CppArrayBase(T[] arr) { _items = arr != null ? (T[])arr.Clone() : Array.Empty<T>(); }
        public int Length => _items.Length;
        public int Count => _items.Length;
        public T this[int index] { get => _items[index]; set => _items[index] = value; }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
        public static implicit operator T[](Il2CppArrayBase<T> arr) => arr?._items;
    }

    public class Il2CppStructArray<T> : Il2CppArrayBase<T> where T : struct
    {
        public Il2CppStructArray(long size) : base(size) { }
        public Il2CppStructArray(T[] arr) : base(arr) { }
    }

    public class Il2CppReferenceArray<T> : Il2CppArrayBase<T>
    {
        public Il2CppReferenceArray(long size) : base(size) { }
        public Il2CppReferenceArray(T[] arr) : base(arr) { }
    }
}

namespace Il2CppSystem
{
    using Il2CppInterop.Runtime.InteropTypes;

    public class Object : Il2CppObjectBase
    {
        public Object() { }
        public Object(IntPtr ptr) : base(ptr) { }
    }

    public class Action : Il2CppObjectBase
    {
        private readonly System.Action _fn;
        public Action(System.Action fn = null) { _fn = fn; }
        public void Invoke() => _fn?.Invoke();
    }

    public class Action<T> : Il2CppObjectBase
    {
        private readonly System.Action<T> _fn;
        public Action(System.Action<T> fn = null) { _fn = fn; }
        public void Invoke(T arg) => _fn?.Invoke(arg);
    }

    public class Action<T1, T2, T3> : Il2CppObjectBase
    {
        private readonly System.Action<T1, T2, T3> _fn;
        public Action(System.Action<T1, T2, T3> fn = null) { _fn = fn; }
        public void Invoke(T1 a, T2 b, T3 c) => _fn?.Invoke(a, b, c);
    }

    public class Func<TResult> : Il2CppObjectBase
    {
        private readonly System.Func<TResult> _fn;
        public Func(System.Func<TResult> fn = null) { _fn = fn; }
        public TResult Invoke() => _fn != null ? _fn() : default;
    }

    public class Func<T, TResult> : Il2CppObjectBase
    {
        private readonly System.Func<T, TResult> _fn;
        public Func(System.Func<T, TResult> fn = null) { _fn = fn; }
        public TResult Invoke(T arg) => _fn != null ? _fn(arg) : default;
    }

    public class Func<T1, T2, TResult> : Il2CppObjectBase
    {
        private readonly System.Func<T1, T2, TResult> _fn;
        public Func(System.Func<T1, T2, TResult> fn = null) { _fn = fn; }
        public TResult Invoke(T1 a, T2 b) => _fn != null ? _fn(a, b) : default;
    }

    public class ValueTuple<T1, T2, T3> : Il2CppObjectBase
    {
        public T1 Item1 { get; set; }
        public T2 Item2 { get; set; }
        public T3 Item3 { get; set; }
    }
}

namespace Il2CppSystem.Collections.Generic
{
    using Il2CppInterop.Runtime.InteropTypes;

    public class IEnumerable<T> : Il2CppObjectBase, System.Collections.Generic.IEnumerable<T>
    {
        protected readonly System.Collections.Generic.List<T> _backing = new System.Collections.Generic.List<T>();
        public System.Collections.Generic.IEnumerator<T> GetEnumerator() => _backing.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _backing.GetEnumerator();
    }

    public class IList<T> : IEnumerable<T>
    {
        public int Count => _backing.Count;
        public T this[int index] { get => _backing[index]; set => _backing[index] = value; }
    }

    public class IReadOnlyList<T> : IEnumerable<T>
    {
        public int Count => _backing.Count;
        public T this[int index] => _backing[index];
    }

    public class List<T> : IList<T>
    {
        public void Add(T item) => _backing.Add(item);
        public bool Remove(T item) => _backing.Remove(item);
        public void RemoveAt(int index) => _backing.RemoveAt(index);
        public void Clear() => _backing.Clear();
        public bool Contains(T item) => _backing.Contains(item);
        public int IndexOf(T item) => _backing.IndexOf(item);
        public void Insert(int index, T item) => _backing.Insert(index, item);
    }

    public class HashSet<T> : Il2CppObjectBase, System.Collections.Generic.IEnumerable<T>
    {
        private readonly System.Collections.Generic.HashSet<T> _set = new System.Collections.Generic.HashSet<T>();
        public int Count => _set.Count;
        public bool Add(T item) => _set.Add(item);
        public bool Remove(T item) => _set.Remove(item);
        public bool Contains(T item) => _set.Contains(item);
        public void Clear() => _set.Clear();
        public System.Collections.Generic.IEnumerator<T> GetEnumerator() => _set.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _set.GetEnumerator();
    }

    public class Dictionary<TKey, TValue> : Il2CppObjectBase, System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<TKey, TValue>>
    {
        private readonly System.Collections.Generic.Dictionary<TKey, TValue> _dict = new System.Collections.Generic.Dictionary<TKey, TValue>();
        public int Count => _dict.Count;
        public System.Collections.Generic.ICollection<TKey> Keys => _dict.Keys;
        public System.Collections.Generic.ICollection<TValue> Values => _dict.Values;
        public TValue this[TKey key] { get => _dict[key]; set => _dict[key] = value; }
        public void Add(TKey key, TValue value) => _dict.Add(key, value);
        public bool Remove(TKey key) => _dict.Remove(key);
        public bool ContainsKey(TKey key) => _dict.ContainsKey(key);
        public bool TryGetValue(TKey key, out TValue value) => _dict.TryGetValue(key, out value);
        public void Clear() => _dict.Clear();
        public System.Collections.Generic.IEnumerator<System.Collections.Generic.KeyValuePair<TKey, TValue>> GetEnumerator() => _dict.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _dict.GetEnumerator();
    }
}

namespace Steamworks
{
    public struct CSteamID
    {
        public ulong m_SteamID;
    }

    public static class SteamMatchmaking
    {
        public static void SetLobbyMemberData(CSteamID steamIDLobby, string pchKey, string pchValue) { }
        public static int GetNumLobbyMembers(CSteamID steamIDLobby) => 1;
        public static CSteamID GetLobbyMemberByIndex(CSteamID steamIDLobby, int iMember) => steamIDLobby;
        public static string GetLobbyMemberData(CSteamID steamIDLobby, CSteamID steamIDUser, string pchKey) => "";
        public static bool SetLobbyData(CSteamID steamIDLobby, string pchKey, string pchValue) => true;
        public static string GetLobbyData(CSteamID steamIDLobby, string pchKey) => "";
    }

    public static class SteamUserStats
    {
        public static bool SetAchievement(string pchName) => true;
        public static bool StoreStats() => true;
        public static bool SetStat(string pchName, int nData) => true;
    }
}
