using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using CatMenu.Core;

namespace CatMenu.Diagnostics
{
    /// <summary>
    /// Safe runtime IL2CPP reflection &amp; collection indexing utilities.
    /// Enforces Invariant #5: NEVER walks generic IEnumerator on arbitrary IL2CPP collections
    /// (strictly indexes via Count / Length + get_Item(i)).
    /// </summary>
    public static class Il2Reflect
    {
        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>();
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly string[] SkipPrefixes =
        {
            "System", "Microsoft", "mscorlib", "netstandard", "Unity", "Il2Cpp", "BepInEx", "0Harmony", "Mono", "Newtonsoft",
            "Cpp2IL", "AssetRipper", "AsmResolver", "Iced", "Disarm", "Gee.", "Rewired", "DOTween", "TextMeshPro", "Cinemachine",
            "Steamworks", "Facepunch", "FMOD", "CatMenu", "ProcessionDevMenu"
        };

        public static IEnumerable<Assembly> GameAssembliesPublic()
        {
            var all = AppDomain.CurrentDomain.GetAssemblies();
            var main = all.Where(a => a.GetName().Name == "TugOfWar.Runtime" || a.GetName().Name == "CatMenu.ReferenceStubs").ToList();
            var exactRuntime = main.Where(a => a.GetName().Name == "TugOfWar.Runtime").ToList();
            if (exactRuntime.Count > 0) return exactRuntime;
            if (main.Count > 0) return main;
            return all.Where(a =>
            {
                string n = a.GetName().Name ?? "";
                return n == "Assembly-CSharp" || !SkipPrefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            });
        }

        public static Type FindType(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (TypeCache.TryGetValue(name, out var cached)) return cached;
            Type found = null;
            foreach (var asm in GameAssembliesPublic())
            {
                try
                {
                    found = asm.GetType(name) ?? asm.GetTypes().FirstOrDefault(t => t != null && (t.FullName == name || t.Name == name));
                    if (found != null) break;
                }
                catch (ReflectionTypeLoadException ex)
                {
                    found = ex.Types.FirstOrDefault(t => t != null && (t.FullName == name || t.Name == name));
                    if (found != null) break;
                }
                catch { }
            }
            TypeCache[name] = found;
            return found;
        }

        public static MethodInfo[] FindMethods(string typeName, string methodName)
        {
            var t = FindType(typeName);
            if (t == null || string.IsNullOrEmpty(methodName)) return Array.Empty<MethodInfo>();
            return t.GetMethods(All).Where(m => m.Name == methodName && m.DeclaringType == t).ToArray();
        }

        public static object Get(object target, string member)
        {
            if (target == null || string.IsNullOrEmpty(member)) return null;
            try
            {
                var t = target.GetType();
                var p = t.GetProperty(member, All);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(target);
                return t.GetField(member, All)?.GetValue(target);
            }
            catch (Exception e) { Fail("Get " + member, e); return null; }
        }

        public static bool Set(object target, string member, object value)
        {
            if (target == null || string.IsNullOrEmpty(member)) return false;
            try
            {
                var t = target.GetType();
                var p = t.GetProperty(member, All);
                if (p != null && p.CanWrite) { p.SetValue(target, value); return true; }
                var f = t.GetField(member, All);
                if (f != null) { f.SetValue(target, value); return true; }
            }
            catch (Exception e) { Fail("Set " + member, e); }
            return false;
        }

        public static object GetStatic(string typeName, string member)
        {
            try
            {
                var t = FindType(typeName);
                if (t == null) return null;
                var p = t.GetProperty(member, All);
                if (p != null) return p.GetValue(null);
                return t.GetField(member, All)?.GetValue(null);
            }
            catch (Exception e) { Fail("GetStatic " + typeName + "." + member, e); return null; }
        }

        public static object Call(object target, string method, params object[] args)
        {
            if (target == null) return null;
            int argc = args?.Length ?? 0;
            try
            {
                var m = target.GetType().GetMethods(All).FirstOrDefault(x => x.Name == method && !x.IsStatic && x.GetParameters().Length == argc);
                return m?.Invoke(target, args);
            }
            catch (Exception e) { Fail("Call " + method, e); return null; }
        }

        public static object CallStatic(string typeName, string method, params object[] args)
        {
            int argc = args?.Length ?? 0;
            try
            {
                var t = FindType(typeName);
                var m = t?.GetMethods(All).FirstOrDefault(x => x.Name == method && x.IsStatic && x.GetParameters().Length == argc);
                return m?.Invoke(null, args);
            }
            catch (Exception e) { Fail("CallStatic " + typeName + "." + method, e); return null; }
        }

        /// <summary>
        /// Safely indexes managed arrays/lists or IL2CPP collections strictly via Count/Length + get_Item(i).
        /// NEVER calls GetEnumerator() on arbitrary IL2CPP objects (Invariant #5).
        /// </summary>
        public static List<object> IndexSafe(object coll)
        {
            var result = new List<object>();
            if (coll == null || coll is string) return result;
            if (coll is Array managedArray)
            {
                for (int i = 0; i < managedArray.Length; i++) result.Add(managedArray.GetValue(i));
                return result;
            }

            var t = coll.GetType();
            var itemMethod = t.GetMethod("get_Item", All, null, new[] { typeof(int) }, null);
            if (itemMethod != null)
            {
                object cntObj = t.GetProperty("Count", All)?.GetValue(coll) ?? t.GetProperty("Length", All)?.GetValue(coll);
                if (cntObj is int n && n > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        try { result.Add(itemMethod.Invoke(coll, new object[] { i })); }
                        catch { break; }
                    }
                    return result;
                }
            }

            // Managed System.Collections.IList (pure .NET collections only, never Il2CppObjectBase)
            if (coll is System.Collections.IList mlist && !(coll is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase))
            {
                for (int i = 0; i < mlist.Count; i++) result.Add(mlist[i]);
            }
            return result;
        }

        public static List<T> IndexIl2CppList<T>(Il2CppSystem.Collections.Generic.List<T> list)
        {
            var outList = new List<T>();
            if (list == null) return outList;
            int count = list.Count;
            for (int i = 0; i < count; i++) outList.Add(list[i]);
            return outList;
        }

        public static object FindObject(string typeName)
        {
            var t = FindType(typeName);
            if (t == null) return null;
            foreach (string name in new[] { "FindObjectOfType", "FindFirstObjectByType", "FindAnyObjectByType" })
            {
                try
                {
                    var m = typeof(UnityEngine.Object).GetMethods().FirstOrDefault(x => x.Name == name && x.IsGenericMethod && x.GetParameters().Length == 0);
                    if (m == null) continue;
                    var r = m.MakeGenericMethod(t).Invoke(null, null);
                    if (r != null) return r;
                }
                catch { }
            }
            return null;
        }

        private static readonly HashSet<string> FindWarned = new HashSet<string>();

        public static List<T> FindAll<T>() where T : UnityEngine.Object
        {
            var result = new List<T>();
            foreach (string name in new[] { "FindObjectsByType", "FindObjectsOfType" })
            {
                foreach (var m in typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != name || !m.IsGenericMethodDefinition) continue;
                    var ps = m.GetParameters();
                    object[] args;
                    if (ps.Length == 0) args = null;
                    else if (ps.Length == 1 && ps[0].ParameterType.IsEnum) args = new[] { Enum.ToObject(ps[0].ParameterType, 0) };
                    else if (ps.Length == 1 && ps[0].ParameterType == typeof(bool)) args = new object[] { false };
                    else continue;
                    try
                    {
                        var res = m.MakeGenericMethod(typeof(T)).Invoke(null, args);
                        foreach (var item in IndexSafe(res))
                            if (item is T typed) result.Add(typed);
                        return result;
                    }
                    catch (Exception e)
                    {
                        if (FindWarned.Add(name + ps.Length))
                            Plugin.LogWarn($"Il2Reflect.{name}", e);
                    }
                }
            }
            return result;
        }

        private static readonly HashSet<string> FailedOnce = new HashSet<string>();
        private static void Fail(string what, Exception e)
        {
            if (FailedOnce.Add(what))
                Plugin.LogWarn("Il2Reflect." + what, e);
        }
    }
}
